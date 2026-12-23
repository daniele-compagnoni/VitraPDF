using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VitraPdf.Core;
using VitraPdf.Desk;
using Windows.Foundation;

namespace VitraPdf.App.Views;

// The zones on the canvas: showing them, putting cards in them, and their menus.
public sealed partial class DeskView
{
    private readonly Dictionary<ZoneKind, DeskZoneView> _zoneViews = [];
    private ZoneKind? _active; // whose panel is shown

    private static string ZoneName(ZoneKind kind) => Strings.Get("Zone" + kind);

    private DeskZoneView ZoneView(ZoneKind kind)
    {
        if (_zoneViews.TryGetValue(kind, out var known)) return known;
        var view = new DeskZoneView(kind)
        {
            PlainStyle = (Style)Resources["ZoneStyle"],
            LitStyle = (Style)Resources["LitZoneStyle"],
            DropText = Strings.Get("Drop" + kind),
        };
        view.Title.Text = ZoneName(kind);

        Button Small(string glyph, string name, Action action)
        {
            var button = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 12 },
                Padding = new Thickness(8, 4, 8, 4),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetName(button, string.Format(Strings.Get(name), ZoneName(kind)));
            ToolTipService.SetToolTip(button, string.Format(Strings.Get(name), ZoneName(kind)));
            button.Click += (_, _) => action();
            return button;
        }

