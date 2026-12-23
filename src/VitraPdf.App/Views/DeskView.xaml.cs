using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Library;
using Windows.System;

namespace VitraPdf.App.Views;

/// <summary>The Desk: several of them, each a canvas of documents, restored as it was left.</summary>
public sealed partial class DeskView : UserControl
{
    private DeskHistory _history = new(DeskState.Empty);
    private long _desk; // 0 when there is no library to keep it in
    private bool _loaded, _listing, _asking;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _saveSoon;

    public DeskView()
    {
        InitializeComponent();
        NoticeLife.Attach(Notice);
        Surface.BandStyle = (Style)Resources["BandStyle"];
        Surface.PairStyles = ((Style)Resources["PairRingStyle"], (Style)Resources["PairChipStyle"], (Style)Resources["PairChipTextStyle"]);
        Surface.Moved += (dx, dy) => Change(state => state.Move(Surface.Selection, dx, dy));
        Surface.SelectionChanged += () =>
        {
            StackButton.IsEnabled = Surface.Selection.Count > 1;
            ChooseZoneOfSelection();
        };
        Surface.Opened += Open;
        Surface.RemoveAsked += RemoveChosen;
        Surface.MenuAsked += (at, zone) =>
        {
            if (zone is { } kind) ShowZoneMenu(kind, at);
            else ShowMenu(at);
        };
        Surface.ZoneChosen += ChooseZone;
        Surface.BandDrawn += ShowBandMenu;
        Surface.ZoneMoved += (kind, dx, dy) => Change(state => state.MoveZone(kind, dx, dy), deliver: false);
        Surface.ZoneResized += (kind, width, height) => Change(state => state.ResizeZone(kind, width, height), deliver: false);
        SetUpPanel();
        SetUpPairing();
        Surface.DraggedOut += DragOut;
        Surface.CameraChanged += () =>
        {
            ShowZoom();
            SaveSoon();
        };

        _saveSoon = DispatcherQueue.CreateTimer();
        _saveSoon.Interval = TimeSpan.FromMilliseconds(500);
        _saveSoon.IsRepeating = false;
        _saveSoon.Tick += (_, _) => SaveNow();

        Accelerate(VirtualKey.Z, VirtualKeyModifiers.Control, Undo);
        Accelerate(VirtualKey.Y, VirtualKeyModifiers.Control, Redo);
        Accelerate(VirtualKey.G, VirtualKeyModifiers.Control, Stack);
        Accelerate(VirtualKey.G, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, Unstack);
        Accelerate(VirtualKey.C, VirtualKeyModifiers.Control, CopyFiles);
        Accelerate(VirtualKey.S, VirtualKeyModifiers.Control, SaveChosen);
        Accelerate(VirtualKey.Number0, VirtualKeyModifiers.Control, Surface.FitAll);
        Accelerate(VirtualKey.Number1, VirtualKeyModifiers.Control, () => ZoomTo(1));

        Loaded += OnLoaded;
        Unloaded += (_, _) => SaveNow();
    }

    /// <summary>A document was asked to be read, at this page or -1 for where it was.</summary>
    public event Action<string, int>? OpenRequested;

    private void Accelerate(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        EnsureLoaded();
        await RefreshCardsAsync();
        if (Environment.GetEnvironmentVariable("VITRAPDF_DESK_BENCH") is { Length: > 0 } report) await BenchmarkAsync(report);
    }

