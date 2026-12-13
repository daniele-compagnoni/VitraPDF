using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using VitraPdf.App.Reader;
using VitraPdf.Core;
using VitraPdf.Desk;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Views;

// What the cards show, and what is known about the files on them.
public sealed partial class DeskView
{
    /// <summary>A file as last looked at.</summary>
    private sealed record FileFacts(long Length, DateTime Written, OpenStatus Status, IReadOnlyList<PageSize> Pages, bool Missing = false,
        bool MayPrint = true, DocumentRights Rights = DocumentRights.None);

    private sealed class Face(DeskCardView view, bool stack)
    {
        public DeskCardView View { get; } = view;
        public bool Stack { get; } = stack; // it is drawn differently
        public Image Picture { get; } = new() { Stretch = Stretch.Uniform };
        public TextBlock Trouble { get; } = new()
        {
            Foreground = new SolidColorBrush(Colors.Black), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8), FontSize = 12,
        };
        public TextBlock Title { get; } = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        public TextBlock Detail { get; } = new() { FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
        public TextBlock Unsaved { get; } = new() { Visibility = Visibility.Collapsed };
        public Border Badge { get; } = new() { Visibility = Visibility.Collapsed };
        public ZoneKind? Zone;
        public int Order; // its place among a merge's cards
        public DeskItem? Shown; // the item the picture is of
        public (long, DateTime) Stamp;
    }

    private readonly Dictionary<(long Desk, int Card), Face> _faces = [];
    private readonly Dictionary<string, FileFacts> _facts = new(StringComparer.OrdinalIgnoreCase);
    private bool _refreshing, _again;

    /// <summary>Puts the cards of the current state on the canvas, with what is known about them.</summary>
    private void ShowState()
    {
        var state = _history.Current;
        var cards = state.Cards;
        var order = state.Members(ZoneKind.Merge).Select((card, i) => (card.Id, At: i + 1)).ToDictionary(p => p.Id, p => p.At);
        var shown = new List<(DeskCardView, double, double, bool)>(cards.Count);
        foreach (var card in cards)
        {
            if (!_faces.TryGetValue((_desk, card.Id), out var face) || face.Stack != card.IsStack) _faces[(_desk, card.Id)] = face = MakeFace(card);
            face.Zone = state.ZoneOf(card);
            face.Order = order.GetValueOrDefault(card.Id);
            face.View.PlainStyle = (Style)Resources[face.Zone is null ? "CardStyle" : "ZoneCardStyle"];
            Describe(card, face);
            shown.Add((face.View, card.X, card.Y, state.IsTucked(card.Id)));
        }
        Surface.Show(ZonesToShow(state), shown);
        Hint.Visibility = cards.Count == 0 && state.Zones.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UndoButton.IsEnabled = _history.CanUndo;
        RedoButton.IsEnabled = _history.CanRedo;
        StackButton.IsEnabled = Surface.Selection.Count > 1;
        RefreshPanel();
    }

