using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using VitraPdf.Core;

namespace VitraPdf.Library;

/// <summary>Where someone was in a document and how they were looking at it.</summary>
/// <param name="Down">How far down the page the window starts, as a fraction of the page.</param>
/// <param name="Fit">0: the zoom given; 1: fit width; 2: fit page.</param>
public sealed record ReadingState(int Page, double Down, double Zoom, int Fit, LayoutMode Layout, int Turn);

public sealed record RecentDocument(long Id, string Path, int PageCount, int Page, DateTime LastOpened);

public sealed record Bookmark(long Id, int Page, double Down, string Name, string Colour, string Note);

/// <summary>
/// What VitraPDF remembers about documents, in one SQLite file. Nothing here is ever written
/// into the documents themselves. Safe to call from any thread.
/// </summary>
public sealed class LibraryStore : IDisposable
{
    private readonly object _gate = new();
    private readonly SqliteConnection _database;

    public LibraryStore(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "library.db");
        try
        {
            _database = Open(path);
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 11 or 26) // damaged, or not a database
        {
            // Keep the damaged file: it may still be recoverable, and bookmarks are in it.
            File.Move(path, path + $".damaged-{DateTime.Now:yyyyMMddHHmmss}");
            _database = Open(path);
        }
    }

    private static SqliteConnection Open(string path)
    {
        var database = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            database.Open();
            using var command = database.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                CREATE TABLE IF NOT EXISTS documents (
                    id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    fingerprint TEXT NOT NULL, page_count INTEGER NOT NULL, last_opened TEXT);
                CREATE INDEX IF NOT EXISTS documents_fingerprint ON documents (fingerprint);
                CREATE TABLE IF NOT EXISTS reading_state (
                    document_id INTEGER PRIMARY KEY REFERENCES documents (id), page INTEGER NOT NULL,
                    down REAL NOT NULL, zoom REAL NOT NULL, fit INTEGER NOT NULL, layout INTEGER NOT NULL, turn INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS bookmarks (
                    id INTEGER PRIMARY KEY, document_id INTEGER NOT NULL REFERENCES documents (id), page INTEGER NOT NULL,
                    down REAL NOT NULL, name TEXT NOT NULL, colour TEXT NOT NULL, note TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS session (position INTEGER PRIMARY KEY, path TEXT NOT NULL, active INTEGER NOT NULL);
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>A cheap identity for a file's content: its length and both ends.</summary>
    public static string Fingerprint(string path)
    {
        const int Part = 64 * 1024;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[2 * Part];
        int read = file.ReadAtLeast(buffer.AsSpan(0, Part), Part, throwOnEndOfStream: false);
        if (file.Length > Part)
        {
            file.Position = Math.Max(file.Length - Part, Part);
            read += file.ReadAtLeast(buffer.AsSpan(read, Part), Part, throwOnEndOfStream: false);
        }
        return $"{file.Length}-{Convert.ToHexStringLower(SHA256.HashData(buffer.AsSpan(0, read)))}";
    }

    /// <summary>
    /// The record for a file, made if needed. A file that was renamed or moved is recognised by
    /// its content and keeps its place and bookmarks.
    /// </summary>
    /// <param name="keepHistory">False records nothing about when it was opened.</param>
    public long OpenDocument(string path, string fingerprint, int pageCount, bool keepHistory = true)
    {
        lock (_gate)
        {
            long? id = Scalar("SELECT id FROM documents WHERE path = $a", path) as long?;
            if (id is null)
            {
                var moved = Query("SELECT id, path FROM documents WHERE fingerprint = $a", r => (Id: r.GetInt64(0), Path: r.GetString(1)), fingerprint)
                    .FirstOrDefault(d => !File.Exists(d.Path));
                if (moved.Path is not null) Execute("UPDATE documents SET path = $b WHERE id = $a", id = moved.Id, path);
            }
            id ??= (long)Scalar("INSERT INTO documents (path, fingerprint, page_count) VALUES ($a, $b, $c) RETURNING id", path, fingerprint, pageCount)!;
            Execute("UPDATE documents SET fingerprint = $b, page_count = $c WHERE id = $a", id, fingerprint, pageCount);
            if (keepHistory) Execute("UPDATE documents SET last_opened = $b WHERE id = $a", id, Now());
            return id.Value;
        }
    }

    public ReadingState? GetState(long document)
    {
        lock (_gate)
            return Query("SELECT page, down, zoom, fit, layout, turn FROM reading_state WHERE document_id = $a",
                r => new ReadingState(r.GetInt32(0), r.GetDouble(1), r.GetDouble(2), r.GetInt32(3), (LayoutMode)r.GetInt32(4), r.GetInt32(5)),
                document).FirstOrDefault();
    }

    public void SaveState(long document, ReadingState state)
    {
        lock (_gate)
            Execute("INSERT OR REPLACE INTO reading_state VALUES ($a, $b, $c, $d, $e, $f, $g)",
                document, state.Page, state.Down, state.Zoom, state.Fit, (int)state.Layout, state.Turn);
    }

    /// <summary>The most recently opened first.</summary>
    public IReadOnlyList<RecentDocument> Recent(int limit)
    {
        lock (_gate)
            return Query("""
                SELECT d.id, d.path, d.page_count, COALESCE(s.page, 0), d.last_opened
                FROM documents d LEFT JOIN reading_state s ON s.document_id = d.id
                WHERE d.last_opened IS NOT NULL ORDER BY d.last_opened DESC LIMIT $a
                """,
                r => new RecentDocument(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3),
                    DateTime.Parse(r.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)),
                limit);
    }

    /// <summary>Takes one document out of the history. Its bookmarks stay.</summary>
    public void Forget(long document)
    {
        lock (_gate)
        {
            Execute("UPDATE documents SET last_opened = NULL WHERE id = $a", document);
            Execute("DELETE FROM reading_state WHERE document_id = $a", document);
        }
    }

    /// <summary>Forgets what was opened and where. Bookmarks stay, because they were made on purpose.</summary>
    public void ClearHistory()
    {
        lock (_gate)
        {
            Execute("UPDATE documents SET last_opened = NULL");
            Execute("DELETE FROM reading_state");
            Execute("DELETE FROM session");
            Execute("DELETE FROM documents WHERE id NOT IN (SELECT document_id FROM bookmarks)");
            Execute("VACUUM"); // so removed paths do not linger in the file
            Execute("PRAGMA wal_checkpoint(TRUNCATE)");
        }
    }

    public IReadOnlyList<Bookmark> Bookmarks(long document)
    {
        lock (_gate)
            return Query("SELECT id, page, down, name, colour, note FROM bookmarks WHERE document_id = $a ORDER BY page, down",
                r => new Bookmark(r.GetInt64(0), r.GetInt32(1), r.GetDouble(2), r.GetString(3), r.GetString(4), r.GetString(5)), document);
    }

    public long AddBookmark(long document, int page, double down, string name, string colour = "", string note = "")
    {
        lock (_gate)
            return (long)Scalar("INSERT INTO bookmarks (document_id, page, down, name, colour, note) VALUES ($a, $b, $c, $d, $e, $f) RETURNING id",
                document, page, down, name, colour, note)!;
    }

    public void UpdateBookmark(Bookmark bookmark)
    {
        lock (_gate)
            Execute("UPDATE bookmarks SET name = $b, colour = $c, note = $d WHERE id = $a", bookmark.Id, bookmark.Name, bookmark.Colour, bookmark.Note);
    }

    /// <summary>Follows bookmarks to where their pages are after the document was edited.</summary>
    public void MoveBookmarks(long document, IReadOnlyDictionary<long, int> pages)
    {
        lock (_gate)
        {
            using var transaction = _database.BeginTransaction();
            foreach (var (id, page) in pages) Execute("UPDATE bookmarks SET page = $c WHERE id = $a AND document_id = $b", id, document, page);
            transaction.Commit();
        }
    }

    public void RemoveBookmark(long id)
    {
        lock (_gate) Execute("DELETE FROM bookmarks WHERE id = $a", id);
    }

    /// <summary>The tabs to reopen next time, and which one was in front (-1 for none).</summary>
    public void SaveSession(IReadOnlyList<string> paths, int active)
    {
        lock (_gate)
        {
            using var transaction = _database.BeginTransaction();
            Execute("DELETE FROM session");
            for (int i = 0; i < paths.Count; i++) Execute("INSERT INTO session VALUES ($a, $b, $c)", i, paths[i], i == active ? 1 : 0);
            transaction.Commit();
        }
    }

    public (IReadOnlyList<string> Paths, int Active) Session()
    {
        lock (_gate)
        {
            var rows = Query("SELECT path, active FROM session ORDER BY position", r => (Path: r.GetString(0), Active: r.GetInt32(1) != 0));
            return (rows.Select(r => r.Path).ToList(), rows.FindIndex(r => r.Active));
        }
    }

    private static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private SqliteCommand Command(string sql, object?[] values)
    {
        var command = _database.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"${(char)('a' + i)}", values[i] ?? DBNull.Value);
        return command;
    }

    private void Execute(string sql, params object?[] values)
    {
        using var command = Command(sql, values);
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params object?[] values)
    {
        using var command = Command(sql, values);
        return command.ExecuteScalar();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params object?[] values)
    {
        using var command = Command(sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    public void Dispose() => _database.Dispose();
}
