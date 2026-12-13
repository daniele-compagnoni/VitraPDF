using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Signatures;
using SimpleSign.PAdES;

if (args is not [var folder])
{
    Console.WriteLine("usage: signing-spike <folder containing pdf32000.pdf>");
    return 1;
}

var work = Path.Combine(folder, "signing-out");
Directory.CreateDirectory(work);
string Out(string name) => Path.Combine(work, name);
var qpdf = Path.Combine(AppContext.BaseDirectory, "qpdf.exe");
var spec = Path.Combine(folder, "pdf32000.pdf");

// Test files: both kinds of cross-reference, a large one, one with a form, one encrypted.
Verify.Run(qpdf, "--decrypt", "--object-streams=disable", spec, "--pages", ".", "1-3", "--", Out("table.pdf"));
Verify.Run(qpdf, "--decrypt", "--object-streams=generate", spec, "--pages", ".", "1-3", "--", Out("stream.pdf"));
Verify.Run(qpdf, "--decrypt", spec, Out("large.pdf"));
var inputs = new List<string> { Out("table.pdf"), Out("stream.pdf"), Out("large.pdf"), spec };
var formFile = Path.Combine(folder, "qpdf-out", "forms.pdf");
if (File.Exists(formFile)) inputs.Insert(3, formFile);

// A throwaway self-signed certificate. It is never added to a trust store.
const string password = "test-only";
using var key = RSA.Create(3072);
var request = new CertificateRequest("CN=VitraPDF Test Signer, O=Spike", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
using var created = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
var pfx = Out("test-signer.pfx");
File.WriteAllBytes(pfx, created.Export(X509ContentType.Pfx, password));
using var certificate = X509CertificateLoader.LoadPkcs12FromFile(pfx, password);

var signers = new (string Name, Func<byte[], string, Task<byte[]>> Sign)[]
{
    ("own", (bytes, path) => Task.FromResult(OwnSigner.Sign(bytes, path, certificate, "Approvato – ✓"))),
    ("SimpleSign", async (bytes, _) => Bytes(await PadesSigner.Document(bytes).WithCertificate(certificate).SignAsync())),
    ("miPDFlib", (bytes, _) => Task.FromResult(MiPdf.Signatures.PdfSigner.Sign(bytes, CertificateSigner.FromPfx(pfx, password),
        new PdfSignatureOptions { Reason = "Approvato – ✓" }))),
};

foreach (var (name, sign) in signers)
{
    Console.WriteLine($"\n## {name}");
    foreach (var input in inputs)
    {
        var label = Path.GetFileName(input);
        try
        {
            var original = File.ReadAllBytes(input);
            var clock = Stopwatch.StartNew();
            var once = await sign(original, input);
            double ms = clock.Elapsed.TotalMilliseconds;
            var signedPath = Out($"{name}-{label}");
            File.WriteAllBytes(signedPath, once);

            var found = Verify.Find(once);
            var first = found[^1];
            bool encrypted;
            using (var reopened = Qpdf.Open(signedPath)) encrypted = reopened.IsEncrypted;

            var tampered = (byte[])once.Clone();
            tampered[20] ^= 1;

            var twice = await sign(once, signedPath);
            var twicePath = Out($"{name}-twice-{label}");
            File.WriteAllBytes(twicePath, twice);
            var both = Verify.Find(twice);

            var summary = Check.Read(signedPath);
            Console.WriteLine($"{label}: {ms:F0} ms, +{(once.Length - original.Length) / 1e3:F1} kB"
                + $" | original bytes kept {once.AsSpan().StartsWith(original)}"
                + $" | covers whole file {first.CoversWholeFile}"
                + $" | OpenSSL {Verify.OpenSslAccepts(first, certificate, work)}"
                + $" | tampered rejected {!Verify.OpenSslAccepts(Verify.Find(tampered)[^1], certificate, work)}"
                + $" | PDFium signatures {Check.SignatureCount(signedPath)}, pages {summary.Pages}, same pixels {Check.SamePixels(input, 0, signedPath, 0)}"
                + $" | qpdf --check {Verify.Run(qpdf, "--check", signedPath)}"
                + (encrypted ? " | still encrypted" : "")
                + $" | second signature: count {Check.SignatureCount(twicePath)}, both accepted {both.Count == 2 && both.All(s => Verify.OpenSslAccepts(s, certificate, work))}, newest covers file {both[^1].CoversWholeFile}, qpdf --check {Verify.Run(qpdf, "--check", twicePath)}");
        }
        catch (Exception error)
        {
            Console.WriteLine($"{label}: {error.GetType().Name}: {error.Message.Split('\n')[0].Replace(folder, "…")}");
        }
    }
}

Console.WriteLine("\n## Signing time, five times in a row on the same file (ms)");
foreach (var input in new[] { Out("table.pdf"), Out("large.pdf") })
    foreach (var (name, sign) in signers)
    {
        var times = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            var bytes = File.ReadAllBytes(input);
            var clock = Stopwatch.StartNew();
            await sign(bytes, input);
            times.Add($"{clock.Elapsed.TotalMilliseconds:F0}");
        }
        Console.WriteLine($"{name}, {Path.GetFileName(input)}: {string.Join(", ", times)}");
    }

