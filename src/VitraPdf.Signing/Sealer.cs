using System.Formats.Asn1;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace VitraPdf.Signing;

/// <summary>Asks a timestamp server for proof of when some bytes existed. Takes a DER request, returns the DER reply.</summary>
public delegate Task<byte[]> TimestampSource(byte[] request, CancellationToken cancel);

public sealed class TimestampException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Fills in the empty signature that <see cref="SignaturePreparer"/> left room for.</summary>
public static class Sealer
{
    internal const string TimestampAttribute = "1.2.840.113549.1.9.16.2.14";
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";

    /// <param name="prepared">The prepared file, which is completed in place.</param>
    /// <param name="chain">Other certificates to include, such as those that came with a .pfx file.</param>
    public static async Task SealAsync(byte[] prepared, X509Certificate2 certificate, X509Certificate2Collection? chain = null,
        TimestampSource? timestamp = null, CancellationToken cancel = default)
    {
        int room = SignaturePreparer.ReservedBytes * 2;
        int contents = prepared.AsSpan().LastIndexOf("/Contents <"u8) + "/Contents ".Length;
        int after = contents + room + 2;
        int range = prepared.AsSpan().LastIndexOf(Encoding.ASCII.GetBytes("/ByteRange " + SignaturePreparer.RangePlaceholder)) + "/ByteRange ".Length;
        if (contents < 16 || range < 16 || after > prepared.Length || prepared[after - 1] != '>'
            || prepared.AsSpan(contents + 1, room).IndexOfAnyExcept((byte)'0') >= 0)
            throw new CryptographicException("The file has no empty signature to fill in.");

        Encoding.ASCII.GetBytes($"[0 {contents:D10} {after:D10} {prepared.Length - after:D10}]").CopyTo(prepared, range);
        byte[] signed = [.. prepared.AsSpan(0, contents), .. prepared.AsSpan(after)];

        var cms = new SignedCms(new ContentInfo(signed), detached: true);
        var signer = new CmsSigner(certificate) { DigestAlgorithm = new Oid(Sha256), IncludeOption = X509IncludeOption.EndCertOnly };
        if (chain is not null)
            foreach (var other in chain)
                if (!other.RawData.AsSpan().SequenceEqual(certificate.RawData)) signer.Certificates.Add(other);
        AddIssuers(signer, certificate);
        signer.SignedAttributes.Add(SigningCertificateV2(certificate)); // required by PAdES
        cms.ComputeSignature(signer, silent: false);
        if (timestamp is not null) await StampAsync(cms.SignerInfos[0], timestamp, cancel);

        var encoded = cms.Encode();
        if (encoded.Length > SignaturePreparer.ReservedBytes) throw new CryptographicException("The signature is larger than the room left for it.");
        Encoding.ASCII.GetBytes(Convert.ToHexString(encoded)).CopyTo(prepared, contents + 1);
    }

    /// <summary>The certificates between the signer's and the root, as far as this computer knows them.</summary>
    private static void AddIssuers(CmsSigner signer, X509Certificate2 certificate)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.Build(certificate);
        foreach (var element in chain.ChainElements.Skip(1))
            if (!signer.Certificates.Cast<X509Certificate2>().Any(c => c.RawData.AsSpan().SequenceEqual(element.Certificate.RawData)))
                signer.Certificates.Add(element.Certificate);
    }

    private static AsnEncodedData SigningCertificateV2(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
            writer.WriteOctetString(SHA256.HashData(certificate.RawData));
        return new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), writer.Encode());
    }

    private static async Task StampAsync(SignerInfo signer, TimestampSource source, CancellationToken cancel)
    {
        var request = Rfc3161TimestampRequest.CreateFromSignerInfo(signer, HashAlgorithmName.SHA256,
            nonce: RandomNumberGenerator.GetBytes(8), requestSignerCertificates: true);
        try
        {
            var reply = await source(request.Encode(), cancel);
            var token = request.ProcessResponse(reply, out _); // checks that it answers this request
            signer.AddUnsignedAttribute(new AsnEncodedData(new Oid(TimestampAttribute), token.AsSignedCms().Encode()));
        }
        catch (Exception error) when (error is CryptographicException or HttpRequestException or IOException
            || (error is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            throw new TimestampException("No usable timestamp was received.", error);
        }
    }

    /// <summary>A timestamp server reached over HTTP. Only a fingerprint of the signature is sent to it.</summary>
    public static TimestampSource Server(Uri address) => async (request, cancel) =>
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1 << 20 };
        using var content = new ByteArrayContent(request);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
        using var response = await client.PostAsync(address, content, cancel);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancel);
    };
}
