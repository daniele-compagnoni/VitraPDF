using VitraPdf.Core;
using VitraPdf.Library;
using VitraPdf.RenderHost;
using Xunit;

namespace VitraPdf.Engine.Tests;

/// <summary>The library against real files: folders, reading with PDFium, finding, and renaming.</summary>
public sealed class CatalogueTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-catalogue-").FullName;
    private readonly string _papers;
    private readonly LibraryStore _store;
    private readonly DocumentReader _reader = new(WorkerConnection.StartThread);
    private readonly LibraryIndexer _indexer;

    public CatalogueTests()
    {
        _papers = Directory.CreateDirectory(Path.Combine(_folder, "papers")).FullName;
        _store = new LibraryStore(Path.Combine(_folder, "data"));
        _indexer = new LibraryIndexer(_store, _reader.Read);
    }

    public void Dispose()
    {
        _indexer.Dispose();
        _reader.Dispose();
        _store.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string Pdf(string name)
    {
        var path = Path.Combine(_papers, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        TestPdf.WriteText(path);
        return path;
    }

    private IReadOnlyList<LibraryItem> Find(string text) => _store.Find(new LibraryQuery(text));

    private void Index() => _indexer.RunOnce(TestContext.Current.CancellationToken);

    private void Watch()
    {
        _store.AddFolder(_papers);
        Index();
    }

    [Fact]
    public void A_document_is_found_by_a_phrase_inside_it()
    {
        var path = Pdf(@"sub\plain name.pdf");
        Watch();

        var found = Assert.Single(Find("second page"));

        Assert.Equal(path, found.Path);
        Assert.Equal(1, found.Page);
        Assert.Contains("Second page", found.Snippet);
        Assert.Equal((2, IndexStatus.Done), (found.PageCount, found.Index));
        Assert.Single(Find("\"gamma beta\""));
        Assert.Single(Find("alph"));
        Assert.Single(Find("plain name"));
        Assert.Empty(Find("\"beta gamma delta\""));
        Assert.Empty(Find("Alpha Second")); // never on one page together
        Assert.NotNull(_store.Cover(found.Id));
    }

    [Fact]
    public void A_locked_file_is_listed_but_its_words_are_not_kept()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "password.pdf"), Path.Combine(_papers, "locked.pdf"));
        Watch();

        Assert.Equal(IndexStatus.Locked, Assert.Single(_store.Find(LibraryQuery.All)).Index);
        Assert.Empty(_store.Pending());
    }

    [Fact]
    public void A_broken_file_does_not_stop_the_others()
    {
        File.WriteAllText(Path.Combine(_papers, "broken.pdf"), "not a PDF at all");
        Pdf("good.pdf");
        Watch();

        Assert.Single(Find("alpha"));
        Assert.Equal([IndexStatus.Done, IndexStatus.Failed], _store.Find(LibraryQuery.All).Select(i => i.Index).Order());
    }

    [Fact]
    public void A_moved_file_keeps_its_tags_and_a_deleted_one_is_marked_missing()
    {
        var path = Pdf("a.pdf");
        Watch();
        var id = _store.Find(LibraryQuery.All)[0].Id;
        _store.SetTag([id], "money", true);
        _store.SetStatus([id], ReadingStatus.Done);

        var moved = Path.Combine(_papers, "b.pdf");
        File.Move(path, moved);
        Index();

        var item = Assert.Single(_store.Find(new LibraryQuery(Tag: "money", Status: ReadingStatus.Done)));
        Assert.Equal((id, moved, false), (item.Id, item.Path, item.Missing));

        File.Delete(moved);
        Index();
        Assert.True(Assert.Single(_store.Find(new LibraryQuery(Missing: true))).Missing);
    }

    [Fact]
    public void A_missing_file_can_be_pointed_to_again()
    {
        var path = Pdf("a.pdf");
        Watch();
        var id = _store.Find(LibraryQuery.All)[0].Id;
        _store.SetFavourite([id], true);
        File.Delete(path);
        Index();

        var elsewhere = Path.Combine(_folder, "elsewhere.pdf");
        TestPdf.Write(elsewhere, (200, 200)); // not the same content, so only the user can tell
        _store.Relink(id, elsewhere);
        Index();

        var item = Assert.Single(_store.Find(new LibraryQuery(Favourite: true)));
        Assert.Equal((id, elsewhere, false, 1), (item.Id, item.Path, item.Missing, item.PageCount));
    }

    [Fact]
    public void A_changed_file_is_read_again()
    {
        var path = Pdf("a.pdf");
        Watch();
        Assert.Single(Find("alpha"));

        TestPdf.Write(path, (200, 200));
        Index();

        Assert.Empty(Find("alpha"));
    }

    [Fact]
    public void Taking_a_document_out_lasts_until_it_is_added_again()
    {
        var path = Pdf("a.pdf");
        Watch();
        _store.Remove([_store.Find(LibraryQuery.All)[0].Id]);
        Index();

        Assert.Empty(_store.Find(LibraryQuery.All));
        Assert.Empty(Find("alpha"));
        Assert.True(File.Exists(path));

        var file = new FileInfo(path);
        _store.Note(path, LibraryStore.Fingerprint(path), file.Length, file.LastWriteTimeUtc.Ticks, byHand: true);
        Index();
        Assert.Single(Find("alpha"));
    }

    [Fact]
    public void Leaving_a_folder_empties_it_from_the_library_and_coming_back_restores_the_tags()
    {
        Pdf("a.pdf");
        Watch();
        _store.SetTag([_store.Find(LibraryQuery.All)[0].Id], "kept", true);

        _store.RemoveFolder(_papers);
        Assert.Empty(_store.Find(LibraryQuery.All));

        Watch();
        Assert.Equal(["kept"], Assert.Single(Find("alpha")).Tags);
    }

    [Fact]
    public void Clearing_the_history_leaves_the_library()
    {
        Pdf("a.pdf");
        Watch();

        _store.ClearHistory();

        Assert.Single(Find("alpha"));
    }

    [Fact]
    public void Collections_hold_documents_and_smart_ones_hold_a_search()
    {
        Pdf("a.pdf");
        TestPdf.Write(Path.Combine(_papers, "blank.pdf"), (200, 200));
        Watch();
        var alpha = Find("alpha")[0];

        var picked = _store.SaveCollection("Picked");
        _store.SetCollected(picked, [alpha.Id], true);
        _store.SaveCollection("Says alpha", new LibraryQuery("alpha"));

        Assert.Equal(alpha.Id, Assert.Single(_store.Find(new LibraryQuery(Collection: picked))).Id);
        var smart = _store.Collections().Single(c => c.IsSmart);
        Assert.Equal(alpha.Id, Assert.Single(_store.Find(smart.Query!)).Id);

        _store.DeleteCollection(picked);
        Assert.Single(_store.Collections());
    }

    [Fact]
    public void The_same_file_twice_is_a_duplicate()
    {
        var path = Pdf("a.pdf");
        File.Copy(path, Path.Combine(_papers, "copy.pdf"));
        TestPdf.Write(Path.Combine(_papers, "blank.pdf"), (200, 200));
        Watch();

        var group = Assert.Single(_store.Duplicates());

        Assert.True(group.SameFile);
        Assert.Equal(["a.pdf", "copy.pdf"], group.Documents.Select(d => Path.GetFileName(d.Path)));
    }

    [Fact]
    public void Renaming_keeps_what_is_known_and_can_be_undone()
    {
        var path = Pdf("a.pdf");
        Watch();
        var id = _store.Find(LibraryQuery.All)[0].Id;
        _store.SetTag([id], "money", true);
        var target = Path.Combine(_papers, "2025", "new.pdf");

        Assert.Single(Renamer.Apply(_store, [new Rename(path, target)]));
        Index();

        Assert.True(File.Exists(target));
        Assert.Equal((id, target), (Find("alpha")[0].Id, Find("alpha")[0].Path));

        Assert.Single(Renamer.Undo(_store));
        Assert.True(File.Exists(path));
        Assert.Equal((id, path), (Find("alpha")[0].Id, Find("alpha")[0].Path));
        Assert.Empty(_store.LastRenames());
    }

    [Fact]
    public void A_database_from_before_the_library_is_brought_up_to_date()
    {
        var data = Path.Combine(_folder, "old");
        Directory.CreateDirectory(data);
        using (var old = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(data, "library.db")};Pooling=False"))
        {
            old.Open();
            using var command = old.CreateCommand();
            command.CommandText = """
                CREATE TABLE documents (id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    fingerprint TEXT NOT NULL, page_count INTEGER NOT NULL, last_opened TEXT);
                INSERT INTO documents VALUES (1, 'C:\old.pdf', 'x', 3, '2026-12-01T00:00:00.0000000Z');
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        using var store = new LibraryStore(data);

        Assert.Equal(3, Assert.Single(store.Recent(5)).PageCount);
        Assert.Empty(store.Find(LibraryQuery.All)); // having read a file does not put it in the library
    }
}
