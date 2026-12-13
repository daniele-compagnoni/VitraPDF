using System.Diagnostics;
using System.Formats.Asn1;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

internal sealed unsafe partial class Qpdf
{
    public int Generation(uint o) => Checked(qpdf_oh_get_generation(_q, o));

    /// <summary>"12 0 R" for an indirect object, the value itself otherwise.</summary>
    public string Reference(uint o) => Text(qpdf_oh_unparse(_q, o));

    public List<string> Keys(uint dictionary)
    {
        var keys = new List<string>();
        qpdf_oh_begin_dict_key_iter(_q, dictionary);
        while (qpdf_oh_dict_more_keys(_q) != 0) keys.Add(Text(qpdf_oh_dict_next_key(_q)));
        Check();
        return keys;
    }

    [LibraryImport(Dll)] private static partial nint qpdf_oh_unparse(nint q, uint o);
    [LibraryImport(Dll)] private static partial void qpdf_oh_begin_dict_key_iter(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_dict_more_keys(nint q);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_dict_next_key(nint q);
}

/// <summary>Checks a signature with tools that share no code with whatever made it.</summary>
internal static partial class Verify
{
    private const string OpenSsl = @"C:\Program Files\Git\usr\bin\openssl.exe";

    public sealed record Signature(int[] Range, byte[] Cms, byte[] Signed, bool CoversWholeFile);

    public static List<Signature> Find(byte[] file)
    {
        var text = Encoding.Latin1.GetString(file);
        var list = new List<Signature>();
        foreach (Match match in ByteRange().Matches(text))
        {
            var r = Enumerable.Range(1, 4).Select(i => int.Parse(match.Groups[i].Value)).ToArray();
            var hex = text[(r[0] + r[1] + 1)..(r[2] - 1)];
            var padded = Convert.FromHexString(hex);
            AsnDecoder.ReadEncodedValue(padded, AsnEncodingRules.BER, out _, out _, out int length);
            var signed = file[r[0]..(r[0] + r[1])].Concat(file[r[2]..(r[2] + r[3])]).ToArray();
            bool whole = r[0] == 0 && text[r[1]] == '<' && text[r[2] - 1] == '>' && r[2] + r[3] == file.Length;
            list.Add(new Signature(r, padded[..length], signed, whole));
        }
        return list;
    }

    public static bool OpenSslAccepts(Signature signature, X509Certificate2 certificate, string folder)
    {
        var cms = Path.Combine(folder, "signature.der");
        var content = Path.Combine(folder, "signed.bin");
        var pem = Path.Combine(folder, "certificate.pem");
        File.WriteAllBytes(cms, signature.Cms);
        File.WriteAllBytes(content, signature.Signed);
        File.WriteAllText(pem, certificate.ExportCertificatePem());
        return Run(OpenSsl, "cms", "-verify", "-binary", "-inform", "DER", "-in", cms, "-content", content,
            "-CAfile", pem, "-purpose", "any", "-out", Path.Combine(folder, "verified.bin")) == 0;
    }

    public static string OpenSslPath => OpenSsl;

    public static string Output(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return text + errors.Result;
    }

    public static int Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        errors.Wait();
        process.WaitForExit();
        return process.ExitCode;
    }

    [GeneratedRegex(@"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]")]
    private static partial Regex ByteRange();
}
