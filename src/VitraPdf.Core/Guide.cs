namespace VitraPdf.Core;

/// <summary>What a "Try it" button in the guide does. The app decides how; the guide only names it.</summary>
public enum GuideAction
{
    None,
    OpenFile,
    Find,
    GoToPage,
    Layout,
    Panel,
    Bookmark,
    ListNotes,
    Highlight,
    Pen,
    TextBox,
    Note,
    PageMenu,
    Inspector,
    Sign,
    Print,
    Desk,
    Library,
    Palette,
}

/// <param name="Keys">The shortcut, if it has one. Not translated.</param>
/// <param name="Try">What the button beside it does.</param>
public sealed record GuideTopic(string Id, string Keys = "", GuideAction Try = GuideAction.None);

/// <param name="Glyph">A character of the Segoe Fluent icon font.</param>
public sealed record GuideChapter(string Id, string Glyph, IReadOnlyList<GuideTopic> Topics);

/// <summary>
/// What the guide says, by name. The words are in the app's resources, under keys made here, so that
/// a test can check that every one is there.
/// </summary>
public static class GuideContent
{
    public static IReadOnlyList<GuideChapter> Chapters { get; } =
    [
        new("Read", "",
        [
            new("Resume", "", GuideAction.Panel),
            new("Tabs", "Ctrl+O", GuideAction.OpenFile),
            new("Layouts", "", GuideAction.Layout),
            new("Turning", "Ctrl+G", GuideAction.GoToPage),
            new("Search", "Ctrl+F", GuideAction.Find),
        ]),
        new("Mark", "",
        [
            new("SmartBookmark", "Ctrl+D", GuideAction.Bookmark),
            new("BookmarkDetails"),
            new("Outline", "F4", GuideAction.Panel),
            new("BackForward", "Alt+Left"),
        ]),
        new("Write", "",
        [
            new("Highlight", "", GuideAction.Highlight),
            new("Pen", "", GuideAction.Pen),
            new("TextBox", "", GuideAction.TextBox),
            new("StickyNote", "", GuideAction.Note),
            new("NoteImages"),
            new("AllNotes", "", GuideAction.ListNotes),
            new("Forms"),
        ]),
        new("Change", "",
        [
            new("Pages", "", GuideAction.PageMenu),
            new("Info", "F9", GuideAction.Inspector),
            new("Finish", "", GuideAction.PageMenu),
            new("Undo", "Ctrl+Z"),
        ]),
        new("Protect", "",
        [
            new("VisualSignature", "", GuideAction.Sign),
            new("CertificateSignature", "", GuideAction.Sign),
            new("CheckSignatures", "F9", GuideAction.Inspector),
            new("Passwords", "F9", GuideAction.Inspector),
        ]),
        new("Desk", "",
        [
            new("DeskStart", "", GuideAction.Desk),
            new("DeskSpread"),
            new("DeskCombine"),
            new("DeskZones"),
            new("DeskUndo", "Ctrl+Z"),
        ]),
        new("Find", "",
        [
            new("LibrarySearch", "", GuideAction.Library),
            new("Palette", "Ctrl+K", GuideAction.Palette),
            new("Shortcuts"),
        ]),
    ];

    public static string ChapterTitle(GuideChapter chapter) => $"Guide_{chapter.Id}_Title";

    public static string ChapterPromise(GuideChapter chapter) => $"Guide_{chapter.Id}_Promise";

    public static string TopicTitle(GuideChapter chapter, GuideTopic topic) => $"Guide_{chapter.Id}_{topic.Id}_Title";

    public static string TopicBody(GuideChapter chapter, GuideTopic topic) => $"Guide_{chapter.Id}_{topic.Id}_Body";

    /// <summary>Every resource key the guide reads.</summary>
    public static IEnumerable<string> Keys() => Chapters.SelectMany(c => new[] { ChapterTitle(c), ChapterPromise(c) }
        .Concat(c.Topics.SelectMany(t => new[] { TopicTitle(c, t), TopicBody(c, t) })));

    /// <summary>Which chapters and topics speak of what was typed. Words are matched whole or as the start of a word.</summary>
    public static IEnumerable<(GuideChapter Chapter, GuideTopic Topic)> Search(string typed, Func<string, string> words)
    {
        var wanted = typed.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var chapter in Chapters)
            foreach (var topic in chapter.Topics)
            {
                var hay = $"{words(TopicTitle(chapter, topic))} {words(TopicBody(chapter, topic))} {words(ChapterTitle(chapter))} {topic.Keys}";
                if (wanted.All(w => hay.Contains(w, StringComparison.CurrentCultureIgnoreCase))) yield return (chapter, topic);
            }
    }
}
