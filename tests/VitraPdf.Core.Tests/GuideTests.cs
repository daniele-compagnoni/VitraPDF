using System.Xml.Linq;
using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class GuideTests
{
    private static Dictionary<string, string> Words()
    {
        var folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "VitraPDF.slnx"))) folder = Path.GetDirectoryName(folder);
        Assert.NotNull(folder);
        var resw = Path.Combine(folder, "src", "VitraPdf.App", "Strings", "en-US", "Resources.resw");
        return XDocument.Load(resw).Root!.Elements("data")
            .GroupBy(d => (string)d.Attribute("name")!)
            .ToDictionary(g => g.Key, g => (string)g.Last().Element("value")!);
    }

    [Fact]
    public void EveryWordTheGuideReadsIsWritten()
    {
        var words = Words();
        foreach (var key in GuideContent.Keys()) Assert.True(words.TryGetValue(key, out var text) && text.Length > 3, key);
    }

    [Fact]
    public void ChaptersAndTopicsAreNamedOnce()
    {
        Assert.Equal(GuideContent.Chapters.Count, GuideContent.Chapters.Select(c => c.Id).Distinct().Count());
        foreach (var chapter in GuideContent.Chapters)
            Assert.Equal(chapter.Topics.Count, chapter.Topics.Select(t => t.Id).Distinct().Count());
        Assert.Equal(GuideContent.Keys().Count(), GuideContent.Keys().Distinct().Count());
    }

    [Fact]
    public void SearchFindsTopicsByTheirWordsAndKeys()
    {
        var words = Words();
        var found = GuideContent.Search("bookmark", k => words[k]).Select(f => f.Topic.Id).ToList();
        Assert.Contains("SmartBookmark", found);
        Assert.Contains("SmartBookmark", GuideContent.Search("ctrl+d", k => words[k]).Select(f => f.Topic.Id));
        Assert.Empty(GuideContent.Search("zzzqqq", k => words[k]));
    }

    [Fact]
    public void EveryStepOfTheTourIsWritten()
    {
        var words = Words();
        for (int i = 1; i <= 8; i++) Assert.True(words.ContainsKey($"TourStep{i}Title") && words.ContainsKey($"TourStep{i}Body"));
        foreach (var key in new[] { "TourNext", "TourFinish", "TourSkip", "TourStepOf", "CmdTour", "CmdGuide" }) Assert.True(words.ContainsKey(key), key);
    }

    [Fact]
    public void TheIntroductionIsRememberedOnce()
    {
        var folder = Directory.CreateTempSubdirectory("vitrapdf-intro").FullName;
        try
        {
            var store = new SettingsStore(folder);
            Assert.Equal("", store.Load().IntroSeen);
            store.Save(store.Load() with { IntroSeen = "1.1" });
            Assert.Equal("1.1", store.Load().IntroSeen);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void TheHomeAndSettingsHelpIsWritten()
    {
        var words = Words();
        foreach (var key in new[] { "HomeTour.Content", "HomeGuide.Content", "IntroBar.Title", "IntroBar.Message", "ReplayTour.Content", "OpenGuide.Content" }) Assert.True(words.ContainsKey(key), key);
    }

    [Fact]
    public void ThePracticeDocumentStringsAreWritten()
    {
        var words = Words();
        Assert.True(words.ContainsKey("SampleTitle"));
        for (int i = 1; i <= 6; i++) Assert.True(words.ContainsKey($"SamplePage{i}Heading") && words.ContainsKey($"SamplePage{i}Body"));
    }
}
