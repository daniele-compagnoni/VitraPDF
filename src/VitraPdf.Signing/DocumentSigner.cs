using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VitraPdf.Signing;

public enum SignResult
{
    Ok,
    NeedsPassword,
    Damaged,
    NotAllowed,
    Certified,
    Unsupported,
    Failed,
    /// <summary>No key to sign with, or the person declined to use it.</summary>
    NoKey,
    NoTimestamp,
    /// <summary>The signed file is fine but could not be put in place.</summary>
    CannotReplace,
}

/// <summary>The two jobs that read an untrusted file, done wherever the caller wants them done.</summary>
public interface ISignatureWork
{
    Task<PrepareStatus> PrepareAsync(PrepareRequest request, CancellationToken cancel);

    Task<IReadOnlyList<FoundSignature>?> ReadAsync(string path, string? password, CancellationToken cancel);
}

/// <summary>Both jobs in this process, for tests.</summary>
public sealed class LocalSignatureWork : ISignatureWork
{
    public Task<PrepareStatus> PrepareAsync(PrepareRequest request, CancellationToken cancel) => Task.FromResult(SignaturePreparer.Prepare(request));

    public Task<IReadOnlyList<FoundSignature>?> ReadAsync(string path, string? password, CancellationToken cancel) => Task.FromResult(SignatureReader.Read(path, password));
}

/// <summary>Signing and checking a whole document.</summary>
public static class DocumentSigner
{
    /// <summary>
    /// Writes a signed copy of a document. The copy is checked before it is put in place, and nothing
    /// is left behind when any step fails.
    /// </summary>
    /// <param name="request">Its Source is the document; its Output is replaced by a temporary file.</param>
    public static async Task<SignResult> SignAsync(ISignatureWork work, PrepareRequest request, string target,
        X509Certificate2 certificate, X509Certificate2Collection? chain = null, TimestampSource? timestamp = null,
        CancellationToken cancel = default)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, $".{Guid.NewGuid():N}.vitrapdf-tmp");
        try
        {
            var status = await work.PrepareAsync(request with { Output = temporary }, cancel);
            if (status != PrepareStatus.Ok) return Enum.Parse<SignResult>(status.ToString());

            // Only ever sign the document as it was, with something after it.
            var original = await File.ReadAllBytesAsync(request.Source, cancel);
            var file = await File.ReadAllBytesAsync(temporary, cancel);
            if (file.Length <= original.Length || !file.AsSpan().StartsWith(original)) return SignResult.Failed;

            try
            {
                await Sealer.SealAsync(file, certificate, chain, timestamp, cancel);
            }
            catch (TimestampException)
            {
                return SignResult.NoTimestamp;
            }
            catch (CryptographicException)
            {
                return SignResult.NoKey;
            }
            await File.WriteAllBytesAsync(temporary, file, cancel);

            var found = await work.ReadAsync(temporary, request.Password, cancel);
            if (found is null || !Verifier.Check(file, found).Any(r => r.State == SignatureState.Intact)) return SignResult.Failed;

            try
            {
                File.Move(temporary, target, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return SignResult.CannotReplace;
            }
            return SignResult.Ok;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return SignResult.Failed;
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <returns>Null when the document cannot be read.</returns>
    public static async Task<IReadOnlyList<SignatureReport>?> CheckAsync(ISignatureWork work, string path, string? password,
        CancellationToken cancel = default)
    {
        if (await work.ReadAsync(path, password, cancel) is not { } found) return null;
        if (found.Count == 0) return [];
        try
        {
            var file = await File.ReadAllBytesAsync(path, cancel);
            return await Task.Run(() => Verifier.Check(file, found), cancel);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

internal sealed record SignJob(PrepareRequest? Prepare = null, string? Read = null, string? Password = null);

[JsonSerializable(typeof(SignJob))]
[JsonSerializable(typeof(IReadOnlyList<FoundSignature>))]
internal sealed partial class SignJson : JsonSerializerContext;

/// <summary>
/// Both jobs in a process of their own, so a file that upsets qpdf cannot take the app down. The job
/// goes in on standard input, which keeps the file's password off the command line.
/// </summary>
public sealed class SignatureWorker(string executable, string argument) : ISignatureWork
{
    /// <summary>The worker side. For preparing, the exit code is the outcome; for reading, the list goes out as JSON.</summary>
    public static int Run(Stream input, Stream output)
    {
        var job = JsonSerializer.Deserialize(input, SignJson.Default.SignJob);
        if (job?.Prepare is { } request) return (int)SignaturePreparer.Prepare(request);
        if (job?.Read is not { } path || SignatureReader.Read(path, job.Password) is not { } found) return (int)PrepareStatus.Failed;
        JsonSerializer.Serialize(output, found, SignJson.Default.IReadOnlyListFoundSignature);
        output.Flush();
        return 0;
    }

    public async Task<PrepareStatus> PrepareAsync(PrepareRequest request, CancellationToken cancel)
    {
        var (code, _) = await AskAsync(new SignJob(request), cancel);
        return Enum.IsDefined((PrepareStatus)code) ? (PrepareStatus)code : PrepareStatus.Failed;
    }

    public async Task<IReadOnlyList<FoundSignature>?> ReadAsync(string path, string? password, CancellationToken cancel)
    {
        var (code, output) = await AskAsync(new SignJob(Read: path, Password: password), cancel);
        try
        {
            return code == 0 ? JsonSerializer.Deserialize(output, SignJson.Default.IReadOnlyListFoundSignature) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<(int Code, byte[] Output)> AskAsync(SignJob job, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(executable, argument)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        using var process = Process.Start(start) ?? throw new IOException("The signing worker did not start.");
        try
        {
            using var output = new MemoryStream();
            var reading = process.StandardOutput.BaseStream.CopyToAsync(output, cancel);
            try
            {
                await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, job, SignJson.Default.SignJob, cancel);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It ended before reading everything; the exit code says how.
            }
            await reading;
            await process.WaitForExitAsync(cancel);
            return (process.ExitCode, output.ToArray());
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
