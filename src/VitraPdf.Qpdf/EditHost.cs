using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using VitraPdf.Core;

namespace VitraPdf.Qpdf;

[JsonSerializable(typeof(EditJob))]
[JsonSerializable(typeof(InspectRequest))]
[JsonSerializable(typeof(DocumentDetails))]
[JsonSerializable(typeof(PageMarks))]
internal sealed partial class EditJson : JsonSerializerContext;

/// <summary>
/// Runs a job in a process of its own, so a file that upsets qpdf cannot take the app down.
/// The job goes in on standard input, which keeps passwords off the command line.
/// </summary>
public static class EditHost
{
    /// <summary>The worker side: one job, then the process ends. The exit code is the outcome.</summary>
    public static int Run(Stream input, IPictureShrinker? shrinker = null)
    {
        var job = JsonSerializer.Deserialize(input, EditJson.Default.EditJob);
        return (int)(job is null ? EditStatus.Failed : PageEditor.Write(job, shrinker));
    }

    /// <summary>The worker side of reading a document's details, which go out as JSON.</summary>
    public static int Inspect(Stream input, Stream output, Action? restrict = null)
    {
        var request = JsonSerializer.Deserialize(input, EditJson.Default.InspectRequest);
        if (request is null) return (int)EditStatus.Failed;
        if (request.Output is null) restrict?.Invoke(); // only saving an attachment has anything to write
        try
        {
            using var pdf = Qpdf.Open(request.Path, request.Password);
            if (request is { Attachment: { } name, Output: { } target })
            {
                if (Structure.AttachmentData(pdf, name) is not { } data) return (int)EditStatus.Failed;
                SafeFile.Write(target, data);
                return (int)EditStatus.Ok;
            }
            if (request.Marks) JsonSerializer.Serialize(output, Annotations.Read(pdf), EditJson.Default.PageMarks);
            else JsonSerializer.Serialize(output, Properties.Read(pdf), EditJson.Default.DocumentDetails);
            return (int)EditStatus.Ok;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (int)EditStatus.Failed;
        }
        catch (QpdfException error)
        {
            return (int)(error.NeedsPassword ? EditStatus.NeedsPassword : EditStatus.Failed);
        }
    }

    /// <returns>Null when the document cannot be read.</returns>
    public static async Task<DocumentDetails?> InspectInWorker(string executable, string argument, SourceFile file, CancellationToken cancel = default)
    {
        var output = await AskWorker(executable, argument, new InspectRequest(file.Path, file.Password), cancel);
        try
        {
            return output is null ? null : JsonSerializer.Deserialize(output, EditJson.Default.DocumentDetails);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <returns>Every page's annotations and form boxes, or null when the document cannot be read.</returns>
    public static async Task<PageMarks?> MarksInWorker(string executable, string argument, SourceFile file, CancellationToken cancel = default)
    {
        var output = await AskWorker(executable, argument, new InspectRequest(file.Path, file.Password, Marks: true), cancel);
        try
        {
            return output is null ? null : JsonSerializer.Deserialize(output, EditJson.Default.PageMarks);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The same in this process, for tests.</summary>
    public static PageMarks ReadMarks(string path, string? password = null)
    {
        using var pdf = Qpdf.Open(path, password);
        return Annotations.Read(pdf);
    }

    /// <returns>Whether the attachment was written.</returns>
    public static async Task<bool> SaveAttachmentInWorker(string executable, string argument, SourceFile file, string name, string output,
        CancellationToken cancel = default) =>
        await AskWorker(executable, argument, new InspectRequest(file.Path, file.Password, name, output), cancel) is not null;

    /// <returns>What the worker wrote back, or null when it failed.</returns>
    private static async Task<byte[]?> AskWorker(string executable, string argument, InspectRequest request, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(executable, argument)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        using var process = Process.Start(start) ?? throw new IOException("The reading worker did not start.");
        try
        {
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, request, EditJson.Default.InspectRequest, cancel);
            process.StandardInput.Close();
            using var output = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(output, cancel);
            await process.WaitForExitAsync(cancel);
            return process.ExitCode == (int)EditStatus.Ok ? output.ToArray() : null;
        }
        catch (IOException)
        {
            return null;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    public static JobRunner InWorker(string executable, string argument) => async (job, cancel) =>
    {
        var start = new ProcessStartInfo(executable, argument)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
        };
        using var process = Process.Start(start) ?? throw new IOException("The editing worker did not start.");
        try
        {
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, job, EditJson.Default.EditJob, cancel);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        catch (IOException)
        {
            await process.WaitForExitAsync(cancel); // it ended before reading everything
        }
        // Anything else is a crash.
        return Enum.IsDefined((EditStatus)process.ExitCode) ? (EditStatus)process.ExitCode : EditStatus.Failed;
    };
}
