using VitraPdf.Core;

namespace VitraPdf.Qpdf;

/// <summary>Does a job, normally in a process of its own.</summary>
public delegate Task<EditStatus> JobRunner(EditJob job, CancellationToken cancel);

public enum SaveResult
{
    Ok,
    /// <summary>Another program changed the file since it was last read or written here.</summary>
    ChangedOutside,
    /// <summary>A source is damaged. The original must not be replaced.</summary>
    Damaged,
    NeedsPassword,
    /// <summary>The new file could not be produced.</summary>
    Failed,
    /// <summary>The new file is fine but could not be put in place: read-only, locked, disk full.</summary>
    CannotReplace,
}

/// <summary>
/// The editing of one document. Edits are only described (see <see cref="EditState"/>) until saved.
/// The files they refer to are private copies, so saving, or another program, cannot change them
/// underneath; that is also why undo still works after saving.
/// </summary>
public sealed class EditSession : IDisposable
{
    private readonly string _work;
    private readonly JobRunner _run;
    private readonly List<SourceFile> _inserted = [];
    private (long Length, DateTime Written) _stamp;
    private readonly int _pageCount;

    /// <param name="workRoot">Where private copies go; a folder of its own is made inside.</param>
    public EditSession(string path, string? password, int pageCount, string workRoot, JobRunner run)
    {
        FilePath = path;
        Original = new SourceFile(path, password);
        FilePassword = password;
        History = new EditHistory(EditState.Unchanged(pageCount));
        _pageCount = pageCount;
        _work = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
        _run = run;
        _stamp = Stamp(path);
    }

    /// <summary>The user's file: where Save writes.</summary>
    public string FilePath { get; private set; }

    /// <summary>Source 0 of the pages. The file itself until the first save, then a copy of how it was.</summary>
    public SourceFile Original { get; private set; }

    /// <summary>What opens <see cref="FilePath"/>. It differs from the original's once protection was changed.</summary>
    public string? FilePassword { get; private set; }

    /// <summary>Sources 1 and up.</summary>
    public IReadOnlyList<SourceFile> Inserted => _inserted;

    public EditHistory History { get; }

    public bool ChangedOutside => Stamp(FilePath) != _stamp;

    /// <summary>A new file name in the private folder.</summary>
    public string NewWorkFile(string extension = ".pdf")
    {
        Directory.CreateDirectory(_work);
        return Path.Combine(_work, Guid.NewGuid().ToString("N") + extension);
    }

    /// <summary>Takes a file to insert pages from; pages then refer to it by the number returned.</summary>
    public int AddSource(string path, string? password = null)
    {
        if (!path.StartsWith(_work, StringComparison.OrdinalIgnoreCase))
        {
            var copy = NewWorkFile();
            File.Copy(path, copy);
            path = copy;
        }
        _inserted.Add(new SourceFile(path, password));
        return _inserted.Count;
    }

    /// <summary>Takes a private copy of a file, to attach when the document is saved.</summary>
    public string KeepCopy(string path)
    {
        var copy = NewWorkFile(".attached");
        File.Copy(path, copy);
        return copy;
    }

    /// <summary>Writes some or all pages, as edited, to a new file: for extracting and printing.</summary>
    /// <param name="state">The annotations and field values to put on them.</param>
    /// <param name="flatten">Draw those into the pages, so they can no longer be changed.</param>
    public Task<EditStatus> WriteCopyAsync(string output, IReadOnlyList<PageSlot> pages, EditState? state = null, bool flatten = false,
        CancellationToken cancel = default) =>
        _run(new EditJob(Original.Path, Original.Password, _inserted.ToArray(), pages, output, AllowDamaged: true,
            Marks: state?.Marks, Removed: state?.Removed, Fields: state?.Fields, Flatten: flatten), cancel);

    /// <summary>
    /// Writes one page with its annotations and field values, to be looked at before saving. The page
    /// is as its source has it, unturned.
    /// </summary>
    /// <returns>The file and the password that opens it, or null when it could not be made.</returns>
    public async Task<SourceFile?> PreviewAsync(PageSlot slot, EditState state, CancellationToken cancel = default)
    {
        var source = slot.Source == 0 ? Original : _inserted[slot.Source - 1];
        var page = new PageRef(1, slot.Page, slot.Copy);
        // What was protected stays protected while it lies in the work folder.
        var secret = source.Password is null ? null : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var output = NewWorkFile();
        var job = new EditJob("", null, [source], [slot with { Source = 1, Turn = 0 }], output, AllowDamaged: true,
            Security: secret is null ? null : new SecurityChange(false, secret, secret),
            Marks: state.Marks?.Where(m => m.Page == slot.Ref).Select(m => m with { Page = page }).ToArray(),
            Removed: state.Removed?.Where(r => r.Page == slot.Ref).Select(r => r with { Page = page }).ToArray(),
            Fields: state.Fields?.Where(f => f.Source == slot.Source).Select(f => f with { Source = 1 }).ToArray(),
            Preview: true);
        return await _run(job, cancel) == EditStatus.Ok ? new SourceFile(output, secret) : null;
    }

