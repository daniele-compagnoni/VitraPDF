using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;
using VitraPdf.Signing;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed partial class SigningTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-sign-").FullName;
    private readonly X509Certificate2 _certificate = SelfSigned("Ada Tester");
    private readonly LocalSignatureWork _work = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _certificate.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static X509Certificate2 SelfSigned(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(30));
    }

    private string At(string name) => Path.Combine(_folder, name);

    private string Plain()
    {
        var path = At("plain.pdf");
        TestPdf.WriteText(path);
        return path;
    }

    private Task<SignResult> Sign(string source, string target, string? password = null, NormRect? area = null,
        X509Certificate2? certificate = null, TimestampSource? timestamp = null) =>
        DocumentSigner.SignAsync(_work, new PrepareRequest(source, password, "", DateTimeOffset.Now, "Ada Tester", "I approve", "Zürich",
            ["Digitally signed by Ada Tester", "I approve"], 0, area), target, certificate ?? _certificate, null, timestamp, Cancel);

    private async Task<IReadOnlyList<SignatureReport>> Check(string path, string? password = null) =>
        Assert.IsAssignableFrom<IReadOnlyList<SignatureReport>>(await DocumentSigner.CheckAsync(_work, path, password, Cancel));

    [Fact]
    public async Task A_signed_copy_checks_out_and_starts_with_the_original_bytes()
    {
        var source = Plain();
        var original = File.ReadAllBytes(source);
        Assert.Equal(SignResult.Ok, await Sign(source, At("signed.pdf")));

        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Equal(original, File.ReadAllBytes(At("signed.pdf"))[..original.Length]);
        var report = Assert.Single(await Check(At("signed.pdf")));
        Assert.Equal(SignatureState.Intact, report.State);
        Assert.Equal("Ada Tester", report.Signer);
        Assert.Equal("I approve", report.Reason);
        Assert.Equal("Zürich", report.Location);
        Assert.False(report.Trusted);
        Assert.False(report.Timestamped);
        Assert.NotNull(report.Time);
    }

    [Fact]
    public async Task An_unsigned_document_has_no_signatures()
    {
        Assert.Empty(await Check(Plain()));
        var form = At("form.pdf");
        TestPdf.WriteForm(form);
        Assert.Empty(await Check(form));
    }

    [Fact]
    public async Task Changing_one_signed_byte_is_detected()
    {
        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("signed.pdf")));
        var bytes = File.ReadAllBytes(At("signed.pdf"));
        int at = bytes.AsSpan().IndexOf("Alpha"u8);
        bytes[at] = (byte)'O';
        File.WriteAllBytes(At("signed.pdf"), bytes);

        Assert.Equal(SignatureState.Broken, Assert.Single(await Check(At("signed.pdf"))).State);
    }

    [Fact]
    public async Task Bytes_added_afterwards_are_noticed()
    {
        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("signed.pdf")));
        long length = new FileInfo(At("signed.pdf")).Length;
        File.AppendAllText(At("signed.pdf"), "% something else\n");

        var report = Assert.Single(await Check(At("signed.pdf")));
        Assert.Equal(SignatureState.AddedTo, report.State);
        Assert.Equal(length, report.SignedLength);
    }

    [Fact]
    public async Task A_byte_range_that_leaves_out_more_than_the_signature_is_broken()
    {
        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("signed.pdf")));
        var found = Assert.Single(SignatureReader.Read(At("signed.pdf"))!);
        var bytes = File.ReadAllBytes(At("signed.pdf"));
        var range = found.ByteRange;

        foreach (long[] wrong in (long[][])[[0, range[1] - 10, range[2], range[3]], [0, range[1], range[2] + 10, range[3] - 10],
            [5, range[1] - 5, range[2], range[3]], [0, range[1], long.MaxValue, range[3]], [0, range[1]]])
            Assert.Equal(SignatureState.Broken, Assert.Single(Verifier.Check(bytes, [found with { ByteRange = wrong }])).State);
        Assert.Equal(SignatureState.Broken, Assert.Single(Verifier.Check(bytes, [found with { Contents = [1, 2, 3] }])).State);
    }

    [Fact]
    public async Task A_kind_of_signature_we_do_not_know_is_not_called_broken()
    {
        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("signed.pdf")));
        var found = Assert.Single(SignatureReader.Read(At("signed.pdf"))!);
        var report = Assert.Single(Verifier.Check(File.ReadAllBytes(At("signed.pdf")), [found with { SubFilter = "adbe.x509.rsa_sha1" }]));
        Assert.Equal(SignatureState.Unsupported, report.State);
    }

    [Fact]
    public async Task Saving_an_unchanged_signed_document_under_another_name_keeps_it_signed()
    {
        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("signed.pdf")));
        using var session = new EditSession(At("signed.pdf"), null, 2, At("work"), (job, _) => Task.FromResult(PageEditor.Write(job)));

        Assert.Equal(SaveResult.Ok, await session.SaveAsync(At("rewritten.pdf"), cancel: Cancel));
        Assert.NotEqual(File.ReadAllBytes(At("signed.pdf")), File.ReadAllBytes(At("rewritten.pdf")));

        using var again = new EditSession(At("signed.pdf"), null, 2, At("work"), (job, _) => Task.FromResult(PageEditor.Write(job)));
        Assert.Equal(SaveResult.Ok, await again.SaveAsync(At("copy.pdf"), verbatim: true, cancel: Cancel));
        Assert.Equal(File.ReadAllBytes(At("signed.pdf")), File.ReadAllBytes(At("copy.pdf")));
        Assert.Equal(SignatureState.Intact, Assert.Single(await Check(At("copy.pdf"))).State);
    }

    [Fact]
    public async Task A_second_signature_leaves_the_first_sound()
    {
        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("once.pdf")));
        using var second = SelfSigned("Ben Tester");
        Assert.Equal(SignResult.Ok, await Sign(At("once.pdf"), At("twice.pdf"), certificate: second));

        var reports = await Check(At("twice.pdf"));
        Assert.Equal([SignatureState.AddedTo, SignatureState.Intact], reports.Select(r => r.State));
        Assert.Equal(["Ada Tester", "Ben Tester"], reports.Select(r => r.Signer));
        Assert.Equal(["Signature1", "Signature2"], reports.Select(r => r.Field));
    }

    [Fact]
    public async Task An_elliptic_curve_key_signs()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=Curve", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("signed.pdf"), certificate: certificate));
        Assert.Equal(SignatureState.Intact, Assert.Single(await Check(At("signed.pdf"))).State);
    }

    [Fact]
    public async Task A_certificate_without_its_key_signs_nothing()
    {
        using var open = X509CertificateLoader.LoadCertificate(_certificate.RawData);
        Assert.Equal(SignResult.NoKey, await Sign(Plain(), At("signed.pdf"), certificate: open));
        Assert.Equal(["plain.pdf"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_visible_signature_is_drawn_and_an_invisible_one_is_not()
    {
        var source = At("blank.pdf");
        TestPdf.Write(source, (400, 400));
        Assert.Equal(SignResult.Ok, await Sign(source, At("hidden.pdf")));
        Assert.Equal(SignResult.Ok, await Sign(source, At("shown.pdf"), area: new NormRect(0.3f, 0.6f, 0.9f, 0.8f)));

        Assert.Equal(Dark(source), Dark(At("hidden.pdf")));
        Assert.True(Dark(At("shown.pdf")) > Dark(source) + 100);
    }

    /// <summary>How many pixels of the first page, with its annotations, are not white.</summary>
    private static int Dark(string path)
    {
        using var document = PdfDocument.Open(path);
        var pixels = TestRender.FirstPage(document, 400, 400);
        int dark = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i] + pixels[i + 1] + pixels[i + 2] < 600) dark++;
        return dark;
    }

    [Fact]
    public async Task A_form_that_was_there_keeps_its_fields()
    {
        var source = At("form.pdf");
        TestPdf.WriteFields(source);
        var before = EditHost.ReadMarks(source).Boxes;
        Assert.Equal(SignResult.Ok, await Sign(source, At("signed.pdf")));

        var after = EditHost.ReadMarks(At("signed.pdf")).Boxes;
        Assert.Equal(before.Select(b => b.Name), after.Where(b => b.Name != "Signature1").Select(b => b.Name));
    }

    [Fact]
    public async Task A_file_with_a_cross_reference_stream_can_be_signed()
    {
        var source = At("stream.pdf");
        using (var pdf = VitraPdf.Qpdf.Qpdf.Open(Plain()))
        {
            WithObjectStreams(pdf, source);
        }
        Assert.Contains("/XRef", Encoding.Latin1.GetString(File.ReadAllBytes(source)));
        Assert.Equal(SignResult.Ok, await Sign(source, At("signed.pdf")));
        Assert.Equal(SignatureState.Intact, Assert.Single(await Check(At("signed.pdf"))).State);
        using var reopened = VitraPdf.Qpdf.Qpdf.Open(At("signed.pdf"));
        Assert.Equal(2, reopened.PageCount);
        Assert.False(reopened.HadWarnings());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    public async Task An_encrypted_file_can_be_signed_and_still_reads(int revision)
    {
        foreach (var password in (string[])["reader", "author"])
        {
            var source = At($"locked-{revision}-{password}.pdf");
            var plain = At("fields.pdf");
            TestPdf.WriteFields(plain);
            Encrypt(plain, source, revision);
            var target = At($"signed-{revision}-{password}.pdf");
            Assert.Equal(SignResult.Ok, await Sign(source, target, password));

            var report = Assert.Single(await Check(target, password));
            Assert.Equal(SignatureState.Intact, report.State);
            Assert.Equal("I approve", report.Reason);
            Assert.Equal("Zürich", report.Location);

            // Strings of the objects that were rewritten come back as they were, and nothing needed repair.
            using var pdf = VitraPdf.Qpdf.Qpdf.Open(target, password);
            Assert.True(pdf.IsEncrypted);
            var form = pdf.Get(pdf.Root, "/AcroForm");
            Assert.Equal("0 g /Helv 0 Tf", pdf.Utf8(pdf.Get(form, "/DA")));
            Assert.Equal(5, pdf.Count(pdf.Get(form, "/Fields")));
            Assert.False(pdf.HadWarnings());
            using var drawn = PdfDocument.Open(target, password);
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public async Task A_visible_signature_in_an_encrypted_file_is_drawn(int revision)
    {
        var plain = At("blank.pdf");
        TestPdf.Write(plain, (400, 400));
        Encrypt(plain, At("locked.pdf"), revision);
        Assert.Equal(SignResult.Ok, await Sign(At("locked.pdf"), At("shown.pdf"), "author", new NormRect(0.3f, 0.6f, 0.9f, 0.8f)));

        using var document = PdfDocument.Open(At("shown.pdf"), "author");
        var pixels = TestRender.FirstPage(document, 400, 400);
        int blue = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i] > pixels[i + 2] + 40) blue++; // BGRA: the border is ink blue
        Assert.True(blue > 100);
    }

    [Fact]
    public async Task Restrictions_need_the_owner_password()
    {
        var source = At("strict.pdf");
        using (var pdf = VitraPdf.Qpdf.Qpdf.Open(Plain()))
            pdf.Save(source, new SecurityChange(false, "reader", "author", Modify: false, Comment: false, FillForms: false, Assemble: false));
        Assert.Equal(SignResult.NotAllowed, await Sign(source, At("no.pdf"), "reader"));
        Assert.Equal(SignResult.Ok, await Sign(source, At("yes.pdf"), "author"));
    }

    [Fact]
    public async Task A_document_certified_as_final_is_left_alone()
    {
        var source = At("final.pdf");
        using (var pdf = VitraPdf.Qpdf.Qpdf.Open(Plain()))
        {
            pdf.Set(pdf.Root, "/Perms", pdf.Parse("<< /DocMDP << /Reference [ << /TransformParams << /P 1 >> >> ] >> >>"));
            pdf.Save(source, null);
        }
        Assert.Equal(SignResult.Certified, await Sign(source, At("no.pdf")));
    }

    [Fact]
    public async Task A_damaged_file_is_not_signed()
    {
        var source = Plain();
        var bytes = File.ReadAllBytes(source);
        File.WriteAllBytes(source, [.. "junk before the header\n"u8, .. bytes]);
        Assert.Equal(SignResult.Damaged, await Sign(source, At("no.pdf")));
        Assert.False(File.Exists(At("no.pdf")));
    }

    [Fact]
    public async Task OpenSsl_accepts_the_signature_and_rejects_an_altered_one()
    {
        var openssl = FindOpenSsl();
        Assert.SkipWhen(openssl is null, "OpenSSL is not installed");
        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("signed.pdf")));
        var file = File.ReadAllBytes(At("signed.pdf"));
        var found = Assert.Single(SignatureReader.Read(At("signed.pdf"))!);
        var range = found.ByteRange;
        byte[] signed = [.. file.AsSpan(0, (int)range[1]), .. file.AsSpan((int)range[2], (int)range[3])];
        System.Formats.Asn1.AsnDecoder.ReadEncodedValue(found.Contents, System.Formats.Asn1.AsnEncodingRules.BER, out _, out _, out int length);
        File.WriteAllBytes(At("signature.der"), found.Contents[..length]);
        File.WriteAllText(At("certificate.pem"), _certificate.ExportCertificatePem());
        int Verify() => Run(openssl!, "cms", "-verify", "-binary", "-inform", "DER", "-in", At("signature.der"), "-content", At("content.bin"),
            "-CAfile", At("certificate.pem"), "-purpose", "any", "-out", At("verified.bin"));

        File.WriteAllBytes(At("content.bin"), signed);
        Assert.Equal(0, Verify());
        signed[20] ^= 1;
        File.WriteAllBytes(At("content.bin"), signed);
        Assert.NotEqual(0, Verify());
    }

    [Fact]
    public async Task A_timestamp_from_a_server_is_included_and_checked()
    {
        var openssl = FindOpenSsl();
        Assert.SkipWhen(openssl is null, "OpenSSL is not installed");

        // A timestamp authority of our own, run by OpenSSL, so no network is involved.
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test clock", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.8")], critical: true));
        using var clock = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        File.WriteAllText(At("clock.pem"), clock.ExportCertificatePem());
        File.WriteAllText(At("clock.key"), key.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(At("serial"), "01\n");
        File.WriteAllText(At("tsa.cnf"), $"""
            [tsa]
            default_tsa = one
            [one]
            serial = {At("serial").Replace('\\', '/')}
            signer_cert = {At("clock.pem").Replace('\\', '/')}
            signer_key = {At("clock.key").Replace('\\', '/')}
            signer_digest = sha256
            default_policy = 1.2.3.4.1
            digests = sha256
            ess_cert_id_alg = sha256
            """);
        TimestampSource server = (query, _) =>
        {
            File.WriteAllBytes(At("query.tsq"), query);
            Assert.Equal(0, Run(openssl!, "ts", "-reply", "-config", At("tsa.cnf"), "-queryfile", At("query.tsq"), "-out", At("reply.tsr")));
            return Task.FromResult(File.ReadAllBytes(At("reply.tsr")));
        };

        Assert.Equal(SignResult.Ok, await Sign(Plain(), At("signed.pdf"), timestamp: server));
        var report = Assert.Single(await Check(At("signed.pdf")));
        Assert.Equal(SignatureState.Intact, report.State);
        Assert.True(report.Timestamped);
    }

    [Fact]
    public async Task A_timestamp_server_that_fails_means_no_signed_file()
    {
        TimestampSource server = (_, _) => throw new HttpRequestException("unreachable");
        Assert.Equal(SignResult.NoTimestamp, await Sign(Plain(), At("signed.pdf"), timestamp: server));
        Assert.Equal(["plain.pdf"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    private static string? FindOpenSsl() => new[] { @"C:\Program Files\Git\usr\bin\openssl.exe", @"C:\Program Files\Git\mingw64\bin\openssl.exe" }
        .FirstOrDefault(File.Exists);

    private static int Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        errors.Wait();
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>Encrypts with a chosen revision of the standard handler; the app itself only ever writes the newest.</summary>
    private static void Encrypt(string from, string to, int revision)
    {
        var q = qpdf_init();
        try
        {
            Assert.Equal(0, qpdf_read(q, from, null) & 2);
            qpdf_init_write(q, to);
            const string user = "reader", owner = "author";
            switch (revision)
            {
                case 2: qpdf_set_r2_encryption_parameters_insecure(q, user, owner, 1, 1, 1, 1); break;
                case 3: qpdf_set_r3_encryption_parameters_insecure(q, user, owner, 1, 1, 1, 1, 1, 1, 0); break;
                case 4: qpdf_set_r4_encryption_parameters_insecure(q, user, owner, 1, 1, 1, 1, 1, 1, 0, 1, 1); break;
                default: qpdf_set_r6_encryption_parameters2(q, user, owner, 1, 1, 1, 1, 1, 1, 0, 1); break;
            }
            Assert.Equal(0, qpdf_write(q) & 2);
        }
        finally
        {
            qpdf_cleanup(ref q);
        }
    }

    private static void WithObjectStreams(VitraPdf.Qpdf.Qpdf pdf, string to)
    {
        var plain = to + ".plain";
        pdf.Save(plain, null);
        var q = qpdf_init();
        try
        {
            Assert.Equal(0, qpdf_read(q, plain, null) & 2);
            qpdf_init_write(q, to);
            qpdf_set_object_stream_mode(q, 2 /* generate */);
            Assert.Equal(0, qpdf_write(q) & 2);
        }
        finally
        {
            qpdf_cleanup(ref q);
        }
    }

    private const string Dll = "qpdf30";
    [LibraryImport(Dll)] private static partial nint qpdf_init();
    [LibraryImport(Dll)] private static partial void qpdf_cleanup(ref nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int qpdf_read(nint q, string filename, string? password);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int qpdf_init_write(nint q, string filename);
    [LibraryImport(Dll)] private static partial int qpdf_write(nint q);
    [LibraryImport(Dll)] private static partial void qpdf_set_object_stream_mode(nint q, int mode);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_set_r2_encryption_parameters_insecure(nint q, string user, string owner, int print, int modify, int extract, int annotate);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_set_r3_encryption_parameters_insecure(nint q, string user, string owner, int accessibility, int extract, int assemble, int annotate, int forms, int other, int print);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_set_r4_encryption_parameters_insecure(nint q, string user, string owner, int accessibility, int extract, int assemble, int annotate, int forms, int other, int print, int encryptMetadata, int aes);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_set_r6_encryption_parameters2(nint q, string user, string owner, int accessibility, int extract, int assemble, int annotate, int forms, int other, int print, int encryptMetadata);
}