Console.WriteLine("\n## What each one puts in the file");
foreach (var (name, _) in signers)
{
    using var signed = Qpdf.Open(Out($"{name}-table.pdf"));
    var fields = signed.Get(signed.Get(signed.Root, "/AcroForm"), "/Fields");
    var value = signed.Get(signed.Item(fields, 0), "/V");
    string Entry(string k) => signed.Has(value, k) ? signed.IsString(signed.Get(value, k)) ? signed.Utf8(signed.Get(value, k)) : signed.Unparse(signed.Get(value, k)) : "-";
    File.WriteAllBytes(Out("probe.der"), Verify.Find(File.ReadAllBytes(Out($"{name}-table.pdf")))[0].Cms);
    var dump = Verify.Output(Verify.OpenSslPath, "cms", "-cmsout", "-print", "-inform", "DER", "-in", Out("probe.der"));
    var attributes = new[] { "contentType", "messageDigest", "signingTime", "id-smime-aa-signingCertificateV2" }.Where(a => dump.Contains(a));
    Console.WriteLine($"{name}: SubFilter {Entry("/SubFilter")}, Reason {Entry("/Reason")}, M {Entry("/M")} | signed attributes: {string.Join(", ", attributes)}");
}

Console.WriteLine("\n## Encrypted input: what qpdf says about each result");
foreach (var name in new[] { "SimpleSign", "miPDFlib" })
{
    var output = Verify.Output(qpdf, "--check", Out($"{name}-pdf32000.pdf")).Replace(folder, "…");
    Console.WriteLine($"{name}: {string.Join(" / ", output.Split('\n').Where(l => l.Contains("WARNING") || l.Contains("ERROR") || l.Contains("error")).Take(3).Select(l => l.Trim()))}");
    try
    {
        using var signed = Qpdf.Open(Out($"{name}-pdf32000.pdf"));
        var fields = signed.Get(signed.Get(signed.Root, "/AcroForm"), "/Fields");
        var value = signed.Get(signed.Item(fields, 0), "/V");
        Console.WriteLine($"  reason decrypts to: {(signed.Has(value, "/Reason") ? signed.Utf8(signed.Get(value, "/Reason")) : "-")}");
    }
    catch (Exception error) { Console.WriteLine($"  cannot read the signature field: {error.Message.Replace(folder, "…")}"); }
}

Console.WriteLine("\n## Own writer: visible signature");
{
    var bytes = OwnSigner.Sign(File.ReadAllBytes(Out("table.pdf")), Out("table.pdf"), certificate, "visible", visible: true);
    File.WriteAllBytes(Out("own-visible.pdf"), bytes);
    Console.WriteLine($"OpenSSL {Verify.OpenSslAccepts(Verify.Find(bytes)[^1], certificate, work)}, qpdf --check {Verify.Run(qpdf, "--check", Out("own-visible.pdf"))}");
}

// The Windows certificate store, with a key that cannot be exported. Removed again afterwards.
Console.WriteLine("\n## Own writer: certificate from the Windows store");
{
    using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
    store.Open(OpenFlags.ReadWrite);
    using var installed = X509CertificateLoader.LoadPkcs12FromFile(pfx, password, X509KeyStorageFlags.PersistKeySet);
    store.Add(installed);
    try
    {
        using var fromStore = store.Certificates.Find(X509FindType.FindByThumbprint, installed.Thumbprint, false)[0];
        var bytes = OwnSigner.Sign(File.ReadAllBytes(Out("table.pdf")), Out("table.pdf"), fromStore, "store");
        Console.WriteLine($"signed with the stored key: OpenSSL {Verify.OpenSslAccepts(Verify.Find(bytes)[^1], certificate, work)}");
    }
    finally
    {
        store.Remove(installed);
        using var privateKey = installed.GetRSAPrivateKey();
        if (privateKey is RSACng cng) cng.Key.Delete();
        Console.WriteLine($"test certificate left in the store: {store.Certificates.Find(X509FindType.FindByThumbprint, installed.Thumbprint, false).Count}");
    }
}
return 0;

static byte[] Bytes(object result) => result switch
{
    byte[] bytes => bytes,
    _ => (byte[])(result.GetType().GetProperty("SignedPdf") ?? result.GetType().GetProperty("Data"))!.GetValue(result)!,
};
