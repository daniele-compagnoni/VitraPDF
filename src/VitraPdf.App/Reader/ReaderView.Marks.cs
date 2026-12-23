using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Qpdf;
using VitraPdf.RenderHost;
using Windows.UI;
using Path = System.IO.Path;

namespace VitraPdf.App.Reader;

/// <summary>
/// Annotations and field values as they stand: the file's own, plus what has been done to them and
/// not yet saved. A page that differs from its file is drawn from a one-page preview of how it will
/// be saved.
/// </summary>
public sealed partial class ReaderView
{
    private sealed class PagePreview
    {
        public object[] Shown = [];
        public DocumentRef? Document;
        public bool Busy;
    }

    private readonly Dictionary<int, PageMarks> _inFile = []; // by source
    private readonly Dictionary<PageRef, PagePreview> _previews = [];
    private readonly Dictionary<int, PageElement> _outgoing = []; // shown until its replacement is sharp
    private CancellationTokenSource _marksCancel = new();

    /// <summary>Where a page is drawn from: its preview, if it has one, else its source.</summary>
    private (DocumentRef Document, int Page) Drawn(int index) =>
        _previews.TryGetValue(_slots[index].Ref, out var preview) && preview.Document is { } document ? (document, 0) : At(index);

    private void ForgetMarks()
    {
        _marksCancel.Cancel();
        _marksCancel = new CancellationTokenSource();
        CloseField(keep: false);
        foreach (var preview in _previews.Values)
            if (preview.Document is { } document) Forget(document);
        _previews.Clear();
        _inFile.Clear();
        _picked = null;
    }

    /// <summary>Reads a source's annotations and form boxes, in a process of its own.</summary>
    private async void LoadInFile(int source)
    {
        var session = _session;
        if (session is null) return;
        var cancel = _marksCancel.Token;
        try
        {
            var file = source == 0 ? session.Original : session.Inserted[source - 1];
            var marks = await Program.MarksAsync(file, cancel);
            if (marks is null || _disposed || cancel.IsCancellationRequested) return;
            _inFile[source] = marks;
            MarkAll();
            ShowFieldTools();
            if (PanelTabs.SelectedItem == NotesTab) FillPanel();
        }
        catch (Exception error)
        {
            if (error is not OperationCanceledException) Log.Warning("Annotations could not be read: {Error}", error.GetType().Name);
        }
    }

    private IReadOnlyList<Mark> MarksOn(int index)
    {
        if (_session is null || index < 0 || index >= _slots.Count) return [];
        var slot = _slots[index];
        var inFile = _inFile.TryGetValue(slot.Source, out var read) ? read.Marks.Where(m => m.Page.Page == slot.Page) : [];
        return _session.History.Current.MarksOn(slot, inFile);
    }

    // ---- changing ----

    private async Task<bool> ReviseMarksAsync(Func<EditState, EditState> change, DocumentRights needed = DocumentRights.Comment)
    {
        if (!await MayEditAsync(needed)) return false;
        return ReviseMarks(change);
    }

    /// <summary>For a change already known to be allowed.</summary>
    private bool ReviseMarks(Func<EditState, EditState> change)
    {
        if (_session is null || _saving) return false;
        if (!_session.History.Do(change(_session.History.Current))) return false;
        AfterMarks();
        return true;
    }

    /// <summary>Shows annotations as they now are. The pages themselves have not moved.</summary>
    private void AfterMarks()
    {
        if (_picked is { } picked) _picked = FindMark(picked);
        ShowEditState();
        RefreshPreviews();
        MarkAll();
        DropStaleDrafts();
        if (PanelTabs.SelectedItem == NotesTab) FillPanel();
    }

    /// <summary>The annotation as it now is, or null when it has gone.</summary>
    private Mark? FindMark(Mark mark)
    {
        for (int i = 0; i < _slots.Count; i++)
            if (_slots[i].Ref == mark.Page)
                return MarksOn(i).FirstOrDefault(mark.Is);
        return null;
    }

    // ---- previews ----

    /// <summary>What makes a page look unlike its file; empty when nothing does.</summary>
    private object[] Changes(PageSlot slot)
    {
        if (_session is null) return [];
        var state = _session.History.Current;
        var names = BoxesOf(slot).Select(b => b.Name).ToHashSet();
        return
        [
            .. (state.Marks ?? []).Where(m => m.Page == slot.Ref),
            .. (state.Removed ?? []).Where(r => r.Page == slot.Ref).Select(r => (object)r),
            .. (state.Fields ?? []).Where(f => f.Source == slot.Source && names.Contains(f.Name)),
        ];
    }

