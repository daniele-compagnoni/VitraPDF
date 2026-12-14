using System.IO.Compression;
using Microsoft.Data.Sqlite;
using VitraPdf.Core;

namespace VitraPdf.Library;

/// <summary>One document of the library.</summary>
/// <param name="Page">For a search, the first page holding what was looked for, or -1.</param>
/// <param name="Snippet">For a search, the words around it.</param>
public sealed record LibraryItem(long Id, string Path, string Title, string Author, string Subject, string Keywords,
    int Year, int PageCount, ReadingStatus Status, bool Favourite, bool Missing, IndexStatus Index, DateTime Added,
    DateTime? Opened, IReadOnlyList<string> Tags, int Page = -1, string Snippet = "");

/// <summary>A file the library has a record of, as a scan needs to see it.</summary>
/// <param name="Member">1: in the library; -1: taken out by hand; 0: only known from being read.</param>
public sealed record KnownFile(long Id, string Path, string Fingerprint, long Size, long Modified,
    IndexStatus Index, bool Missing, int Member, bool ByHand);

/// <summary>A collection picked by hand, or a saved search when it has a query.</summary>
public sealed record Collection(long Id, string Name, LibraryQuery? Query)
{
    public bool IsSmart => Query is not null;
}

/// <summary>Documents that are the same file, or say the same words.</summary>
public sealed record DuplicateGroup(bool SameFile, IReadOnlyList<LibraryItem> Documents);

public enum LibraryOrder
{
    /// <summary>Best match first when searching, otherwise newest in the library.</summary>
    Relevance,
    Name,
    Added,
    Opened,
}

/// <summary>The library itself: folders, documents, their text, tags and collections.</summary>
public sealed partial class LibraryStore
{
    private const int Member = 1, TakenOut = -1;