    private Face MakeFace(DeskCard card)
    {
        var view = new DeskCardView(card.Id)
        {
            PlainStyle = (Style)Resources["CardStyle"],
            SelectedStyle = (Style)Resources["SelectedCardStyle"],
        };
        view.Style = view.PlainStyle;
        var face = new Face(view, card.IsStack);

        var paper = new Grid { Width = 132, Height = 168 };
        // Sheets peeping out behind show a stack for what it is.
        var sheet = new Grid { Background = new SolidColorBrush(Colors.White) };
        sheet.Children.Add(face.Picture);
        sheet.Children.Add(face.Trouble);
        if (card.IsStack)
        {
            foreach (var (left, shade) in new[] { (8, 0xC8), (4, 0xE0) })
                paper.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)shade, (byte)shade, (byte)shade)),
                    Margin = new Thickness(left, 8 - left, 8 - left, left),
                });
            sheet.Margin = new Thickness(0, 8, 8, 0);
        }
        paper.Children.Add(sheet);
        face.Badge.Style = (Style)Resources["BadgeStyle"];
        face.Badge.Child = new TextBlock { Style = (Style)Resources["BadgeTextStyle"] };
        paper.Children.Add(face.Badge);
        face.Unsaved.Style = (Style)Resources["UnsavedStyle"];
        face.Unsaved.Text = "\u25CF " + Strings.Get("Unsaved"); // a dot and the word, not colour alone

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        line.Children.Add(face.Unsaved);
        line.Children.Add(face.Detail);
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(paper);
        content.Children.Add(face.Title);
        content.Children.Add(line);
        view.Content = content;
        return face;
    }

    private void Describe(DeskCard card, Face face)
    {
        var item = card.Items[0];
        var name = Path.GetFileName(item.Path);
        _facts.TryGetValue(item.Path, out var facts);

        string title = card.IsStack ? card.Name : name;
        string detail;
        if (card.IsStack) detail = string.Format(Strings.Get("StackCount"), card.Items.Count);
        else if (item.Page >= 0) detail = string.Format(Strings.Get("PageName"), item.Page + 1);
        else if (facts is null || facts.Missing) detail = "";
        else detail = facts.Status == OpenStatus.Ok
            ? $"{string.Format(Strings.Get(facts.Pages.Count == 1 ? "OnePage" : "PagesCount"), facts.Pages.Count)} · {Size(facts.Length)}"
            : Size(facts.Length);

        face.Trouble.Text = facts switch
        {
            null => "",
            { Missing: true } => Strings.Get("FileMissing"),
            { Status: OpenStatus.NeedsPassword } => Strings.Get("CardProtected"),
            { Status: not OpenStatus.Ok } => Strings.Get("CannotOpen"),
            _ => "",
        };
        bool unsaved = card.Items.Any(i => IsResult(i.Path));
        face.Unsaved.Visibility = unsaved ? Visibility.Visible : Visibility.Collapsed;
        face.Badge.Visibility = face.Order > 0 ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)face.Badge.Child).Text = face.Order.ToString();
        face.Title.Text = title;
        face.Detail.Text = detail;
        var tip = card.IsStack ? string.Join("\n", card.Items.Select(i => Path.GetFileName(i.Path)))
            : unsaved ? Strings.Get("UnsavedTip") : item.Path;
        ToolTipService.SetToolTip(face.View, tip);
        var place = face.Zone is not { } zone ? ""
            : face.Order > 0 ? string.Format(Strings.Get("InZoneAt"), ZoneName(zone), face.Order)
            : string.Format(Strings.Get("InZone"), ZoneName(zone));
        AutomationProperties.SetName(face.View, string.Join(", ",
            new[] { title, detail, face.Trouble.Text, unsaved ? Strings.Get("Unsaved") : "", place }.Where(t => t.Length > 0)));
    }

    private static string Size(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(bytes / 1024, 1)} KB" : $"{bytes / (1024.0 * 1024):F1} MB";

    /// <summary>Looks at the files and draws what is missing. Cards appear at once; pictures follow.</summary>
    private async Task RefreshCardsAsync()
    {
        if (_refreshing)
        {
            _again = true;
            return;
        }
        _refreshing = true;
        do
        {
            _again = false;
            var cards = _history.Current.Cards.ToArray();
            long desk = _desk;
            // One document at a time for each worker there may be.
            var work = cards.GroupBy(c => c.Items[0].Path, StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var batch in work.Chunk(3))
            {
                if (desk != _desk) break;
                await Task.WhenAll(batch.Select(group => DrawAsync(desk, group.Key, group.ToArray())));
            }
            // The other files of stacks are not drawn, but the zones need to know about them too.
            foreach (var path in cards.SelectMany(c => c.Items).Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p => !_facts.ContainsKey(p)).ToArray())
            {
                if (desk != _desk) break;
                await DrawAsync(desk, path, []);
            }
        }
        while (_again);
        _refreshing = false;
        RefreshPanel(); // it may have been waiting for what has just been read
    }

    private async Task DrawAsync(long desk, string path, IReadOnlyList<DeskCard> cards)
    {
        DocumentRef? document = null;
        try
        {
            var (exists, length, written) = await Task.Run(() =>
            {
                var file = new FileInfo(path);
                return file.Exists ? (true, file.Length, file.LastWriteTimeUtc) : (false, 0L, default);
            });

            _facts.TryGetValue(path, out var facts);
            bool stale = facts is null || facts.Missing == exists || facts.Length != length || facts.Written != written;
            var faces = cards.Select(c => (Card: c, Face: _faces.GetValueOrDefault((desk, c.Id)))).Where(p => p.Face is not null).ToArray();
            var undrawn = faces.Where(p => p.Face!.Shown is not { } drawn || drawn.Path != p.Card.Items[0].Path || drawn.Page != p.Card.Items[0].Page
                || p.Face.Stamp != (length, written)).ToArray();
            if (!stale && undrawn.Length == 0) return;

            if (!exists) facts = new FileFacts(0, default, default, [], Missing: true);
            else
            {
                document = DocumentRef.For(path, _passwords.GetValueOrDefault(path));
                var info = await Program.Renderer.OpenAsync(document);
                facts = new FileFacts(length, written, info.Status, info.Pages, MayPrint: info.MayPrint, Rights: info.Rights);
            }
            _facts[path] = facts;
            if (stale)
                foreach (var key in _previews.Keys.Where(k => string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase)).ToArray())
                    _previews.Remove(key);

            foreach (var (card, face) in faces)
            {
                Describe(card, face!);
                var item = card.Items[0];
                int page = Math.Max(item.Page, 0);
                WriteableBitmap? picture = null;
                if (document is not null && facts.Status == OpenStatus.Ok && page < facts.Pages.Count)
                    picture = await Bitmaps.ThumbnailAsync(document, page, facts.Pages[page], RenderPriority.Thumbnail, default);
                face!.Picture.Source = picture;
                (face.Shown, face.Stamp) = (item, (length, written));
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Warning("A card could not be drawn: {Error}", error.GetType().Name);
        }
        finally
        {
            if (document is not null)
            {
                Program.Renderer.Close(document);
                Bitmaps.Forget(document);
            }
        }
    }
}
