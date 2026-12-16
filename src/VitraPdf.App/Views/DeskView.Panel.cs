using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using VitraPdf.App.Reader;
using VitraPdf.Core;
using VitraPdf.RenderHost;
using Windows.System;

namespace VitraPdf.App.Views;

// The panel beside the canvas: the settings of the zone being worked on, and what running it would make.
public sealed partial class DeskView
{
    private const int MostPreviewed = 60, MostParts = 500;

    /// <summary>One input of a merge as listed: an item of a card.</summary>
    private sealed record Input(int Card, int Index, DeskItem Item);

    private readonly Dictionary<string, string> _passwords = new(StringComparer.OrdinalIgnoreCase); // never saved
    private readonly Dictionary<(string Path, int Page), WriteableBitmap?> _previews = [];
    private bool _filling;
    private string _listed = "", _previewed = "";
    private int _previewRun, _focusRow = -1;

    private void SetUpPanel()
    {
        SplitMegabytes.Minimum = 0.1; // read from XAML it becomes 0.100000001, which a screen reader reads out
        foreach (var (box, apply) in new (TextBox, Action)[]
        {
            (MergeName, ApplyMerge), (MergeTitle, ApplyMerge), (MergeAuthor, ApplyMerge), (SplitRangesBox, ApplySplit),
            (SplitName, ApplySplit), (SetTitle, ApplyTransform), (SetAuthor, ApplyTransform), (SetSubject, ApplyTransform),
            (SetKeywords, ApplyTransform), (SetWatermark, ApplyTransform),
        })
            box.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                apply();
            };
    }

    private void RefreshPanel()
    {
        var state = _history.Current;
        var zone = _active is { } active ? state.Zone(active) : null;
        zone ??= state.Zones.FirstOrDefault(z => state.Members(z.Kind).Count > 0) ?? state.Zones.FirstOrDefault();
        _active = zone?.Kind;
        Panel.Visibility = zone is null ? Visibility.Collapsed : Visibility.Visible;
        if (zone is null) return;

        var kind = zone.Kind;
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        PanelTitle.Text = ZoneName(kind);
        MergeSection.Visibility = Shown(kind == ZoneKind.Merge);
        SplitSection.Visibility = Shown(kind == ZoneKind.Split);
        TransformSection.Visibility = Shown(kind == ZoneKind.Transform);
        TraySection.Visibility = Shown(kind == ZoneKind.OutTray);
        RunButton.Visibility = RecipeButton.Visibility = Shown(kind != ZoneKind.OutTray);
        if (kind != ZoneKind.OutTray) RunButton.Content = Strings.Get("Run" + kind);

        _filling = true;
        switch (kind)
        {
            case ZoneKind.Merge:
                var merge = zone.Merge ?? new MergeOptions();
                Interleave.IsChecked = merge.Interleave;
                OutlineBox.SelectedIndex = (int)merge.Outline;
                Fill(MergeName, merge.Name);
                Fill(MergeTitle, merge.Title);
                Fill(MergeAuthor, merge.Author);
                ListInputs();
                break;
            case ZoneKind.Split:
                var split = zone.Split ?? new SplitOptions();
                ModeBox.SelectedIndex = (int)split.Mode;
                SplitPages.Value = split.Pages;
                Fill(SplitRangesBox, split.Ranges);
                SplitMegabytes.Value = split.Megabytes;
                Fill(SplitName, split.Name);
                SplitPages.Visibility = Shown(split.Mode == SplitMode.EveryPages);
                SplitRangesBox.Visibility = Shown(split.Mode == SplitMode.Ranges);
                SplitMegabytes.Visibility = Shown(split.Mode == SplitMode.Size);
                break;
            case ZoneKind.Transform:
                var transform = zone.Transform ?? new TransformOptions();
                TurnBox.SelectedIndex = transform.Turn;
                ClearMetadata.IsChecked = transform.ClearMetadata;
                Fill(SetTitle, transform.Title);
                Fill(SetAuthor, transform.Author);
                Fill(SetSubject, transform.Subject);
                Fill(SetKeywords, transform.Keywords);
                Fill(SetWatermark, transform.Watermark);
                AddPageNumbers.IsChecked = transform.PageNumbers;
                CompressBox.SelectedIndex = transform.Compress is { } how ? (int)how + 1 : 0;
                break;
            default:
                TrayFolder.Text = zone.Folder.Length == 0 ? Strings.Get("TrayNoFolder") : zone.Folder;
                TrayOpen.IsEnabled = Directory.Exists(zone.Folder);
                break;
        }
        _filling = false;
        ShowOutcome();
    }

    /// <summary>
    /// A change made in the panel. Nothing happens when it changes nothing: showing the desk again
    /// would cancel a drag that leaving a box has just begun.
    /// </summary>
    private void Alter(Func<DeskState, DeskState> change)
    {
        var next = change(_history.Current);
        if (!ReferenceEquals(next, _history.Current)) Change(_ => next, deliver: false);
    }

    /// <summary>Takes what has been typed in the panel showing, and only that one.</summary>
    private void CommitPanel()
    {
        switch (_active)
        {
            case ZoneKind.Merge: ApplyMerge(); break;
            case ZoneKind.Split: ApplySplit(); break;
            case ZoneKind.Transform: ApplyTransform(); break;
        }
    }

    private static void Fill(TextBox box, string text)
    {
        if (box.FocusState == FocusState.Unfocused && box.Text != text) box.Text = text;
    }

    // ---- settings ----

    private void OnMergeChanged(object sender, RoutedEventArgs e) => ApplyMerge();

    private void OnMergeChosen(object sender, SelectionChangedEventArgs e) => ApplyMerge();

    private void ApplyMerge()
    {
        if (_filling || _history.Current.Zone(ZoneKind.Merge) is not { } zone) return;
        var options = new MergeOptions(Interleave.IsChecked == true, (OutlineMode)Math.Max(OutlineBox.SelectedIndex, 0),
            MergeName.Text.Trim(), MergeTitle.Text.Trim(), MergeAuthor.Text.Trim());
        if (options != (zone.Merge ?? new MergeOptions()))
            Alter(state => state.ChangeZone(ZoneKind.Merge, z => z with { Merge = options }));
    }

    private void OnSplitChanged(object sender, RoutedEventArgs e) => ApplySplit();

    private void OnSplitChosen(object sender, SelectionChangedEventArgs e) => ApplySplit();

    private void OnSplitNumber(NumberBox sender, NumberBoxValueChangedEventArgs args) => ApplySplit();

    private void ApplySplit()
    {
        if (_filling || _history.Current.Zone(ZoneKind.Split) is not { } zone) return;
        var was = zone.Split ?? new SplitOptions();
        var options = new SplitOptions((SplitMode)Math.Max(ModeBox.SelectedIndex, 0),
            double.IsFinite(SplitPages.Value) ? (int)Math.Clamp(SplitPages.Value, 1, 100_000) : was.Pages,
            SplitRangesBox.Text.Trim(),
            double.IsFinite(SplitMegabytes.Value) ? Math.Clamp(SplitMegabytes.Value, 0.1, 100_000) : was.Megabytes,
            SplitName.Text.Trim());
        if (options != was) Alter(state => state.ChangeZone(ZoneKind.Split, z => z with { Split = options }));
    }

    private void OnTransformChanged(object sender, RoutedEventArgs e) => ApplyTransform();

    private void OnTransformChosen(object sender, SelectionChangedEventArgs e) => ApplyTransform();

    private void OnTransformTyped(object sender, RoutedEventArgs e) => ShowOutcome();

    private void ApplyTransform()
    {
        if (_filling || _history.Current.Zone(ZoneKind.Transform) is not { } zone) return;
        var options = new TransformOptions(Math.Max(TurnBox.SelectedIndex, 0), ClearMetadata.IsChecked == true,
            SetTitle.Text.Trim(), SetAuthor.Text.Trim(), SetSubject.Text.Trim(), SetKeywords.Text.Trim(),
            SetWatermark.Text.Trim(), AddPageNumbers.IsChecked == true,
            CompressBox.SelectedIndex > 0 ? (Compression)(CompressBox.SelectedIndex - 1) : null);
        if (options != (zone.Transform ?? new TransformOptions()))
            Alter(state => state.ChangeZone(ZoneKind.Transform, z => z with { Transform = options }));
    }

    // ---- the inputs of a merge ----

    private IReadOnlyList<Input> InputsOf(ZoneKind kind) => _history.Current.Members(kind)
        .SelectMany(c => c.Items.Select((item, i) => new Input(c.Id, i, item))).ToArray();

    private void ListInputs()
    {
        var inputs = InputsOf(ZoneKind.Merge);
        // Built again only when the list itself changed, so that typing is not interrupted.
        var listed = string.Join('|', inputs.Select(n =>
        {
            _facts.TryGetValue(n.Item.Path, out var facts);
            return $"{_desk}:{n.Card}:{n.Index}:{n.Item.Path}:{n.Item.Page}:{facts?.Status}:{facts?.Pages.Count}";
        }));
        if (listed != _listed)
        {
            _listed = listed;
            Inputs.Items.Clear();
            for (int i = 0; i < inputs.Count; i++) Inputs.Items.Add(InputRow(inputs[i], i, inputs.Count));
            if (_focusRow >= 0 && _focusRow < Inputs.Items.Count)
            {
                Inputs.UpdateLayout();
                ((ListViewItem)Inputs.Items[_focusRow]).Focus(FocusState.Keyboard);
            }
            _focusRow = -1;
            return;
        }
        for (int i = 0; i < inputs.Count; i++)
        {
            var row = (Grid)((ListViewItem)Inputs.Items[i]).Content;
            foreach (var child in row.Children)
            {
                if (child is TextBox range && inputs[i].Item.Page < 0) Fill(range, inputs[i].Item.Range);
                else if (child is Button { Tag: "turn" } turn) turn.Content = TurnText(inputs[i].Item.Turn);
            }
        }
    }

    private static string TurnText(int turn) => $"{(turn % 4) * 90}°";

    private ListViewItem InputRow(Input input, int at, int count)
    {
        var (card, index, item) = input;
        var name = Path.GetFileName(item.Path);
        _facts.TryGetValue(item.Path, out var facts);

        var grid = new Grid { ColumnSpacing = 4, RowSpacing = 4, Padding = new Thickness(0, 6, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 2; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < 2; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        void Place(FrameworkElement element, int row, int column, int span = 1)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Grid.SetColumnSpan(element, span);
            grid.Children.Add(element);
        }

        var pages = facts is { Status: OpenStatus.Ok, Missing: false }
            ? string.Format(Strings.Get(facts.Pages.Count == 1 ? "OnePage" : "PagesCount"), facts.Pages.Count) : "";
        var title = new TextBlock
        {
            Text = item.Page >= 0 ? $"{name}, {string.Format(Strings.Get("PageName"), item.Page + 1)}"
                : pages.Length > 0 ? $"{name}  ({pages})" : name,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(title, item.Path);
        Place(title, 0, 0);

        Button Small(string glyph, string label, Action action, bool enabled)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(6, 2, 6, 2), IsEnabled = enabled };
            AutomationProperties.SetName(button, string.Format(Strings.Get(label), name));
            ToolTipService.SetToolTip(button, string.Format(Strings.Get(label), name));
            button.Click += (_, _) => action();
            return button;
        }

        Place(Small("", "MoveUp", () => MoveInput(at, at - 1), at > 0), 0, 1);
        Place(Small("", "MoveDown", () => MoveInput(at, at + 1), at < count - 1), 0, 2);

        if (facts is { Status: OpenStatus.NeedsPassword })
        {
            var password = new PasswordBox { PlaceholderText = Strings.Get("InputPassword") };
            AutomationProperties.SetName(password, string.Format(Strings.Get("PasswordOf"), name));
            password.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                Unlock(item.Path, password.Password);
            };
            password.LostFocus += (_, _) => Unlock(item.Path, password.Password);
            Place(password, 1, 0, 3);
        }
        else
        {
            var range = new TextBox
            {
                Text = item.Page >= 0 ? string.Format(Strings.Get("PageName"), item.Page + 1) : item.Range,
                PlaceholderText = Strings.Get("AllPages"),
                IsEnabled = item.Page < 0,
            };
            AutomationProperties.SetName(range, string.Format(Strings.Get("RangeOf"), name));
            ToolTipService.SetToolTip(range, Strings.Get("RangeHelp"));
            long desk = _desk;
            void Apply()
            {
                // The box may outlive its row: only the same item of the same desk is meant.
                if (desk == _desk) Alter(state => state.ChangeItem(card, index, i => i.Path == item.Path ? i with { Range = range.Text.Trim() } : i));
            }
            range.LostFocus += (_, _) =>
            {
                if (item.Page < 0) Apply();
            };
            range.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                Apply();
            };
            Place(range, 1, 0);

            var turn = new Button { Content = TurnText(item.Turn), Tag = "turn", MinWidth = 56 };
            AutomationProperties.SetName(turn, string.Format(Strings.Get("TurnInput"), name));
            ToolTipService.SetToolTip(turn, string.Format(Strings.Get("TurnInput"), name));
            turn.Click += (_, _) => Alter(state => state.ChangeItem(card, index, i => i with { Turn = (i.Turn + 1) % 4 }));
            Place(turn, 1, 1, 2);
        }

        var row = new ListViewItem
        {
            Content = grid, Tag = input, Padding = new Thickness(4, 0, 4, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(row, $"{at + 1}. {title.Text}");
        return row;
    }

    private void Unlock(string path, string password)
    {
        if (password.Length == 0 || (_passwords.TryGetValue(path, out var known) && known == password)) return;
        _passwords[path] = password;
        _facts.Remove(path);
        foreach (var face in _faces.Values) face.Shown = null;
        _ = RefreshCardsAsync();
    }

    private IReadOnlyList<(int Card, int Index)> ListedOrder() =>
        Inputs.Items.Cast<ListViewItem>().Select(row => (Input)row.Tag).Select(n => (n.Card, n.Index)).ToList();

    private void MoveInput(int from, int to)
    {
        var rows = ListedOrder();
        if (to < 0 || to >= rows.Count) return;
        var order = DeskState.MoveRow(rows, from, to);
        _focusRow = order.ToList().IndexOf(rows[from]);
        // Later: the list that holds the button just pressed is about to be rebuilt.
        DispatcherQueue.TryEnqueue(() => Alter(state => state.Reorder(ZoneKind.Merge, order)));
    }

    private void OnInputsReordered(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var order = ListedOrder();
        if (args.Items is [ListViewItem { Tag: Input dragged }])
        {
            // Worked out from where it was, so that it cannot land inside another stack.
            var before = InputsOf(ZoneKind.Merge).Select(n => (n.Card, n.Index)).ToList();
            var row = (dragged.Card, dragged.Index);
            order = DeskState.MoveRow(before, before.IndexOf(row), order.ToList().IndexOf(row)).ToList();
        }
        _listed = ""; // the rows are already in the new order; their buttons are not
        DispatcherQueue.TryEnqueue(() =>
        {
            Alter(state => state.Reorder(ZoneKind.Merge, order));
            RefreshPanel();
        });
    }

    // ---- what would be made ----

    /// <returns>The pages a merge would take, or why it cannot run.</returns>
    private (IReadOnlyList<PageSlot>? Slots, IReadOnlyList<Input> Inputs, string Text) PlanMerge()
    {
        var inputs = InputsOf(ZoneKind.Merge);
        if (inputs.Count == 0) return (null, inputs, Strings.Get("MergeEmpty"));

        var taken = new List<(IReadOnlyList<int>, int)>();
        var notes = new List<string>();
        foreach (var input in inputs)
        {
            if (Trouble(input.Item.Path) is { } trouble) return (null, inputs, trouble);
            var facts = _facts[input.Item.Path];
            var name = Path.GetFileName(input.Item.Path);
            IReadOnlyList<int> pages;
            if (input.Item.Page >= 0)
            {
                if (input.Item.Page >= facts.Pages.Count) return (null, inputs, string.Format(Strings.Get("PageGone"), name));
                pages = [input.Item.Page];
            }
            else if (!PageRange.TryParse(input.Item.Range, facts.Pages.Count, out pages, out var wrong))
                return (null, inputs, string.Format(Strings.Get("WrongRange"), name, wrong));
            taken.Add((pages, input.Item.Turn));

            if (facts.Rights.HasFlag(DocumentRights.Signed)) notes.Add(string.Format(Strings.Get("NoteSigned"), name));
            if (Restricted(facts)) notes.Add(string.Format(Strings.Get("NoteRestricted"), name));
            if (_passwords.ContainsKey(input.Item.Path) && MergePassword.Password.Length == 0)
                notes.Add(string.Format(Strings.Get("NoteOpenPassword"), name));
        }

        var options = _history.Current.Zone(ZoneKind.Merge)?.Merge ?? new MergeOptions();
        var slots = Plan.Merge(taken, options.Interleave);
        var text = string.Format(Strings.Get(inputs.Count == 1 ? "MergeOne" : "MergeMany"), inputs.Count, slots.Count);
        return (slots, inputs, string.Join('\n', notes.Distinct().Prepend(text)));
    }

    private static bool Restricted(FileFacts facts) => !facts.MayPrint
        || (facts.Rights & (DocumentRights.Modify | DocumentRights.Assemble | DocumentRights.Copy)) != (DocumentRights.Modify | DocumentRights.Assemble | DocumentRights.Copy);

    /// <returns>Why a file cannot be used yet, or null when it can.</returns>
    private string? Trouble(string path)
    {
        var name = Path.GetFileName(path);
        if (!_facts.TryGetValue(path, out var facts)) return Strings.Get("ReadingFiles");
        if (facts.Missing) return string.Format(Strings.Get("InputMissing"), name);
        return facts.Status switch
        {
            OpenStatus.Ok => null,
            OpenStatus.NeedsPassword => string.Format(Strings.Get("InputLocked"), name),
            _ => string.Format(Strings.Get("InputUnreadable"), name),
        };
    }

    private int PageCountOf(DeskItem item) => item.Page >= 0 ? 1 : _facts[item.Path].Pages.Count;

    private void ShowOutcome()
    {
        if (_active is not { } kind || _history.Current.Zone(kind) is not { } zone) return;
        string text;
        bool ready = false;
        var pages = new List<(string Path, int Page, int Turn)>();
        var inputs = InputsOf(kind);
        var trouble = inputs.Select(n => Trouble(n.Item.Path)).FirstOrDefault(t => t is not null);

        switch (kind)
        {
            case ZoneKind.Merge:
                var plan = PlanMerge();
                text = plan.Text;
                if (plan.Slots is { Count: > 0 } slots)
                {
                    ready = true;
                    pages.AddRange(slots.Take(MostPreviewed).Select(s => (plan.Inputs[s.Source - 1].Item.Path, s.Page, s.Turn)));
                }
                break;

            case ZoneKind.Split:
                var split = zone.Split ?? new SplitOptions();
                if (inputs.Count == 0) text = Strings.Get("SplitEmpty");
                else if (trouble is not null) text = trouble;
                else if (split.Mode is SplitMode.Bookmarks or SplitMode.Size) (text, ready) = (Strings.Get("SplitLater"), true);
                else
                {
                    int parts = 0;
                    string? wrong = null;
                    foreach (var input in inputs)
                    {
                        int count = PageCountOf(input.Item);
                        if (split.Mode == SplitMode.EveryPages) parts += Plan.Every(count, split.Pages).Count;
                        else if (split.Mode == SplitMode.OddEven) parts += Plan.OddAndEven(count).Count;
                        else if (Plan.TryRanges(split.Ranges, count, out var ranges, out var bad)) parts += ranges.Count;
                        else wrong = split.Ranges.Length == 0 ? Strings.Get("SplitNoRanges")
                            : string.Format(Strings.Get("WrongRange"), Path.GetFileName(input.Item.Path), bad);
                    }
                    if (wrong is not null) text = wrong;
                    else if (parts > MostParts) text = string.Format(Strings.Get("TooManyParts"), parts, MostParts);
                    else (text, ready) = (string.Format(Strings.Get(parts == 1 ? "SplitOne" : "SplitMany"), parts), true);
                }
                if (ready)
                    foreach (var path in inputs.Select(n => n.Item.Path).Where(_passwords.ContainsKey).Distinct())
                        text += "\n" + string.Format(Strings.Get("NoteOpenPassword"), Path.GetFileName(path));
                break;

            case ZoneKind.Transform:
                var transform = zone.Transform ?? new TransformOptions();
                if (inputs.Count == 0) text = Strings.Get("TransformEmpty");
                else if (trouble is not null) text = trouble;
                else if (transform == new TransformOptions() && TransformPassword.Password.Length == 0) text = Strings.Get("TransformNothing");
                else if (!WinAnsi.CanShow(transform.Watermark)) text = Strings.Get("NumbersLetters");
                else if (inputs.FirstOrDefault(n => !Allows(n.Item.Path, transform)) is { } barred)
                    text = string.Format(Strings.Get("InputForbids"), Path.GetFileName(barred.Item.Path));
                else
                {
                    var signed = inputs.Any(n => _facts[n.Item.Path].Rights.HasFlag(DocumentRights.Signed));
                    text = string.Format(Strings.Get(inputs.Count == 1 ? "TransformOne" : "TransformMany"), inputs.Count);
                    if (signed) text += "\n" + Strings.Get("NoteSignedCopy");
                    ready = true;
                }
                break;

            default:
                text = Strings.Get("TrayHelp");
                break;
        }

        Outcome.Text = text;
        RunButton.IsEnabled = ready && _job is null;
        _ = ShowPreviewAsync(pages);
    }

    /// <summary>Whether a document's restrictions leave room for what is asked.</summary>
    private bool Allows(string path, TransformOptions options)
    {
        var rights = _facts[path].Rights;
        if (options.Turn != 0 && !rights.HasFlag(DocumentRights.Assemble)) return false;
        bool more = options with { Turn = 0 } != new TransformOptions() || TransformPassword.Password.Length > 0;
        return !more || rights.HasFlag(DocumentRights.Modify);
    }

    private async Task ShowPreviewAsync(IReadOnlyList<(string Path, int Page, int Turn)> pages)
    {
        var shown = string.Join('|', pages);
        if (shown == _previewed) return;
        _previewed = shown;
        int run = ++_previewRun;

        Preview.Items.Clear();
        var images = new List<Image>();
        for (int i = 0; i < pages.Count; i++)
        {
            var (path, page, turn) = pages[i];
            var image = new Image { Width = 60, Height = 78, Stretch = Stretch.Uniform, RenderTransformOrigin = new(0.5, 0.5) };
            if (turn != 0) image.RenderTransform = new RotateTransform { Angle = turn * 90 };
            images.Add(image);
            var cell = new StackPanel { Width = 68 };
            cell.Children.Add(new Grid { Width = 60, Height = 78, Children = { image } });
            cell.Children.Add(new TextBlock { Text = (i + 1).ToString(), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            var tip = $"{Path.GetFileName(path)}, {string.Format(Strings.Get("PageName"), page + 1)}";
            ToolTipService.SetToolTip(cell, tip);
            AutomationProperties.SetName(cell, $"{i + 1}: {tip}");
            Preview.Items.Add(cell);
        }

        foreach (var group in pages.Select((p, i) => (p.Path, p.Page, At: i)).GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase))
        {
            DocumentRef? document = null;
            try
            {
                foreach (var (path, page, at) in group)
                {
                    if (run != _previewRun) return;
                    if (!_previews.TryGetValue((path, page), out var picture))
                    {
                        var facts = _facts[path];
                        if (document is null)
                        {
                            document = DocumentRef.For(path, _passwords.GetValueOrDefault(path));
                            await Program.Renderer.OpenAsync(document);
                        }
                        picture = await Bitmaps.ThumbnailAsync(document, page, facts.Pages[page], RenderPriority.Thumbnail, default);
                        if (_previews.Count > 400) _previews.Clear();
                        _previews[(path, page)] = picture;
                    }
                    images[at].Source = picture;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Log.Warning("A preview could not be drawn: {Error}", error.GetType().Name);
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
}
