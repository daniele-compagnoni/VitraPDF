using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class ShellTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Settings_survive_a_round_trip()
    {
        var store = new SettingsStore(_folder);
        store.Save(new AppSettings { Theme = ThemeChoice.Dark, UseWindowsAccent = true });

        Assert.Equal(new AppSettings { Theme = ThemeChoice.Dark, UseWindowsAccent = true }, store.Load());
    }

    [Fact]
    public void Settings_missing_from_an_older_file_keep_their_defaults()
    {
        var store = new SettingsStore(_folder);
        File.WriteAllText(store.FilePath, "{ \"Theme\": \"Dark\" }");

        var settings = store.Load();

        Assert.True(settings.RestoreSession);
        Assert.True(settings.KeepHistory);
        Assert.Equal(PageColours.Original, settings.PageColours);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{ \"Theme\": \"Purple\" }")]
    public void Damaged_settings_give_the_defaults(string content)
    {
        var store = new SettingsStore(_folder);
        File.WriteAllText(store.FilePath, content);

        Assert.Equal(new AppSettings(), store.Load());
    }

    [Fact]
    public void Only_existing_pdf_files_are_taken_from_the_command_line()
    {
        var pdf = Path.Combine(_folder, "Città 1.PDF");
        File.WriteAllText(pdf, "");
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "");

        var files = LaunchArguments.PdfFiles(["Città 1.PDF", "notes.txt", "missing.pdf", "--flag"], _folder);

        Assert.Equal([pdf], files);
    }

    [Fact]
    public void A_file_gets_one_tab_whatever_the_case_of_its_path()
    {
        var documents = new OpenDocuments();
        var path = Path.Combine(_folder, "a.pdf");

        Assert.Equal((0, true), documents.Open(path));
        Assert.Equal((0, false), documents.Open(path.ToUpperInvariant()));
        Assert.Single(documents.Paths);
    }

    [Fact]
    public async Task A_second_copy_hands_its_files_to_the_first()
    {
        var name = $"vitrapdf-test-{Guid.NewGuid():N}";
        using var first = SingleInstance.TryClaim(name);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryClaim(name));

        var received = new TaskCompletionSource<string[]>();
        first.Listen(received.SetResult);
        int owner = 0;

        Assert.True(SingleInstance.Send(name, [@"C:\a.pdf", @"C:\Città ✓.pdf"], id => owner = id));
        var files = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal([@"C:\a.pdf", @"C:\Città ✓.pdf"], files);
        Assert.Equal(Environment.ProcessId, owner);
    }
}
