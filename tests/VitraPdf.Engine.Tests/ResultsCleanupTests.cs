using VitraPdf.Core;
using VitraPdf.Library;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class ResultsCleanupTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("vitrapdf-results-").FullName;

    private string Results => Path.Combine(_data, "results");

    private string Result(string name, int daysOld)
    {
        Directory.CreateDirectory(Results);
        var path = Path.Combine(Results, name);
        File.WriteAllText(path, "a merge nobody saved yet");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
        return path;
    }

    private void Desk(LibraryStore store, string state)
    {
        var desk = store.CreateDesk("Desk");
        store.SaveDesk(desk, state, 0, 0, 1);
    }

    [Fact]
    public void Removes_only_what_is_old_and_on_no_desk()
    {
        string shown = Result("shown.pdf", 30), old = Result("old.pdf", 30), fresh = Result("fresh.pdf", 2);
        using var store = new LibraryStore(_data);
        Desk(store, DeskState.Empty.Add([new DeskItem(shown)], 0, 0).ToJson());
        store.ClearOldResults(Results);
        Assert.True(File.Exists(shown));
        Assert.True(File.Exists(fresh));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void Removes_nothing_when_a_desk_cannot_be_read()
    {
        var old = Result("old.pdf", 30);
        using var store = new LibraryStore(_data);
        Desk(store, "{ this was cut off");
        store.ClearOldResults(Results);
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void Removes_nothing_after_the_database_was_damaged()
    {
        var old = Result("old.pdf", 30);
        File.WriteAllText(Path.Combine(_data, "library.db"), string.Concat(Enumerable.Repeat("not a database ", 500)));
        using var store = new LibraryStore(_data);
        store.ClearOldResults(Results);
        Assert.True(File.Exists(old));
    }

    public void Dispose() => Directory.Delete(_data, recursive: true);
}
