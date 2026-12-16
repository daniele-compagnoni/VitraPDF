using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VitraPdf.Core;
using Windows.System;

namespace VitraPdf.App.Reader;

/// <summary>The view menu, history buttons and keyboard shortcuts.</summary>
public sealed partial class ReaderView
{
    private History _navigation = new();

    private void AddShortcuts()
    {
        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            shortcut.Invoked += (_, args) =>
            {
                args.Handled = true;
                action();
            };
            KeyboardAccelerators.Add(shortcut);
        }

        // Without this, hovering anywhere over the reader shows a tooltip naming a shortcut.
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        const VirtualKeyModifiers ctrl = VirtualKeyModifiers.Control, shift = VirtualKeyModifiers.Shift,
            alt = VirtualKeyModifiers.Menu, none = VirtualKeyModifiers.None;
        Add(VirtualKey.F4, none, TogglePanel);
        Add(VirtualKey.F9, none, ToggleInspector);
        Add(VirtualKey.G, ctrl, () => { PageBox.Focus(FocusState.Keyboard); PageBox.SelectAll(); });
        Add(VirtualKey.Number0, ctrl, () => UseFit(Fit.Page));
        Add(VirtualKey.Number1, ctrl, () => ZoomByHand(1));
        Add(VirtualKey.Number2, ctrl, () => UseFit(Fit.Width));
        Add(VirtualKey.Add, ctrl, () => ZoomByHand(Zoom.In(Scroller.ZoomFactor)));
        Add(VirtualKey.Subtract, ctrl, () => ZoomByHand(Zoom.Out(Scroller.ZoomFactor)));
        Add(VirtualKey.Left, alt, GoBack);
        Add(VirtualKey.Right, alt, GoForward);
        Add(VirtualKey.R, ctrl, () => Rotate(1));
        Add(VirtualKey.R, ctrl | shift, () => Rotate(3));
        Add(VirtualKey.F, ctrl, OpenSearch);
        Add(VirtualKey.F3, none, () => StepHit(1));
        Add(VirtualKey.F3, shift, () => StepHit(-1));
        Add(VirtualKey.D, ctrl, AddBookmark);
        Add(VirtualKey.P, ctrl, Print);
        Add(VirtualKey.C, ctrl, CopySelection);
        Add(VirtualKey.A, ctrl, SelectPage);
        Add(VirtualKey.Escape, none, Escape);
        Add(VirtualKey.S, ctrl, Save);
        Add(VirtualKey.S, ctrl | shift, SaveAs);
        Add(VirtualKey.Z, ctrl, Undo);
        Add(VirtualKey.Y, ctrl, Redo);
    }

    /// <summary>What the command palette offers while this document is in front.</summary>
    internal IEnumerable<(string Name, string Keys, Action Run)> PaletteCommands()
    {
        if (_layout is null) return [];

        void Layout(Microsoft.UI.Xaml.Controls.RadioMenuFlyoutItem item)
        {
            item.IsChecked = true;
            OnLayoutItem(item, new RoutedEventArgs());
        }
        void Colours(Microsoft.UI.Xaml.Controls.RadioMenuFlyoutItem item)
        {
            item.IsChecked = true;
            OnColoursItem(item, new RoutedEventArgs());
        }

        (string, string, Action)[] commands =
        [
            ("CmdFind", "Ctrl+F", OpenSearch),
            ("CmdGoToPage", "Ctrl+G", () => { PageBox.Focus(FocusState.Keyboard); PageBox.SelectAll(); }),
            ("CmdBookmark", "Ctrl+D", AddBookmark),
            ("CmdSave", "Ctrl+S", Save),
            ("CmdSaveAs", "Ctrl+Shift+S", SaveAs),
            ("CmdUndo", "Ctrl+Z", Undo),
            ("CmdRedo", "Ctrl+Y", Redo),
            ("CmdPrint", "Ctrl+P", Print),
            ("CmdRotateRight", "Ctrl+R", () => Rotate(1)),
            ("CmdRotateLeft", "Ctrl+Shift+R", () => Rotate(3)),
            ("CmdFitWidth", "Ctrl+2", () => UseFit(Fit.Width)),
            ("CmdFitPage", "Ctrl+0", () => UseFit(Fit.Page)),
            ("CmdActualSize", "Ctrl+1", () => ZoomByHand(1)),
            ("CmdSidePanel", "F4", TogglePanel),
            ("CmdInformation", "F9", ToggleInspector),
            ("CmdContinuous", "", () => Layout(ContinuousItem)),
            ("CmdOnePage", "", () => Layout(SingleItem)),
            ("CmdTwoPages", "", () => Layout(TwoItem)),
            ("CmdBook", "", () => Layout(BookItem)),
            ("CmdOriginal", "", () => Colours(OriginalItem)),
            ("CmdSepia", "", () => Colours(SepiaItem)),
            ("CmdNight", "", () => Colours(NightItem)),
            ("CmdAnnotate", "", () => ShowAnnotate(AnnotateBar.Visibility != Visibility.Visible)),
            ("CmdHighlight", "", () => { if (HasSelection) MarkSelection(Tool.Highlight); else UseTool(Tool.Highlight); }),
            ("CmdPen", "", () => UseTool(Tool.Pen)),
            ("CmdAddNote", "", () => UseTool(Tool.Note)),
            ("CmdAddText", "", () => UseTool(Tool.Text)),
            ("CmdSelectMarks", "", () => UseTool(Tool.Select)),
            ("CmdFillForm", "", () => { UseTool(Tool.None); StepField(1); }),
            ("CmdListNotes", "", () => { PanelTabs.SelectedItem = NotesTab; ShowPanel(true); }),
            ("CmdFlatten", "", SaveFlattened),
            ("CmdCrop", "", CropPages),
            ("CmdNumbers", "", AddNumbers),
            ("CmdReduce", "", ReduceSize),
            ("CmdImages", "", ExportImages),
            ("CmdText", "", ExportText),
            ("CmdShare", "", Share),
        ];
        return commands.Select(c => (Strings.Get(c.Item1), c.Item2, c.Item3));
    }

    /// <summary>Escape undoes the most recent layer: search, then selection, then full screen.</summary>
    private void Escape()
    {
        if (_drawingOn is not null) CancelDrawing();
        else if (_picked is not null)
        {
            _picked = null;
            MarkAll();
        }
        else if (_tool != Tool.None) UseTool(Tool.None);
        else if (SearchBar.Visibility == Visibility.Visible) CloseSearch();
        else if (HasSelection) ClearSelection();
        else if (Toolbar.Visibility == Visibility.Collapsed) FullScreenRequested?.Invoke();
    }

    /// <summary>Full screen leaves only the pages.</summary>
    internal void SetImmersive(bool immersive)
    {
        Toolbar.Visibility = immersive ? Visibility.Collapsed : Visibility.Visible;
        AnnotateBar.Visibility = !immersive && AnnotateButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SidePanel.Visibility = !immersive && PanelButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Inspector.Visibility = !immersive && InspectorButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (immersive) CloseSearch();
    }

    private void ShowChoices()
    {
        ContinuousItem.IsChecked = _mode == LayoutMode.Continuous;
        SingleItem.IsChecked = _mode == LayoutMode.Single;
        TwoItem.IsChecked = _mode == LayoutMode.TwoPages;
        BookItem.IsChecked = _mode == LayoutMode.Book;
        OriginalItem.IsChecked = _colours == PageColours.Original;
        SepiaItem.IsChecked = _colours == PageColours.Sepia;
        NightItem.IsChecked = _colours == PageColours.Night;
    }

    private void OnLayoutItem(object sender, RoutedEventArgs e)
    {
        var mode = SingleItem.IsChecked ? LayoutMode.Single
            : TwoItem.IsChecked ? LayoutMode.TwoPages
            : BookItem.IsChecked ? LayoutMode.Book
            : LayoutMode.Continuous;
        if (mode == _mode) return;
        var here = Here();
        _mode = mode;
        Rearrange(here);
    }

    private void Rotate(int quarters)
    {
        if (_layout is null) return;
        var here = Here();
        _turn = (_turn + quarters) & 3;
        Rearrange(here with { Down = 0 });
        FillPanel();
    }

    private void OnRotateRight(object sender, RoutedEventArgs e) => Rotate(1);

    private void OnRotateLeft(object sender, RoutedEventArgs e) => Rotate(3);

    private void Rearrange(Place keep)
    {
        if (_layout is null) return;
        _current = keep.Page;
        _startDown = keep.Down;
        _startZoom = Scroller.ZoomFactor;
        Arrange();
        Later(Place);
        SaveSoon();
    }

    private void OnColoursItem(object sender, RoutedEventArgs e)
    {
        var colours = SepiaItem.IsChecked ? PageColours.Sepia : NightItem.IsChecked ? PageColours.Night : PageColours.Original;
        if (colours != _colours) ColoursChanged?.Invoke(colours);
    }

    internal void SetColours(PageColours colours)
    {
        if (colours == _colours) return;
        _colours = colours;
        ShowChoices();
        if (_layout is null) return;
        ClearElements();
        FillPanel();
        Update(settled: true);
    }

    private void OnFullScreenItem(object sender, RoutedEventArgs e) => FullScreenRequested?.Invoke();

    private void GoBack()
    {
        if (_navigation.Back(Here()) is { } place) Show(place);
        ShowHistory();
    }

    private void GoForward()
    {
        if (_navigation.Forward(Here()) is { } place) Show(place);
        ShowHistory();
    }

    private void OnBack(object sender, RoutedEventArgs e) => GoBack();

    private void OnForward(object sender, RoutedEventArgs e) => GoForward();

    private void ShowHistory()
    {
        BackButton.IsEnabled = _navigation.CanGoBack;
        ForwardButton.IsEnabled = _navigation.CanGoForward;
    }
}