    /// <summary>Writes the whole document as edited to a new file, leaving this editing as it is.</summary>
    /// <param name="flatten">Draw annotations and fields into the pages.</param>
    /// <param name="finish">Cropping, page numbers, a watermark or compression for the copy.</param>
    public Task<EditStatus> ExportAsync(string output, bool flatten = false, Finish? finish = null, CancellationToken cancel = default) =>
        _run(Job(History.Current, output, allowDamaged: true) with { Flatten = flatten, Finish = finish }, cancel);

    private EditJob Job(EditState state, string output, bool allowDamaged) => new(Original.Path, Original.Password, _inserted.ToArray(),
        state.Pages, output, allowDamaged, state.Properties, state.Security, state.Outline, state.Attachments, state.Labels,
        Marks: state.Marks, Removed: state.Removed, Fields: state.Fields, SourcePages: _pageCount);

    /// <param name="target">The file itself, or another one for Save As, which then becomes the file.</param>
    /// <param name="backup">Keep what was there before as a .bak file beside it.</param>
    /// <param name="verbatim">With nothing changed, another file gets the same bytes rather than a rewritten copy, which would break a signature.</param>
    public async Task<SaveResult> SaveAsync(string target, bool backup = false, bool verbatim = false, CancellationToken cancel = default)
    {
        bool same = string.Equals(target, FilePath, StringComparison.OrdinalIgnoreCase);
        if (same && ChangedOutside) return SaveResult.ChangedOutside;

        // Written beside the target, so that putting it in place is a single step on one disk.
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, $".{Guid.NewGuid():N}.vitrapdf-tmp");
        try
        {
            KeepOriginal();
            var saving = History.Current;
            // Saving beside a damaged file is how its repaired form is kept; replacing it is not allowed.
            var job = Job(saving, temporary, allowDamaged: !same);
            bool asItIs = verbatim && !same && !History.IsModified;
            if (asItIs)
            {
                if (ChangedOutside) return SaveResult.ChangedOutside;
                File.Copy(FilePath, temporary);
                File.SetAttributes(temporary, FileAttributes.Normal);
            }
            switch (asItIs ? EditStatus.Ok : await _run(job, cancel))
            {
                case EditStatus.NeedsPassword: return SaveResult.NeedsPassword;
                case EditStatus.Damaged: return SaveResult.Damaged;
                case not EditStatus.Ok: return SaveResult.Failed;
            }
            if (same && ChangedOutside) return SaveResult.ChangedOutside;

            try
            {
                SafeFile.Flush(temporary); // or a power cut could leave an empty file in the document's place
                if (File.Exists(target)) File.Replace(temporary, target, backup ? target + ".bak" : null, ignoreMetadataErrors: true);
                else File.Move(temporary, target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return SaveResult.CannotReplace;
            }

            FilePath = target;
            _stamp = Stamp(target);
            History.MarkSaved(saving);
            FilePassword = saving.Security switch
            {
                null => Original.Password,
                { Remove: true } => null,
                _ => saving.Security.OwnerPassword,
            };
            return SaveResult.Ok;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return SaveResult.Failed;
        }
        finally
        {
            Delete(() => File.Delete(temporary));
        }
    }

    /// <summary>The owner password, once given, so that what is written is permitted.</summary>
    public void UsePassword(string password)
    {
        Original = Original with { Password = password };
        FilePassword = password;
    }

    /// <summary>
    /// Makes source 0 a private copy, if it is not one yet. Saving does this itself; a viewer calls
    /// it first so as to switch to the copy before the file changes.
    /// </summary>
    public void KeepOriginal()
    {
        if (Original.Path.StartsWith(_work, StringComparison.OrdinalIgnoreCase)) return;
        var copy = NewWorkFile();
        File.Copy(Original.Path, copy);
        File.SetAttributes(copy, FileAttributes.Normal);
        Original = Original with { Path = copy };
    }

    private static (long, DateTime) Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.Length, file.LastWriteTimeUtc) : default;
    }

    public void Dispose() => Delete(() =>
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, recursive: true);
    });

    private static void Delete(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left for the clearing-out at the next start.
        }
    }
}