        view.Buttons.Children.Add(Small("", "ZoneCollapse", () =>
        {
            if (_history.Current.Zone(kind) is { } zone) Change(state => state.CollapseZone(kind, !zone.Collapsed), deliver: false);
        }));
        view.Buttons.Children.Add(Small("", "ZoneHide", () => Change(state => state.HideZone(kind), deliver: false)));
        return _zoneViews[kind] = view;
    }

    private List<(DeskZoneView, DeskZone)> ZonesToShow(DeskState state)
    {
        var shown = new List<(DeskZoneView, DeskZone)>();
        foreach (var zone in state.Zones)
        {
            var view = ZoneView(zone.Kind);
            var members = state.Members(zone.Kind);
            int items = members.Sum(c => c.Items.Count);
            view.Members = members.Select(c => c.Id).ToArray();
            view.Summary = zone.Kind == ZoneKind.OutTray && zone.Folder.Length > 0
                ? Path.GetFileName(Path.TrimEndingDirectorySeparator(zone.Folder))
                : items == 0 ? Strings.Get("ZoneEmpty") : string.Format(Strings.Get(items == 1 ? "OneItem" : "StackCount"), items);
            ((FontIcon)((Button)view.Buttons.Children[0]).Content).Glyph = zone.Collapsed ? "" : "";
            AutomationProperties.SetName(view, $"{ZoneName(zone.Kind)}, {view.Count.Text}");
            shown.Add((view, zone));
        }
        return shown;
    }

    // ---- which zone ----

    private void ChooseZone(ZoneKind kind)
    {
        if (_active == kind) return;
        _active = kind;
        RefreshPanel();
    }

    private void ChooseZoneOfSelection()
    {
        var zone = Chosen.Select(c => _history.Current.ZoneOf(c)).FirstOrDefault(z => z is not null);
        if (zone is { } kind) ChooseZone(kind);
    }

    private void OnMergeZone(object sender, RoutedEventArgs e) => UseZone(ZoneKind.Merge);

    private void OnSplitZone(object sender, RoutedEventArgs e) => UseZone(ZoneKind.Split);

    private void OnTransformZone(object sender, RoutedEventArgs e) => UseZone(ZoneKind.Transform);

    private void OnTrayZone(object sender, RoutedEventArgs e) => UseZone(ZoneKind.OutTray);

    /// <summary>Shows a zone, making it if need be, and puts the selected cards in it.</summary>
    private void UseZone(ZoneKind kind)
    {
        EnsureLoaded();
        var ids = Chosen.Where(c => _history.Current.ZoneOf(c) != kind).Select(c => c.Id).ToArray();
        var state = _history.Current;
        if (state.Zone(kind) is null)
        {
            var (x, y) = state.Cards.Count == 0 && state.Zones.Count == 0
                ? (Surface.ToDesk(new Point(24, 24)).X, Surface.ToDesk(new Point(24, 24)).Y)
                : state.FreeCorner();
            state = state.AddZone(kind, x, y);
        }
        if (ids.Length > 0) state = state.MoveInto(kind, ids);
        _active = kind;
        Change(_ => state);
        RefreshPanel();
        if (Surface.Zones.TryGetValue(kind, out var view))
        {
            Surface.UpdateLayout();
            Surface.Reveal(view.Bounds);
        }
    }

    /// <summary>Takes cards out of whatever zone they are in, to open desk beside it.</summary>
    private void MoveToOpenDesk(IReadOnlyCollection<int> ids) => Change(state =>
    {
        foreach (var card in state.Cards.Where(c => ids.Contains(c.Id)).ToArray())
        {
            if (state.ZoneOf(card) is not { } kind) continue;
            var (x, y) = state.Beside(kind);
            state = state.Move([card.Id], x - card.X, y - card.Y);
        }
        return state;
    }, deliver: false);

    private MenuFlyoutSubItem MoveToMenu(IReadOnlyCollection<int> ids)
    {
        var menu = new MenuFlyoutSubItem { Text = Strings.Get("MenuMoveTo") };
        foreach (var kind in Enum.GetValues<ZoneKind>())
        {
            var item = new MenuFlyoutItem { Text = ZoneName(kind) };
            item.Click += (_, _) => UseZone(kind);
            menu.Items.Add(item);
        }
        var open = new MenuFlyoutItem { Text = Strings.Get("ZoneOpenDesk") };
        open.Click += (_, _) => MoveToOpenDesk(ids);
        menu.Items.Add(open);
        return menu;
    }

    /// <summary>A rectangle was drawn on the empty desk: asks what kind of zone to make of it.</summary>
    private void ShowBandMenu(Windows.Foundation.Rect area, Point at)
    {
        EnsureLoaded();
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Text = Strings.Get("MenuMakeZone"), IsEnabled = false });
        foreach (var kind in Enum.GetValues<ZoneKind>())
        {
            var item = new MenuFlyoutItem
            {
                Text = _history.Current.Zone(kind) is null ? ZoneName(kind) : string.Format(Strings.Get("MenuMoveZoneHere"), ZoneName(kind)),
            };
            var chosen = kind;
            item.Click += (_, _) => PlaceZone(chosen, area);
            menu.Items.Add(item);
        }
        // Whatever closes the menu, the rectangle goes with it, as with a Windows context menu.
        menu.Closed += (_, _) => Surface.HideBand();
        menu.ShowAt(Surface, at);
    }

    private void PlaceZone(ZoneKind kind, Windows.Foundation.Rect area)
    {
        EnsureLoaded();
        _active = kind;
        Change(state => state.PlaceZone(kind, area.X, area.Y, area.Width, area.Height));
        RefreshPanel();
        if (Surface.Zones.TryGetValue(kind, out var view))
        {
            Surface.UpdateLayout();
            Surface.Reveal(view.Bounds);
        }
    }

    private void ShowZoneMenu(ZoneKind kind, Point at)
    {
        if (_history.Current.Zone(kind) is not { } zone) return;
        ChooseZone(kind);
        var menu = new MenuFlyout();
        void Item(string name, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = Strings.Get(name), IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Item("MenuAddFiles", () => AddIntoZone(kind));
        Item("MenuSelectZone", () => Surface.Select(_history.Current.Members(kind).Select(c => c.Id)), !zone.Collapsed);
        if (kind == ZoneKind.OutTray)
        {
            Item("MenuChooseFolder", () => OnChooseFolder(this, new RoutedEventArgs()));
            Item("MenuOpenFolder", () => OnOpenFolder(this, new RoutedEventArgs()), Directory.Exists(zone.Folder));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        Item(zone.Collapsed ? "MenuExpandZone" : "MenuCollapseZone",
            () => Change(state => state.CollapseZone(kind, !zone.Collapsed), deliver: false));
        Item("MenuHideZone", () => Change(state => state.HideZone(kind), deliver: false));
        menu.ShowAt(Surface, at);
    }

    private async void AddIntoZone(ZoneKind kind)
    {
        var files = await PickFilesAsync();
        if (files.Count > 0) Add(files, null, kind);
    }
}