    private void RefreshPreviews()
    {
        foreach (var page in _elements.Keys.ToArray())
            if (page < _slots.Count) EnsurePreview(_slots[page]);
    }

    /// <summary>Makes a page's preview agree with the changes to it, however many times they change meanwhile.</summary>
    private async void EnsurePreview(PageSlot slot)
    {
        if (!_previews.TryGetValue(slot.Ref, out var preview))
        {
            if (Changes(slot).Length == 0) return;
            _previews[slot.Ref] = preview = new PagePreview();
        }
        if (preview.Busy) return; // the one at work looks again when it has finished

        preview.Busy = true;
        var session = _session;
        try
        {
            while (session is not null && session == _session && !_disposed)
            {
                var want = Changes(slot);
                if (want.SequenceEqual(preview.Shown)) break;

                DocumentRef? made = null;
                if (want.Length > 0)
                {
                    var file = await session.PreviewAsync(slot, session.History.Current, _marksCancel.Token);
                    if (_disposed || session != _session) return;
                    if (file is null)
                    {
                        Tell(InfoBarSeverity.Warning, "PreviewFailed");
                        break;
                    }
                    made = DocumentRef.For(file.Path, file.Password);
                }
                var old = preview.Document;
                (preview.Document, preview.Shown) = (made, want);
                Swap(slot.Ref);
                if (old is not null) Forget(old);
            }
        }
        catch (Exception error)
        {
            if (error is not OperationCanceledException) Log.Warning("A preview could not be made: {Error}", error.GetType().Name);
        }
        finally
        {
            preview.Busy = false;
        }
    }