    private static void Upgrade(SqliteConnection database)
    {
        using var command = database.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        if ((long)command.ExecuteScalar()! >= 2) return;

        using var transaction = database.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = """
            ALTER TABLE documents ADD COLUMN library INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN by_hand INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN size INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN modified INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN indexed INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN missing INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN title TEXT NOT NULL DEFAULT '';
            ALTER TABLE documents ADD COLUMN author TEXT NOT NULL DEFAULT '';
            ALTER TABLE documents ADD COLUMN subject TEXT NOT NULL DEFAULT '';
            ALTER TABLE documents ADD COLUMN keywords TEXT NOT NULL DEFAULT '';
            ALTER TABLE documents ADD COLUMN year INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN content_hash TEXT NOT NULL DEFAULT '';
            ALTER TABLE documents ADD COLUMN likeness INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN status INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN favourite INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE documents ADD COLUMN added TEXT;
            CREATE TABLE folders (path TEXT PRIMARY KEY COLLATE NOCASE);
            CREATE TABLE tags (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE);
            CREATE TABLE document_tags (
                document_id INTEGER NOT NULL REFERENCES documents (id) ON DELETE CASCADE,
                tag_id INTEGER NOT NULL REFERENCES tags (id) ON DELETE CASCADE, PRIMARY KEY (document_id, tag_id));
            CREATE TABLE collections (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE, query TEXT);
            CREATE TABLE collection_documents (
                collection_id INTEGER NOT NULL REFERENCES collections (id) ON DELETE CASCADE,
                document_id INTEGER NOT NULL REFERENCES documents (id) ON DELETE CASCADE, PRIMARY KEY (collection_id, document_id));
            CREATE TABLE pages (id INTEGER PRIMARY KEY,
                document_id INTEGER NOT NULL REFERENCES documents (id) ON DELETE CASCADE, page INTEGER NOT NULL, text TEXT NOT NULL);
            CREATE INDEX pages_document ON pages (document_id);
            CREATE VIRTUAL TABLE page_search USING fts5 (text, content='pages', content_rowid='id', tokenize="unicode61 remove_diacritics 2");
            CREATE TRIGGER pages_added AFTER INSERT ON pages BEGIN
                INSERT INTO page_search (rowid, text) VALUES (new.id, new.text);
            END;
            CREATE TRIGGER pages_removed AFTER DELETE ON pages BEGIN
                INSERT INTO page_search (page_search, rowid, text) VALUES ('delete', old.id, old.text);
            END;
            CREATE TABLE covers (
                document_id INTEGER PRIMARY KEY REFERENCES documents (id) ON DELETE CASCADE,
                width INTEGER NOT NULL, height INTEGER NOT NULL, pixels BLOB NOT NULL);
            CREATE TABLE renames (id INTEGER PRIMARY KEY, source TEXT NOT NULL, target TEXT NOT NULL);
            PRAGMA user_version = 2;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    // ---- folders and what is in the library ----

    public IReadOnlyList<string> Folders()
    {
        lock (_gate) return Query("SELECT path FROM folders ORDER BY path", r => r.GetString(0));
    }

    public void AddFolder(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        lock (_gate)
        {
            Execute("INSERT OR IGNORE INTO folders VALUES ($a)", folder);
            // Watching a folder again brings back what was taken out of it.
            foreach (var file in KnownFiles().Where(f => f.Member == TakenOut && IsUnder(f.Path, folder)))
                Execute("UPDATE documents SET library = 0 WHERE id = $a", file.Id);
        }
    }

    /// <summary>
    /// Stops watching a folder. What was only there because of it leaves the library; the files stay
    /// where they are, and their tags come back if the folder does.
    /// </summary>
    public void RemoveFolder(string folder)
    {
        lock (_gate)
        {
            Execute("DELETE FROM folders WHERE path = $a", folder);
            var others = Folders();
            using var transaction = _database.BeginTransaction();
            foreach (var file in KnownFiles().Where(f => f.Member == Member && !f.ByHand && IsUnder(f.Path, folder)))
                if (!others.Any(other => IsUnder(file.Path, other)))
                    Drop(file.Id, 0);
            transaction.Commit();
        }
    }

    public static bool IsUnder(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Every file with a record, whether or not it is in the library.</summary>
    public IReadOnlyList<KnownFile> KnownFiles()
    {
        lock (_gate)
            return Query("SELECT id, path, fingerprint, size, modified, indexed, missing, library, by_hand FROM documents",
                r => new KnownFile(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4),
                    (IndexStatus)r.GetInt32(5), r.GetInt32(6) != 0, r.GetInt32(7), r.GetInt32(8) != 0));
    }

    /// <summary>Puts a file in the library, or notes that it changed, which has it read again.</summary>
    /// <param name="byHand">Added by the user rather than found in a folder.</param>
    public long Note(string path, string fingerprint, long size, long modified, bool byHand = false)
    {
        lock (_gate)
        {
            var id = Scalar("SELECT id FROM documents WHERE path = $a", path) as long?
                ?? (long)Scalar("INSERT INTO documents (path, fingerprint, page_count) VALUES ($a, $b, 0) RETURNING id", path, fingerprint)!;
            Execute("""
                UPDATE documents SET fingerprint = $b, size = $c, modified = $d, missing = 0, library = 1,
                    by_hand = MAX(by_hand, $e), added = COALESCE(added, $f),
                    indexed = CASE WHEN size = $c AND modified = $d THEN indexed ELSE 0 END
                WHERE id = $a
                """, id, fingerprint, size, modified, byHand ? 1 : 0, Now());
            return id;
        }
    }

    /// <summary>A file in the library turned up under another name. It keeps everything known about it.</summary>
    public void Moved(long document, string path)
    {
        lock (_gate)
        {
            // A record of the new name, from before, would be in the way.
            if (Scalar("SELECT id FROM documents WHERE path = $a AND id <> $b", path, document) is long other) Merge(other, document);
            Execute("UPDATE documents SET path = $b, missing = 0 WHERE id = $a", document, path);
        }
    }

    public void SetMissing(long document, bool missing)
    {
        lock (_gate) Execute("UPDATE documents SET missing = $b WHERE id = $a", document, missing ? 1 : 0);
    }

    public void SetIndex(long document, IndexStatus status)
    {
        lock (_gate) Execute("UPDATE documents SET indexed = $b WHERE id = $a", document, (int)status);
    }

    /// <summary>Takes documents out of the library. The files are not touched.</summary>
    public void Remove(IEnumerable<long> documents)
    {
        lock (_gate)
        {
            using var transaction = _database.BeginTransaction();
            foreach (var id in documents) Drop(id, TakenOut);
            transaction.Commit();
        }
    }

    private void Drop(long document, int member)
    {
        Execute("DELETE FROM pages WHERE document_id = $a", document);
        Execute("DELETE FROM covers WHERE document_id = $a", document);
        Execute("UPDATE documents SET library = $b, by_hand = 0, indexed = 0, size = 0, modified = 0 WHERE id = $a", document, member);
    }

    /// <summary>Gives one record what another had, and drops the other.</summary>
    private void Merge(long from, long into)
    {
        using var transaction = _database.BeginTransaction();
        Execute("INSERT OR IGNORE INTO document_tags SELECT $b, tag_id FROM document_tags WHERE document_id = $a", from, into);
        Execute("INSERT OR IGNORE INTO collection_documents SELECT collection_id, $b FROM collection_documents WHERE document_id = $a", from, into);
        Execute("UPDATE bookmarks SET document_id = $b WHERE document_id = $a", from, into);
        Execute("""
            UPDATE documents SET
                favourite = MAX(favourite, (SELECT favourite FROM documents WHERE id = $a)),
                status = MAX(status, (SELECT status FROM documents WHERE id = $a)),
                by_hand = MAX(by_hand, (SELECT by_hand FROM documents WHERE id = $a))
            WHERE id = $b
            """, from, into);
        foreach (var table in new[] { "pages", "covers", "document_tags", "collection_documents", "reading_state" })
            Execute($"DELETE FROM {table} WHERE document_id = $a", from);
        Execute("DELETE FROM documents WHERE id = $a", from);
        transaction.Commit();
    }

    /// <summary>Points a record at the file it was looking for.</summary>
    public void Relink(long document, string path)
    {
        var file = new FileInfo(path);
        var fingerprint = Fingerprint(path);
        lock (_gate)
        {
            if (Scalar("SELECT path FROM documents WHERE id = $a", document) is string old) FollowOnDesks(old, file.FullName);
            Moved(document, file.FullName);
            Note(file.FullName, fingerprint, file.Length, file.LastWriteTimeUtc.Ticks, byHand: true);
        }
    }

    private void FollowOnDesks(string from, string to)
    {
        foreach (var (id, state) in Query("SELECT id, state FROM desks WHERE state <> ''", r => (r.GetInt64(0), r.GetString(1))))
        {
            var before = DeskState.FromJson(state);
            var after = before.Repath(from, to);
            if (!ReferenceEquals(before, after)) Execute("UPDATE desks SET state = $b WHERE id = $a", id, after.ToJson());
        }
    }

    // ---- what was read from them ----

    /// <summary>Files in the library still to be read.</summary>
    public IReadOnlyList<(long Id, string Path)> Pending()
    {
        lock (_gate)
            return Query("SELECT id, path FROM documents WHERE library = 1 AND missing = 0 AND indexed = 0 ORDER BY modified DESC",
                r => (r.GetInt64(0), r.GetString(1)));
    }

    public void SaveIndex(long document, ExtractedDocument read, string contentHash)
    {
        long likeness = PageWords.Likeness(read.Pages);
        byte[]? cover = read.Cover is null ? null : Pack(read.Cover.Pixels);
        lock (_gate)
        {
            using var transaction = _database.BeginTransaction();
            // It may have been taken out while it was being read.
            if (Scalar("SELECT id FROM documents WHERE id = $a AND library = 1", document) is null) return;

            Execute("DELETE FROM pages WHERE document_id = $a", document);
            for (int page = 0; page < read.Pages.Count; page++)
                if (read.Pages[page].Length > 0)
                    Execute("INSERT INTO pages (document_id, page, text) VALUES ($a, $b, $c)", document, page, read.Pages[page]);

            Execute("DELETE FROM covers WHERE document_id = $a", document);
            if (read.Cover is { } picture)
                Execute("INSERT INTO covers VALUES ($a, $b, $c, $d)", document, picture.Width, picture.Height, cover);

            Execute("""
                UPDATE documents SET indexed = $b, title = $c, author = $d, subject = $e, keywords = $f, year = $g,
                    content_hash = $h, likeness = $i, page_count = CASE WHEN $j > 0 THEN $j ELSE page_count END
                WHERE id = $a
                """, document, (int)read.Status, read.Title, read.Author, read.Subject, read.Keywords, read.Year,
                contentHash, likeness, read.PageCount);
            transaction.Commit();
        }
    }

    public Cover? Cover(long document)
    {
        (int Width, int Height, byte[] Pixels) row;
        lock (_gate)
            row = Query("SELECT width, height, pixels FROM covers WHERE document_id = $a",
                r => (r.GetInt32(0), r.GetInt32(1), (byte[])r[2]), document).FirstOrDefault();
        if (row.Pixels is null) return null;
        var pixels = new byte[row.Width * row.Height * 4];
        using var packed = new DeflateStream(new MemoryStream(row.Pixels), CompressionMode.Decompress);
        packed.ReadExactly(pixels);
        return new Cover(row.Width, row.Height, pixels);
    }

    private static byte[] Pack(byte[] pixels)
    {
        var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(pixels);
        return packed.ToArray();
    }

    // ---- finding ----

    private const int MostSnippets = 200;

    /// <summary>The documents that answer a query.</summary>
    public IReadOnlyList<LibraryItem> Find(LibraryQuery query, LibraryOrder order = LibraryOrder.Relevance)
    {
        lock (_gate)
        {
            var items = Items(query);
            var terms = SearchText.Terms(query.Text);
            if (terms.Count == 0) return Ordered(items, order == LibraryOrder.Relevance ? LibraryOrder.Added : order);

            // Where the words are on a page: the best page of each document, phrase before loose words.
            var queries = SearchText.Queries(query.Text);
            var hits = new Dictionary<long, (long Row, int Page, int Rank, string Query)>();
            int rank = 0;
            foreach (var match in queries)
            {
                foreach (var hit in Query("""
                    SELECT p.document_id, p.id, p.page FROM page_search JOIN pages p ON p.id = page_search.rowid
                    WHERE page_search MATCH $a ORDER BY page_search.rank
                    """, r => (Document: r.GetInt64(0), Row: r.GetInt64(1), Page: r.GetInt32(2)), match))
                    hits.TryAdd(hit.Document, (hit.Row, hit.Page, rank++, match));
            }

            var found = new List<(LibraryItem Item, int Rank)>();
            foreach (var item in items)
            {
                // A name or detail that holds every word counts before any page.
                var details = string.Join('\n', [Path.GetFileName(item.Path), item.Title, item.Author, item.Subject, item.Keywords, .. item.Tags]);
                bool named = terms.All(t => Matching.Contains(details, t.Text));
                if (hits.TryGetValue(item.Id, out var hit)) found.Add((item with { Page = hit.Page }, named ? hit.Rank - rank - 1 : hit.Rank));
                else if (named) found.Add((item, -1));
            }

            var sorted = found.OrderBy(f => f.Rank).Select(f => f.Item).ToList();
            if (order != LibraryOrder.Relevance) sorted = [.. Ordered(sorted, order)];
            for (int i = 0; i < Math.Min(sorted.Count, MostSnippets); i++)
            {
                if (!hits.TryGetValue(sorted[i].Id, out var hit)) continue;
                var snippet = Scalar("SELECT snippet(page_search, 0, '', '', '…', 16) FROM page_search WHERE page_search MATCH $a AND rowid = $b",
                    hit.Query, hit.Row) as string;
                sorted[i] = sorted[i] with { Snippet = snippet ?? "" };
            }
            return sorted;
        }
    }

    private static List<LibraryItem> Ordered(List<LibraryItem> items, LibraryOrder order) => order switch
    {
        LibraryOrder.Name => [.. items.OrderBy(i => Path.GetFileName(i.Path), StringComparer.CurrentCultureIgnoreCase)],
        LibraryOrder.Added => [.. items.OrderByDescending(i => i.Added).ThenBy(i => i.Path, StringComparer.CurrentCultureIgnoreCase)],
        LibraryOrder.Opened => [.. items.OrderByDescending(i => i.Opened ?? DateTime.MinValue)],
        _ => items,
    };

    /// <summary>The library's documents, narrowed by everything in the query except its words.</summary>
    private List<LibraryItem> Items(LibraryQuery query)
    {
        var tags = Query("SELECT dt.document_id, t.name FROM document_tags dt JOIN tags t ON t.id = dt.tag_id ORDER BY t.name",
            r => (Document: r.GetInt64(0), Name: r.GetString(1))).ToLookup(t => t.Document, t => t.Name);

        var where = "library = 1";
        var values = new List<object?>();
        string Value(object value)
        {
            values.Add(value);
            return $"${(char)('a' + values.Count - 1)}";
        }

        if (query.Status is { } status) where += $" AND status = {Value((int)status)}";
        if (query.Favourite) where += " AND favourite = 1";
        if (query.Missing) where += " AND missing = 1";
        if (query.Tag.Length > 0)
            where += $" AND id IN (SELECT document_id FROM document_tags JOIN tags ON tags.id = tag_id WHERE name = {Value(query.Tag)})";
        if (query.Collection != 0)
            where += $" AND id IN (SELECT document_id FROM collection_documents WHERE collection_id = {Value(query.Collection)})";

        return Query($"""
            SELECT id, path, title, author, subject, keywords, year, page_count, status, favourite, missing, indexed, added, last_opened
            FROM documents WHERE {where}
            """,
            r => new LibraryItem(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                r.GetInt32(6), r.GetInt32(7), (ReadingStatus)r.GetInt32(8), r.GetInt32(9) != 0, r.GetInt32(10) != 0,
                (IndexStatus)r.GetInt32(11), Date(r, 12) ?? DateTime.MinValue, Date(r, 13), [.. tags[r.GetInt64(0)]]),
            [.. values]);
    }

    private static DateTime? Date(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null
        : DateTime.Parse(reader.GetString(column), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind);

    public IReadOnlyList<DuplicateGroup> Duplicates()
    {
        const int NearBits = 3;
        lock (_gate)
        {
            var items = Items(LibraryQuery.All).ToDictionary(i => i.Id);
            var rows = Query("SELECT id, content_hash, likeness, page_count FROM documents WHERE library = 1 AND missing = 0",
                    r => (Id: r.GetInt64(0), Hash: r.GetString(1), Likeness: r.GetInt64(2), Pages: r.GetInt32(3)))
                .Where(r => items.ContainsKey(r.Id)).ToList();

            var groups = new List<DuplicateGroup>();
            var same = rows.Where(r => r.Hash.Length > 0).GroupBy(r => r.Hash).Where(g => g.Count() > 1).ToList();
            groups.AddRange(same.Select(g => Group(true, g.Select(r => r.Id))));

            // One of each set of identical files stands for it among the near ones.
            var copies = same.SelectMany(g => g.Skip(1)).Select(r => r.Id).ToHashSet();
            var rest = rows.Where(r => r.Likeness != 0 && !copies.Contains(r.Id)).ToList();
            var taken = new bool[rest.Count];
            for (int i = 0; i < rest.Count; i++)
            {
                if (taken[i]) continue;
                var near = new List<long> { rest[i].Id };
                for (int j = i + 1; j < rest.Count; j++)
                {
                    if (taken[j] || Math.Abs(rest[i].Pages - rest[j].Pages) > 1
                        || System.Numerics.BitOperations.PopCount((ulong)(rest[i].Likeness ^ rest[j].Likeness)) > NearBits) continue;
                    taken[j] = true;
                    near.Add(rest[j].Id);
                }
                if (near.Count > 1) groups.Add(Group(false, near));
            }
            return groups;

            DuplicateGroup Group(bool sameFile, IEnumerable<long> ids) =>
                new(sameFile, [.. ids.Select(id => items[id]).OrderBy(i => i.Path, StringComparer.CurrentCultureIgnoreCase)]);
        }
    }

    // ---- tags, status and collections ----

    public void SetStatus(IEnumerable<long> documents, ReadingStatus status)
    {
        lock (_gate)
            foreach (var id in documents) Execute("UPDATE documents SET status = $b WHERE id = $a", id, (int)status);
    }

    public void SetFavourite(IEnumerable<long> documents, bool favourite)
    {
        lock (_gate)
            foreach (var id in documents) Execute("UPDATE documents SET favourite = $b WHERE id = $a", id, favourite ? 1 : 0);
    }

    public IReadOnlyList<string> Tags()
    {
        lock (_gate) return Query("SELECT name FROM tags ORDER BY name", r => r.GetString(0));
    }

    /// <summary>Puts a tag on documents, or takes it off. A tag nothing carries is forgotten.</summary>
    public void SetTag(IEnumerable<long> documents, string name, bool on)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        lock (_gate)
        {
            using var transaction = _database.BeginTransaction();
            Execute("INSERT OR IGNORE INTO tags (name) VALUES ($a)", name);
            var tag = (long)Scalar("SELECT id FROM tags WHERE name = $a", name)!;
            foreach (var id in documents)
                Execute(on ? "INSERT OR IGNORE INTO document_tags VALUES ($a, $b)" : "DELETE FROM document_tags WHERE document_id = $a AND tag_id = $b", id, tag);
            Execute("DELETE FROM tags WHERE id NOT IN (SELECT tag_id FROM document_tags)");
            transaction.Commit();
        }
    }

    public void DeleteTag(string name)
    {
        lock (_gate)
        {
            Execute("DELETE FROM document_tags WHERE tag_id IN (SELECT id FROM tags WHERE name = $a)", name);
            Execute("DELETE FROM tags WHERE name = $a", name);
        }
    }

    public IReadOnlyList<Collection> Collections()
    {
        lock (_gate)
            return Query("SELECT id, name, query FROM collections ORDER BY name",
                r => new Collection(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : LibraryQuery.FromJson(r.GetString(2))));
    }

    /// <summary>Makes a collection, or with a query a smart one. One of the same name is given the new query.</summary>
    public long SaveCollection(string name, LibraryQuery? query = null)
    {
        lock (_gate)
            return (long)Scalar("""
                INSERT INTO collections (name, query) VALUES ($a, $b)
                ON CONFLICT (name) DO UPDATE SET name = $a, query = $b RETURNING id
                """, name.Trim(), query?.ToJson())!;
    }

    public void DeleteCollection(long collection)
    {
        lock (_gate)
        {
            Execute("DELETE FROM collection_documents WHERE collection_id = $a", collection);
            Execute("DELETE FROM collections WHERE id = $a", collection);
        }
    }

    public void SetCollected(long collection, IEnumerable<long> documents, bool on)
    {
        lock (_gate)
            foreach (var id in documents)
                Execute(on ? "INSERT OR IGNORE INTO collection_documents VALUES ($a, $b)"
                    : "DELETE FROM collection_documents WHERE collection_id = $a AND document_id = $b", collection, id);
    }

    // ---- renaming, so it can be undone ----

    public void KeepRenames(IReadOnlyList<Rename> renames)
    {
        lock (_gate)
        {
            using var transaction = _database.BeginTransaction();
            Execute("DELETE FROM renames");
            foreach (var rename in renames) Execute("INSERT INTO renames (source, target) VALUES ($a, $b)", rename.From, rename.To);
            transaction.Commit();
        }
    }

    /// <summary>The last renaming, newest step first.</summary>
    public IReadOnlyList<Rename> LastRenames()
    {
        lock (_gate) return Query("SELECT source, target FROM renames ORDER BY id DESC", r => new Rename(r.GetString(0), r.GetString(1)));
    }

    /// <summary>A file was renamed: whatever is known about it follows.</summary>
    public void Renamed(string from, string to)
    {
        lock (_gate)
        {
            if (Scalar("SELECT id FROM documents WHERE path = $a", from) is long id) Moved(id, to);
            FollowOnDesks(from, to);
        }
    }
}
