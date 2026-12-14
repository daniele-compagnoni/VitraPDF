using System.Security.Cryptography;
using VitraPdf.Core;

namespace VitraPdf.Library;

/// <summary>
/// Keeps the library in step with its folders, and reads the files in it, on one quiet thread.
/// Files are only ever read.
/// </summary>
public sealed class LibraryIndexer : IDisposable
{
    // Windows marks files that are only in the cloud with these; reading one downloads it.
    private const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2), Again = TimeSpan.FromMinutes(15), PausedCheck = TimeSpan.FromMinutes(1);

    private readonly LibraryStore _store;
    private readonly Func<string, CancellationToken, ExtractedDocument> _read;
    private readonly Func<bool> _paused;
    private readonly string? _ignored;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _wake = new(true);
    private readonly Timer _settled;
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private Thread? _thread;

    /// <param name="read">Reads one document; may be slow. It is called from the indexer's thread only.</param>
    /// <param name="paused">True while reading should wait, such as on battery saver.</param>
    /// <param name="ignored">A folder never to take files from: VitraPDF's own.</param>
    public LibraryIndexer(LibraryStore store, Func<string, CancellationToken, ExtractedDocument> read,
        Func<bool>? paused = null, string? ignored = null)
    {
        (_store, _read, _ignored) = (store, read, ignored);
        _paused = paused ?? (() => false);
        _settled = new Timer(_ => _wake.Set());
    }

    /// <summary>Something in the library changed, or another file was read. The argument is how many wait.</summary>
    public event Action<int>? Changed;

    public event Action<Exception>? Failed;

    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "library", Priority = ThreadPriority.Lowest };
        _thread.Start();
    }

    /// <summary>Looks again now: folders or files were added.</summary>
    public void Wake() => _wake.Set();

    private void Loop()
    {
        var cancel = _stop.Token;
        var waits = new[] { _wake, cancel.WaitHandle };
        while (!cancel.IsCancellationRequested)
        {
            var wait = Again;
            try
            {
                if (WaitHandle.WaitAny(waits, 0) == 1) return;
                Watch();
                RunOnce(cancel);
                if (_paused()) wait = PausedCheck;
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                return; // closing: whatever it was, it no longer matters
            }
            catch (Exception error)
            {
                Failed?.Invoke(error); // housekeeping must never take the app down
            }
            WaitHandle.WaitAny(waits, wait);
        }
    }

    /// <summary>Scans, then reads what is waiting.</summary>
    public void RunOnce(CancellationToken cancel = default)
    {
        bool changed = Scan(cancel);
        var pending = _store.Pending();
        if (changed) Changed?.Invoke(pending.Count);
        for (int i = 0; i < pending.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (_paused()) return;
            Read(pending[i].Id, pending[i].Path, cancel);
            Changed?.Invoke(pending.Count - i - 1);
        }
    }

    private void Read(long id, string path, CancellationToken cancel)
    {
        try
        {
            if ((File.GetAttributes(path) & OnlineOnly) != 0)
            {
                _store.SetIndex(id, IndexStatus.OnlineOnly);
                return;
            }
            string hash;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                hash = Convert.ToHexStringLower(SHA256.HashData(file));
            _store.SaveIndex(id, _read(path, cancel), hash);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Busy or gone just now: it stays waiting, and the next scan tries again.
        }
    }

    // ---- what is on the disk ----

    /// <returns>Whether anything about the library changed.</returns>
    public bool Scan(CancellationToken cancel = default)
    {
        var known = new Dictionary<string, KnownFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in _store.KnownFiles()) known.TryAdd(file.Path, file);
        // Where a file that turns up under a new name may have come from.
        var byContent = known.Values.Where(f => f.Member != -1 && f.Fingerprint.Length > 0).ToLookup(f => f.Fingerprint);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moved = new HashSet<long>();
        bool changed = false;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            MaxRecursionDepth = 32, // a junction can lead back up
        };
        foreach (var folder in _store.Folders())
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.pdf", options))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (_ignored is not null && LibraryStore.IsUnder(file.FullName, _ignored)) continue;
                    if (seen.Add(file.FullName)) changed |= Found(file);
                }
            }
            catch (IOException)
            {
                // A drive pulled out half way: what was not reached is checked below.
            }
        }

        // Files added by hand, and those a folder no longer has.
        foreach (var record in known.Values)
        {
            if (record.Member != 1 || seen.Contains(record.Path) || moved.Contains(record.Id)) continue;
            cancel.ThrowIfCancellationRequested();
            var file = new FileInfo(record.Path);
            if (file.Exists) changed |= Found(file);
            else if (!record.Missing)
            {
                _store.SetMissing(record.Id, true);
                changed = true;
            }
        }
        return changed;

        bool Found(FileInfo file)
        {
            try
            {
                long size = file.Length, modified = file.LastWriteTimeUtc.Ticks;
                bool online = (file.Attributes & OnlineOnly) != 0;
                known.TryGetValue(file.FullName, out var record);
                if (record is { Member: -1 }) return false;
                if (record is { Member: 1, Missing: false } && record.Size == size && record.Modified == modified
                    && (record.Index == IndexStatus.OnlineOnly) == online) return false;

                var fingerprint = online ? "" : LibraryStore.Fingerprint(file.FullName);
                if (record is null && fingerprint.Length > 0
                    && byContent[fingerprint].FirstOrDefault(f => !moved.Contains(f.Id) && !File.Exists(f.Path)) is { } old)
                {
                    _store.Moved(old.Id, file.FullName);
                    moved.Add(old.Id);
                }
                var id = _store.Note(file.FullName, fingerprint, size, modified);
                if (online) _store.SetIndex(id, IndexStatus.OnlineOnly);
                else if (record is { Index: IndexStatus.OnlineOnly }) _store.SetIndex(id, IndexStatus.Pending);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false; // being written; the next change to it brings us back
            }
        }
    }

    /// <summary>Watches the folders there are now.</summary>
    private void Watch()
    {
        var folders = _store.Folders().Where(Directory.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _watchers.Keys.Where(k => !folders.Contains(k)).ToArray())
        {
            _watchers[gone].Dispose();
            _watchers.Remove(gone);
        }
        foreach (var folder in folders.Where(f => !_watchers.ContainsKey(f)))
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 32 * 1024,
                };
                watcher.Created += OnDisk;
                watcher.Changed += OnDisk;
                watcher.Deleted += OnDisk;
                watcher.Renamed += OnDisk;
                watcher.Error += (_, _) => Later();
                watcher.EnableRaisingEvents = true;
                _watchers.Add(folder, watcher);
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Failed?.Invoke(error); // the regular scan still covers it
            }
        }
    }

    private void OnDisk(object sender, FileSystemEventArgs e)
    {
        // A PDF, or what may be a folder: its files do not report themselves when it is moved.
        var extension = Path.GetExtension(e.FullPath);
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || (e.ChangeType != WatcherChangeTypes.Changed
            && (extension.Length == 0 || Directory.Exists(e.FullPath) || e is RenamedEventArgs))) Later();
    }

    private void Later()
    {
        if (!_stop.IsCancellationRequested) _settled.Change(Settle, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var watcher in _watchers.Values.ToArray()) watcher.Dispose();
        _settled.Dispose();
        // The read in hand may take a while; the thread is a background one and need not be waited for long.
        _thread?.Join(3000);
    }
}