    // ---- keeping desks ----

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        if (Program.Library is null) Tell(InfoBarSeverity.Warning, "DeskNotKept");
        long desk = 0;
        Keep(library => desk = library.LastDesk() ?? library.CreateDesk(string.Format(Strings.Get("DeskName"), 1)));
        Load(desk);
    }

    private void Keep(Action<LibraryStore> work)
    {
        if (Program.Library is not { } library) return;
        try
        {
            work(library);
        }
        catch (Exception error) when (error is IOException or SqliteException)
        {
            Log.Warning("The desk could not be kept: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Warning, "DeskNotKept");
        }
    }

    private void Load(long desk)
    {
        SavedDesk? saved = null;
        Keep(library => saved = library.LoadDesk(desk));
        _desk = saved?.Id ?? 0;
        _history = new DeskHistory(saved is null || saved.State.Length == 0 ? DeskState.Empty : DeskState.FromJson(saved.State));
        ListDesks();
        Surface.Select([]);
        _active = null;
        ShowState();
        Surface.Look(saved?.PanX ?? 0, saved?.PanY ?? 0, saved?.Zoom ?? 1);
        ShowZoom();
    }

    private void SaveSoon()
    {
        _saveSoon.Stop();
        _saveSoon.Start();
    }

    /// <summary>Writes the desk out at once, as when the window closes.</summary>
    public void SaveNow()
    {
        _saveSoon.Stop();
        if (_desk != 0) Keep(library => library.SaveDesk(_desk, _history.Current.ToJson(), Surface.PanX, Surface.PanY, Surface.Zoom));
    }

    /// <summary>Reads the desk back after its files were renamed; what could be undone is forgotten then.</summary>
    public void Reload()
    {
        if (!_loaded || _desk == 0) return;
        SavedDesk? saved = null;
        Keep(library => saved = library.LoadDesk(_desk));
        if (saved is null || saved.State.Length == 0 || saved.State == _history.Current.ToJson()) return;
        _saveSoon.Stop();
        Load(_desk);
        _ = RefreshCardsAsync();
    }

    private void ListDesks()
    {
        IReadOnlyList<DeskName> desks = [];
        Keep(library => desks = library.Desks());
        _listing = true;
        // Rebuilt only when the desks or their names changed: taking the items out of a box while it
        // is still reporting the choice of one ends the program.
        var listed = DeskBox.Items.Cast<ComboBoxItem>().Select(i => new DeskName((long)i.Tag, (string)i.Content));
        if (!listed.SequenceEqual(desks))
        {
            DeskBox.Items.Clear();
            foreach (var desk in desks) DeskBox.Items.Add(new ComboBoxItem { Content = desk.Name, Tag = desk.Id });
        }
        DeskBox.SelectedIndex = desks.Select(d => d.Id).ToList().IndexOf(_desk);
        _listing = false;
    }

    private void OnDeskChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_listing || DeskBox.SelectedItem is not ComboBoxItem { Tag: long desk } || desk == _desk) return;
        SaveNow();
        Load(desk);
        _ = RefreshCardsAsync();
    }

    private async void OnNewDesk(object sender, RoutedEventArgs e)
    {
        var name = await AskNameAsync("NewDeskTitle", string.Format(Strings.Get("DeskName"), DeskBox.Items.Count + 1));
        if (name is null) return;
        SaveNow();
        long desk = 0;
        Keep(library => desk = library.CreateDesk(name));
        if (desk != 0) Load(desk);
    }

    private async void OnRenameDesk(object sender, RoutedEventArgs e)
    {
        if (_desk == 0 || DeskBox.SelectedItem is not ComboBoxItem { Content: string current }) return;
        var name = await AskNameAsync("RenameDeskTitle", current);
        if (name is null) return;
        Keep(library => library.RenameDesk(_desk, name));
        ListDesks();
    }

    private async void OnDeleteDesk(object sender, RoutedEventArgs e)
    {
        if (_desk == 0 || DeskBox.SelectedItem is not ComboBoxItem { Content: string name }) return;
        // Cannot be undone, so it is asked about first.
        int unsaved = _history.Current.Cards.SelectMany(c => c.Items).Count(i => IsResult(i.Path));
        var warning = string.Format(Strings.Get("DeleteDeskText"), name);
        if (unsaved > 0) warning += " " + string.Format(Strings.Get("DeleteDeskUnsaved"), unsaved);
        var text = new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap };
        if (!await AskAsync("DeleteDeskTitle", text, "Delete")) return;

        _saveSoon.Stop();
        long next = 0;
        Keep(library =>
        {
            library.DeleteDesk(_desk);
            next = library.LastDesk() ?? library.CreateDesk(string.Format(Strings.Get("DeskName"), 1));
        });
        Load(next);
        _ = RefreshCardsAsync();
    }

    // ---- asking and telling ----

    private async Task<bool> AskAsync(string title, object content, string confirm)
    {
        if (_asking || XamlRoot is null) return false;
        _asking = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = Strings.Get(title),
                Content = content,
                PrimaryButtonText = Strings.Get(confirm),
                CloseButtonText = Strings.Get("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false; // another dialog is already open
        }
        finally
        {
            _asking = false;
        }
    }

    private async Task<string?> AskNameAsync(string title, string value, string label = "DeskNameBox")
    {
        var box = new TextBox { Text = value };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, Strings.Get(label));
        box.Loaded += (_, _) => box.SelectAll();
        return await AskAsync(title, box, "Apply") && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }

    private void Tell(InfoBarSeverity severity, string message, params object[] values)
    {
        Notice.Severity = severity;
        Notice.Message = string.Format(Strings.Get(message), values);
        Notice.IsOpen = true;
    }

    // ---- changes ----

    /// <param name="deliver">Whether cards this brings into the out tray are saved. Not when the tray came to them.</param>
    private void Change(Func<DeskState, DeskState> change, bool deliver = true)
    {
        var before = _history.Current;
        if (!_history.Do(change(before)))
        {
            ShowState(); // puts back anything that was dragged nowhere
            return;
        }
        ShowState();
        SaveSoon();
        _ = RefreshCardsAsync();
        if (deliver) DeliverArrivals(before, _history.Current);
    }

    private void Undo()
    {
        if (!_history.Undo()) return;
        ShowState();
        SaveSoon();
        _ = RefreshCardsAsync();
    }

    private void Redo()
    {
        if (!_history.Redo()) return;
        ShowState();
        SaveSoon();
        _ = RefreshCardsAsync();
    }

    private void OnUndo(object sender, RoutedEventArgs e) => Undo();

    private void OnRedo(object sender, RoutedEventArgs e) => Redo();

    private void Stack() => Change(state => state.Stack(Surface.Selection, string.Format(Strings.Get("StackName"), state.Cards.Count(c => c.IsStack) + 1)));

    private void Unstack() => Change(state => state.Unstack(Surface.Selection));

    private void RemoveChosen() => Change(state => state.Remove(Surface.Selection));

    private void OnStack(object sender, RoutedEventArgs e) => Stack();

    /// <summary>How many cards fit side by side in what is in view.</summary>
    private int Columns => Math.Max((int)(Surface.ActualWidth / Surface.Zoom / (DeskState.CardWidth + DeskState.Gap)), 1);

    private void OnArrange(object sender, RoutedEventArgs e) => Change(state => state.Arrange(Surface.Selection, Columns));

    private void OnFitAll(object sender, RoutedEventArgs e) => Surface.FitAll();

    private void OnActualSize(object sender, RoutedEventArgs e) => ZoomTo(1);

    private void OnZoomIn(object sender, RoutedEventArgs e) => Surface.ZoomBy(1.25);

    private void OnZoomOut(object sender, RoutedEventArgs e) => Surface.ZoomBy(0.8);

    private void ZoomTo(double zoom) => Surface.ZoomBy(zoom / Surface.Zoom);

    private void ShowZoom() => ZoomButton.Content = $"{Surface.Zoom:P0}";

    // ---- putting files on the desk ----

    /// <summary>Files sent from Explorer: onto the desk, or into its Merge zone.</summary>
    internal void Receive(LaunchRequest request)
    {
        if (request.Verb != LaunchVerb.Merge)
        {
            Add(request.Files);
            return;
        }
        Surface.Select([]); // what happened to be selected is not part of this
        UseZone(ZoneKind.Merge);
        Add(request.Files, into: ZoneKind.Merge);
    }

    private async void OnAddFiles(object sender, RoutedEventArgs e) => Add(await PickFilesAsync());

    /// <summary>Puts documents on the desk, at a point of it or in the first free place, or into a zone.</summary>
    public void Add(IReadOnlyList<string> files, Windows.Foundation.Point? at = null, ZoneKind? into = null)
    {
        EnsureLoaded();
        if (files.Count == 0) return;
        var items = files.Select(f => new DeskItem(Path.GetFullPath(f))).ToArray();
        var cards = _history.Current.Cards;
        // Without a point: a new row under what is there, or the corner of what is in view.
        var place = at ?? (cards.Count == 0
            ? Surface.ToDesk(new Windows.Foundation.Point(24, 24))
            : new Windows.Foundation.Point(cards.Min(c => c.X), cards.Max(c => c.Y) + DeskState.CardHeight + DeskState.Gap));
        var known = cards.Select(c => c.Id).ToHashSet();
        Change(state =>
        {
            var next = state.Add(items, place.X, place.Y, at is null ? Math.Max(Columns, 6) : Math.Min(items.Length, 6));
            return into is { } kind ? next.MoveInto(kind, next.Cards.Select(c => c.Id).Where(id => !known.Contains(id)).ToArray()) : next;
        });
        var added = _history.Current.Cards.Select(c => c.Id).Where(id => !known.Contains(id)).ToArray();
        Surface.Select(added);
        if (added.Length > 0 && Surface.Cards.TryGetValue(added[0], out var first)) Surface.Reveal(first);
    }
}