    /// <summary>Draws a page anew, keeping the old drawing on top until the new one is sharp.</summary>
    private void Swap(PageRef page)
    {
        for (int i = 0; i < _slots.Count; i++)
        {
            if (_slots[i].Ref != page) continue;
            if (SidePanel.Visibility == Visibility.Visible && PanelTabs.SelectedItem == PagesTab
                && Thumbs.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: PageThumbnail row } container)
                LoadThumbnail(row, i, container);
            if (!_elements.TryGetValue(i, out var old)) continue;

            var element = MakeElement(i);
            _elements[i] = element;
            if (_outgoing.Remove(i, out var earlier))
            {
                // Still waiting for the last one: what is on top stays, and the one never seen goes.
                Surface.Children.Remove(old);
                old.Dispose();
                old = earlier;
            }
            else old.Dispose();
            _outgoing[i] = old;
            Surface.Children.Insert(Math.Max(Surface.Children.IndexOf(old), 0), element);
            int index = i;
            var shown = _previews.TryGetValue(page, out var preview) ? preview.Shown : [];
            element.Sharpened += _ =>
            {
                if (_outgoing.Remove(index, out var gone)) Surface.Children.Remove(gone);
                DropDrafts(index, shown);
            };
            Mark(element);
            Update(settled: true);
        }
    }

    // ---- the list of them ----

    private static string KindName(MarkKind kind) => Strings.Get("Kind" + kind);

    private static SolidColorBrush BrushOf(int colour, byte alpha = 255) =>
        new(Color.FromArgb(alpha, (byte)(colour >> 16), (byte)(colour >> 8), (byte)colour));

    private void ListMarks()
    {
        NotesList.Items.Clear();
        for (int page = 0; page < _slots.Count; page++)
            foreach (var mark in MarksOn(page))
            {
                var text = mark.Text.ReplaceLineEndings(" ");
                var where = string.Format(Strings.Get("PageName"), page + 1);
                if (mark.Author.Length > 0) where += $" · {mark.Author}";
                if (mark.Kind == MarkKind.Note && mark.Picture is not null) where += $" · {Strings.Get("NoteWithImage")}";
                var row = new PanelRow(text.Length > 0 ? text : KindName(mark.Kind), text.Length > 0 ? $"{KindName(mark.Kind)} · {where}" : where) { Item = mark };
                row.Lead(new Ellipse { Width = 10, Height = 10, Fill = BrushOf(mark.Colour), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                row.ContextFlyout = MarkMenu(mark);
                NotesList.Items.Add(row);
            }
        if (NotesList.Items.Count == 0) Empty("NoNotes");
    }

    private void OnNoteClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PanelRow { Item: Mark mark }) return;
        for (int page = 0; page < _slots.Count; page++)
        {
            if (_slots[page].Ref != mark.Page) continue;
            var area = mark.Area.Turned(TurnOf(page));
            Jump(new Place(page, Math.Max(area.Top - 0.1, 0)));
            UseTool(Tool.Select);
            _picked = mark;
            MarkAll();
            return;
        }
    }

    // ---- what can be done with one ----

    private MenuFlyout MarkMenu(Mark mark)
    {
        var menu = new MenuFlyout();
        void Add(string name, Action run)
        {
            var item = new MenuFlyoutItem { Text = Strings.Get(name) };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        if (mark.Kind != MarkKind.Signature) Add(mark.Kind is MarkKind.Text or MarkKind.Stamp ? "EditWords" : "EditComment", () => EditWords(mark));
        if (mark.Kind is not (MarkKind.Other or MarkKind.Signature))
        {
            var colours = new MenuFlyoutSubItem { Text = Strings.Get("MarkColour") };
            foreach (var (name, colour) in Palette)
            {
                var item = new MenuFlyoutItem { Text = Strings.Get("Colour" + name), Icon = new FontIcon { Glyph = "\uEA3B", Foreground = BrushOf(colour) } };
                item.Click += (_, _) => _ = ReviseMarksAsync(state => state.Put(mark with { Colour = colour, Redraw = true }));
                colours.Items.Add(item);
            }
            menu.Items.Add(colours);
        }
        Add("DeleteMark", () => RemoveMark(mark));
        return menu;
    }

    private void RemoveMark(Mark mark) => _ = ReviseMarksAsync(state => state.Erase(mark));

    private async void EditWords(Mark mark)
    {
        if (mark.Kind == MarkKind.Note)
        {
            if (await AskNoteAsync("EditComment", mark.Text, mark.Picture) is not { } note) return;
            // The picture is written anew only when it has changed.
            bool pictureChanged = !ReferenceEquals(note.Picture, mark.Picture);
            await ReviseMarksAsync(state => state.Put(mark with { Text = note.Text, Picture = note.Picture, Redraw = mark.Redraw || pictureChanged }));
            return;
        }
        bool drawn = mark.Kind is MarkKind.Text or MarkKind.Stamp;
        var text = await AskWordsAsync(drawn ? "EditWords" : "EditComment", mark.Text, drawn);
        if (text is null || (drawn && text.Length == 0)) return;
        var changed = mark with { Text = text, Redraw = mark.Redraw || drawn };
        // A text box grows to hold its words.
        if (mark.Kind == MarkKind.Text) changed = FitText(changed);
        await ReviseMarksAsync(state => state.Put(changed));
    }

    /// <returns>Null when cancelled, or when words to be drawn on the page hold characters it cannot show.</returns>
    private async Task<string?> AskWordsAsync(string title, string value, bool drawn)
    {
        var box = new TextBox { Text = value, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 120, Width = 360 };
        AutomationProperties.SetName(box, Strings.Get(title));
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        if (!await AskAsync(title, box, "Apply")) return null;
        var text = box.Text.Trim().ReplaceLineEndings("\n");
        if (!drawn || WinAnsi.CanShow(text)) return text;
        Tell(InfoBarSeverity.Warning, "TextCannotShow");
        return null;
    }

    /// <summary>A text box made as tall as its words need, keeping its top edge as the reader sees it.</summary>
    private Mark FitText(Mark mark)
    {
        int page = -1;
        for (int i = 0; i < _slots.Count && page < 0; i++)
            if (_slots[i].Ref == mark.Page) page = i;
        if (page < 0) return mark;

        var size = SourceSize(_slots[page]);
        var seen = mark.Area.Turned(mark.Upright);
        var turned = size.Turned(mark.Upright);
        float height = Appearance.TextHeight(mark.Text, mark.FontSize, (seen.Right - seen.Left) * turned.Width) / turned.Height;
        var fitted = seen with { Bottom = Math.Min(seen.Top + height, 1) };
        return mark with { Area = fitted.Turned(4 - (mark.Upright & 3)), Redraw = true };
    }

    // ---- a flattened copy ----

    private async void SaveFlattened()
    {
        TakeTyping();
        if (!await MayEditAsync(DocumentRights.Modify)) return;
        var target = await PickTargetAsync($"{Path.GetFileNameWithoutExtension(_path)} - {Strings.Get("FlattenedName")}");
        if (target is null || _session is null) return;
        if (string.Equals(target, _path, StringComparison.OrdinalIgnoreCase) || IsOpenElsewhere(target))
        {
            Tell(InfoBarSeverity.Warning, "TargetInUse");
            return;
        }
        var made = _session.NewWorkFile();
        try
        {
            if (await _session.ExportAsync(made, flatten: true) != EditStatus.Ok)
            {
                Tell(InfoBarSeverity.Warning, "FlattenFailed");
                return;
            }
            SafeFile.Copy(made, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("A flattened copy could not be written: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Warning, "FlattenFailed");
            return;
        }
        OpenRequested?.Invoke(target);
    }

    private void OnFlatten(object sender, RoutedEventArgs e) => SaveFlattened();
}
