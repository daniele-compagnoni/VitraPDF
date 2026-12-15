using System.Buffers;
using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace VitraPdf.Signing;

public enum SignatureState
{
    /// <summary>The signature is sound and covers the whole file as it is now.</summary>
    Intact,
    /// <summary>The signature is sound for the file as it was, and something was added afterwards.</summary>
    AddedTo,
    /// <summary>What was signed has been altered, or the signature itself has.</summary>
    Broken,
    /// <summary>A kind of signature VitraPDF cannot check. It may be fine.</summary>
    Unsupported,
}

/// <param name="Signer">Who the certificate says signed.</param>
/// <param name="Trusted">Whether Windows trusts the certificate. Revocation is not checked: that needs the network.</param>
/// <param name="Time">When it was signed: by a timestamp if there is a good one, else by the signer's own clock.</param>
/// <param name="SignedLength">How many bytes from the start of the file are the version that was signed.</param>
public sealed record SignatureReport(SignatureState State, string Field, string Signer, string Issuer, bool Trusted,
    DateTimeOffset? Time, bool Timestamped, string Reason, string Location, long SignedLength);

/// <summary>Checks signatures against the bytes of their file. Works offline.</summary>
public static class Verifier
{
    private static readonly SearchValues<byte> Hex = SearchValues.Create("0123456789abcdefABCDEF"u8);

    public static IReadOnlyList<SignatureReport> Check(byte[] file, IReadOnlyList<FoundSignature> found) =>
        found.Select(signature => One(file, signature)).OrderBy(report => report.SignedLength).ToArray();

    private static SignatureReport One(byte[] file, FoundSignature found)
    {
        var report = new SignatureReport(SignatureState.Broken, found.Field, found.Name, "", false,
            ClaimedTime(found.Date), false, found.Reason, found.Location, 0);
        if (found.SubFilter is not ("adbe.pkcs7.detached" or "ETSI.CAdES.detached")) return report with { State = SignatureState.Unsupported };

        // The signature must cover the file from its first byte, leaving out exactly one thing: itself.
        if (found.ByteRange is not [0, var first, var resume, var rest]) return report;
        if (first <= 0 || resume <= first + 2 || rest < 0 || resume > file.Length || rest > file.Length - resume) return report;
        var gap = file.AsSpan((int)first, (int)(resume - first));
        if (gap[0] != '<' || gap[^1] != '>' || gap[1..^1].IndexOfAnyExcept(Hex) >= 0 || (gap.Length & 1) != 0) return report;
        var inGap = Convert.FromHexString(System.Text.Encoding.ASCII.GetString(gap[1..^1]));
        if (!inGap.AsSpan().SequenceEqual(found.Contents)) return report; // the left-out part is not this signature

        long length = resume + rest;
        report = report with { SignedLength = length };
        SignerInfo signer;
        var cms = new SignedCms(new ContentInfo([.. file.AsSpan(0, (int)first), .. file.AsSpan((int)resume, (int)rest)]), detached: true);
        try
        {
            AsnDecoder.ReadEncodedValue(inGap, AsnEncodingRules.BER, out _, out _, out int used); // the rest is padding
            cms.Decode(inGap.AsSpan(0, used));
            if (cms.SignerInfos.Count != 1) return report with { State = SignatureState.Unsupported };
            signer = cms.SignerInfos[0];
        }
        catch (Exception error) when (error is CryptographicException or AsnContentException)
        {
            return report;
        }

        if (signer.Certificate is { } certificate)
            report = report with
            {
                Signer = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false),
                Issuer = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true),
            };
        try
        {
            cms.CheckSignature(verifySignatureOnly: true);
        }
        catch (CryptographicException)
        {
            return report;
        }

        if (TimestampOf(signer) is { } time) report = report with { Time = time, Timestamped = true };
        bool whole = file.AsSpan((int)length).IndexOfAnyExcept("\r\n"u8) < 0 && file.Length - length <= 2;
        return report with
        {
            State = whole ? SignatureState.Intact : SignatureState.AddedTo,
            Trusted = signer.Certificate is { } cert && IsTrusted(cert, cms.Certificates, report.Timestamped ? report.Time : null),
        };
    }

    private static DateTimeOffset? TimestampOf(SignerInfo signer)
    {
        foreach (var attribute in signer.UnsignedAttributes)
        {
            if (attribute.Oid.Value != Sealer.TimestampAttribute || attribute.Values.Count == 0) continue;
            if (!Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out var token, out _)) continue;
            if (token.VerifySignatureForSignerInfo(signer, out _)) return token.TokenInfo.Timestamp;
        }
        return null;
    }

    private static bool IsTrusted(X509Certificate2 certificate, X509Certificate2Collection included, DateTimeOffset? at)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ExtraStore.AddRange(included);
        if (at is { } time) chain.ChainPolicy.VerificationTime = time.LocalDateTime;
        return chain.Build(certificate);
    }

    private static DateTimeOffset? ClaimedTime(string date)
    {
        var text = date.StartsWith("D:", StringComparison.Ordinal) ? date[2..] : date;
        if (text.Length < 14 || !DateTime.TryParseExact(text[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;
        var offset = TimeSpan.Zero;
        var zone = text[14..].Replace("'", "");
        if (zone.Length >= 3 && zone[0] is '+' or '-' && int.TryParse(zone.AsSpan(1, 2), out int hours) && hours < 14)
        {
            int minutes = zone.Length >= 5 && int.TryParse(zone.AsSpan(3, 2), out int m) && m < 60 ? m : 0;
            offset = new TimeSpan(hours, minutes, 0) * (zone[0] == '-' ? -1 : 1);
        }
        try
        {
            return new DateTimeOffset(local, offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
