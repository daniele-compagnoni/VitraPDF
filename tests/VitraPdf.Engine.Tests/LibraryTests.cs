using VitraPdf.Core;
using VitraPdf.Library;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-library-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string FileWith(string name, string content)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void The_place_in_a_document_survives_closing_and_moving_it()
    {
        var path = FileWith("a.pdf", "one document");
        var state = new ReadingState(12, 0.4, 1.5, 0, LayoutMode.Book, 1);
        using (var store = new LibraryStore(_folder))
        {
            var id = store.OpenDocument(path, LibraryStore.Fingerprint(path), 100);
            store.SaveState(id, state);
            store.AddBookmark(id, 3, 0, "Chapter");
        }

        var moved = Path.Combine(_folder, "renamed.pdf");
        File.Move(path, moved);

        using var again = new LibraryStore(_folder);
        var same = again.OpenDocument(moved, LibraryStore.Fingerprint(moved), 100);
        Assert.Equal(state, again.GetState(same));
        Assert.Equal("Chapter", Assert.Single(again.Bookmarks(same)).Name);
        Assert.Equal(moved, Assert.Single(again.Recent(10)).Path);
    }

    [Fact]
    public void A_copy_is_a_different_document()
    {
        var path = FileWith("a.pdf", "same content");
        var copy = FileWith("b.pdf", "same content");
        using var store = new LibraryStore(_folder);

        Assert.NotEqual(store.OpenDocument(path, LibraryStore.Fingerprint(path), 1), store.OpenDocument(copy, LibraryStore.Fingerprint(copy), 1));
    }

    [Fact]
    public void Clearing_history_keeps_bookmarks_and_leaves_no_paths_of_other_files()
    {
        var kept = FileWith("kept.pdf", "kept");
        var dropped = FileWith("very-private-name.pdf", "dropped");
        using (var store = new LibraryStore(_folder))
        {
            var id = store.OpenDocument(kept, LibraryStore.Fingerprint(kept), 1);
            store.AddBookmark(id, 0, 0, "Mine");
            store.OpenDocument(dropped, LibraryStore.Fingerprint(dropped), 1);
            store.SaveSession([kept, dropped], 1);

            store.ClearHistory();

            Assert.Empty(store.Recent(10));
            Assert.Empty(store.Session().Paths);
            Assert.Single(store.Bookmarks(id));
        }

        var raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_folder, "library.db")));
        Assert.DoesNotContain("very-private-name", raw);
    }

    [Fact]
    public void The_open_tabs_are_remembered_in_order()
    {
        using var store = new LibraryStore(_folder);
        store.SaveSession(["b.pdf", "a.pdf"], 1);

        var (paths, active) = store.Session();

        Assert.Equal(["b.pdf", "a.pdf"], paths);
        Assert.Equal(1, active);
    }

    [Fact]
    public void A_damaged_database_is_set_aside_and_a_new_one_started()
    {
        FileWith("library.db", "this is not a database, but it is long enough to have a header of its own");

        using var store = new LibraryStore(_folder);

        Assert.Empty(store.Recent(10));
        Assert.Single(Directory.GetFiles(_folder, "library.db.damaged-*"));
    }

    [Fact]
    public void Desks_are_kept_as_they_were_left()
    {
        long first, second;
        using (var store = new LibraryStore(_folder))
        {
            first = store.CreateDesk("Tax");
            second = store.CreateDesk("Archive");
            store.SaveDesk(first, "{\"Cards\":[]}", 10, -20, 0.5);
            store.LoadDesk(first);
        }

        using var again = new LibraryStore(_folder);
        Assert.Equal(["Archive", "Tax"], again.Desks().Select(d => d.Name));
        Assert.Equal(first, again.LastDesk());
        Assert.Equal(new SavedDesk(first, "Tax", "{\"Cards\":[]}", 10, -20, 0.5), again.LoadDesk(first));

        again.RenameDesk(second, "Old");
        again.DeleteDesk(first);
        Assert.Equal(["Old"], again.Desks().Select(d => d.Name));
    }
}
