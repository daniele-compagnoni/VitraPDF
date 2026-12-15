using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Qpdf;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Reader;

/// <summary>Changing the pages, undoing, and saving.</summary>
public sealed partial class ReaderView
{
    private EditSession? _session;
    private DocumentRights _rights;
    private bool _saving, _picking, _agreedToBreakSignatures;

    public bool HasUnsavedChanges => _session?.History.IsModified == true;

    /// <summary>The file this view shows. It changes on Save As.</summary>
    public string FilePath => _path;

    /// <summary>Whether there is something to save has changed.</summary>
    public event Action<ReaderView>? DirtyChanged;

    /// <summary>Save As moved this view to another file. The argument is where it was.</summary>
    public event Action<ReaderView, string>? Renamed;

    /// <summary>A file was made that the reader would want to see, such as extracted pages.</summary>
    public event Action<string>? OpenRequested;

    /// <summary>Asks whether a path is already open in another tab.</summary>
    public Func<string, bool> IsOpenElsewhere { get; set; } = _ => false;

    /// <summary>Starts over on the file as it is now: nothing edited, nothing to undo.</summary>
    private void StartSession(DocumentInfo info)
    {
        EndSession();
        _rights = info.Rights;
        _sourcePages = info.Pages;
        _session = new EditSession(_path, _document.Password, info.Pages.Count, Program.WorkFolder, Program.Editor);
        _savedSlots = _session.History.Current.Pages;
        UseSlots(_savedSlots);
        _agreedToBreakSignatures = false;
        _original = null;
        if (Inspector.Visibility == Visibility.Visible) Later(FillInspector);
        ShowEditState();
        LoadInFile(0);
    }

    private void EndSession()
    {
        ForgetMarks();
        foreach (var source in _inserted) Forget(source.Document);
        _inserted.Clear();
        _session?.Dispose();
        _session = null;
    }

    private void ShowEditState()
    {
        var history = _session?.History;
        UndoButton.Visibility = history?.CanUndo == true ? Visibility.Visible : Visibility.Collapsed;
        RedoButton.Visibility = history?.CanRedo == true ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Visibility = history?.IsModified == true ? Visibility.Visible : Visibility.Collapsed;
        DirtyChanged?.Invoke(this);
    }

    /// <summary>
    /// Whether this change may go ahead: the author may forbid it (the owner password lifts that),
    /// and a change to a signed document breaks its signatures, so that is asked about first.
    /// </summary>
    private async Task<bool> MayEditAsync(DocumentRights needed)
    {
        if (_session is null || _saving) return false;
        if ((_rights & needed) != needed && !await UnlockAsync(needed)) return false;
        if (needed == DocumentRights.Copy || (_rights & DocumentRights.Signed) == 0 || _agreedToBreakSignatures) return _session is not null;

        var answer = await AskAsync("SignedTitle", new TextBlock { Text = Strings.Get("SignedText"), TextWrapping = TextWrapping.Wrap }, "SignedContinue");
        return _agreedToBreakSignatures = answer && _session is not null;
    }

    private async Task<bool> UnlockAsync(DocumentRights needed)
    {
        var box = new PasswordBox { Header = Strings.Get("OwnerPassword") };
        var text = new TextBlock { Text = Strings.Get("RestrictedText"), TextWrapping = TextWrapping.Wrap };
        if (!await AskAsync("RestrictedTitle", new StackPanel { Spacing = 12, Children = { text, box } }, "Unlock")) return false;

        var unlocked = DocumentRef.For(_session!.Original.Path, box.Password);
        var info = await Program.Renderer.OpenAsync(unlocked);
        if (_disposed || info.Status != OpenStatus.Ok || (info.Rights & needed) != needed)
        {
            Program.Renderer.Close(unlocked);
            if (!_disposed) Tell(InfoBarSeverity.Warning, "WrongOwnerPassword");
            return false;
        }
        var old = _document;
        _document = unlocked;
        _rights = info.Rights;
        _mayPrint = info.MayPrint;
        _session.UsePassword(box.Password);
        Notice.IsOpen = false; // an earlier wrong password
        Redraw();
        Forget(old);
        return true;
    }

    private async Task<bool> AskAsync(string title, object content, string confirm)
    {
        if (XamlRoot is null) return false;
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
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary && !_disposed;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false; // another dialog is already open
        }
    }

    // ---- making changes ----

    /// <summary>The pages a command is about: those chosen in the thumbnails, else the one being read.</summary>
    private int[] Chosen()
    {
        if (SidePanel.Visibility == Visibility.Visible && PanelTabs.SelectedItem == PagesTab && Thumbs.SelectedItems.Count > 0)
            return [.. Thumbs.SelectedItems.OfType<int>().Where(i => i < _pages.Count).Order()];
        return _pages.Count == 0 ? [] : [_current];
    }

    private async Task EditAsync(Func<EditState, IReadOnlyList<int>, EditState> change, Func<int[], IEnumerable<int>>? thenChosen = null)
    {
        var chosen = Chosen();
        if (chosen.Length == 0 || !await MayEditAsync(DocumentRights.Assemble)) return;
        var next = change(_session!.History.Current, chosen);
        if (_session.History.Do(next)) AfterEdit(thenChosen?.Invoke(chosen) ?? chosen);
    }

    private void RotatePages(int quarters) => _ = EditAsync((state, chosen) => state.Rotate(chosen, quarters));

    private void RotateAllPages(int quarters) => _ = EditAsync((state, _) => state.Rotate(Enumerable.Range(0, state.Pages.Count).ToArray(), quarters));

    private void DeletePages() => _ = EditAsync((state, chosen) =>
    {
        var next = state.Delete(chosen);
        if (ReferenceEquals(next, state)) Tell(InfoBarSeverity.Warning, "KeepOnePage");
        return next;
    }, chosen => [chosen[0]]);

    private void DuplicatePages() => _ = EditAsync((state, chosen) => state.Duplicate(chosen),
        chosen => chosen.Select((page, before) => page + before + 1));

    private void MovePages(int step) => _ = EditAsync(
        (state, chosen) => state.Move(chosen, step < 0 ? chosen[0] - 1 : chosen[^1] + 2),
        chosen =>
        {
            int first = Math.Clamp(step < 0 ? chosen[0] - 1 : chosen[^1] + 2 - chosen.Length, 0, _pages.Count - chosen.Length);
            return Enumerable.Range(first, chosen.Length);
        });

    private async Task DropPagesAsync(int[] dragged, int before)
    {
        if (dragged.Length == 0 || !await MayEditAsync(DocumentRights.Assemble)) return;
        if (!_session!.History.Do(_session.History.Current.Move(dragged, before))) return;
        int first = before - dragged.Count(i => i < before);
        AfterEdit(Enumerable.Range(first, dragged.Length));
    }

    private void Undo() => Step(back: true);

    private void Redo() => Step(back: false);

    private void Step(bool back)
    {
        if (_session is null || _saving) return;
        if (!(back ? _session.History.Undo() : _session.History.Redo())) return;
        // Annotations and field values leave the pages where they are.
        if (!_session.History.Current.Pages.SequenceEqual(_slots)) AfterEdit([]);
        else
        {
            AfterMarks();
            FillInspector();
            if (PanelTabs.SelectedItem == OutlineTab) ListOutline();
        }
    }

    /// <summary>Shows the document as it now is, keeping the reader near where they were.</summary>
    private void AfterEdit(IEnumerable<int> chosen)
    {
        var here = Here();
        var was = _current < _slots.Count ? _slots[_current] : null;
        UseSlots(_session!.History.Current.Pages);

        // Places remembered by position no longer mean what they did.
        _navigation = new History();
        ShowHistory();
        _picked = null;
        ClearSelection();
        ClearHits();
        ShowEditState();
        PageCountText.Text = $"/ {_pages.Count}";

        var select = chosen.Where(i => i >= 0 && i < _pages.Count).ToArray();
        int follow = select.Length > 0 ? select[0] : was is null ? -1 : ViewOf(was.Source, was.Page);
        int page = follow >= 0 ? follow : Math.Clamp(here.Page, 0, _pages.Count - 1);
        _current = page;
        PageBox.Text = $"{page + 1}";
        Rearrange(new Place(page, 0));
        FillPanel();
        Select(select);
        if (SearchBar.Visibility == Visibility.Visible) StartSearch();
        FillInspector();
        RefreshPreviews();
    }

    /// <summary>Draws everything again, after the documents behind the pages were swapped.</summary>
    private void Redraw()
    {
        if (_layout is null) return;
        var here = Here();
        Rearrange(here);
        FillPanel();
    }

    // ---- inserting ----

    private static readonly string[] Pictures = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"];

    private int InsertAt => Chosen() is { Length: > 0 } chosen ? chosen[^1] + 1 : 0;

    private async void InsertBlank()
    {
        int at = InsertAt;
        if (!await MayEditAsync(DocumentRights.Assemble)) return;
        // The size of the page it follows.
        var size = _pages[Math.Clamp(at - 1, 0, _pages.Count - 1)];
        var path = _session!.NewWorkFile();
        PagePdf.Blank(path, size.Width, size.Height);
        AddPages(at, path, null, [size]);
    }

    private async void InsertFromFile()
    {
        int at = InsertAt;
        if (!await MayEditAsync(DocumentRights.Assemble)) return;
        var path = await PickAsync(async window =>
        {
            var picker = new FileOpenPicker(window);
            picker.FileTypeFilter.Add(".pdf");
            foreach (var type in Pictures) picker.FileTypeFilter.Add(type);
            return (await picker.PickSingleFileAsync())?.Path;
        });
        if (path is null || _disposed || _session is null) return;

        try
        {
            if (Pictures.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            {
                var page = _session.NewWorkFile();
                await PictureToPdfAsync(path, page);
                await AddPdfAsync(at, page);
            }
            else await AddPdfAsync(at, path);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Warning("Pages could not be inserted: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Warning, "InsertFailed");
        }
    }

    private async Task AddPdfAsync(int at, string path)
    {
        string? password = null;
        DocumentInfo info;
        while (true)
        {
            var probe = DocumentRef.For(path, password);
            info = await Program.Renderer.OpenAsync(probe);
            Program.Renderer.Close(probe);
            if (_disposed || _session is null) return;
            if (info.Status != OpenStatus.NeedsPassword) break;

            var box = new PasswordBox();
            if (!await AskAsync("PasswordTitle", box, "PasswordOpen")) return;
            password = box.Password;
        }
        if (info.Status != OpenStatus.Ok || info.Pages.Count == 0)
        {
            Tell(InfoBarSeverity.Warning, "InsertFailed");
            return;
        }
        if ((info.Rights & (DocumentRights.Copy | DocumentRights.Modify)) == 0)
        {
            Tell(InfoBarSeverity.Warning, "InsertNotAllowed");
            return;
        }
        AddPages(at, path, password, info.Pages);
    }

    private void AddPages(int at, string path, string? password, IReadOnlyList<PageSize> sizes)
    {
        int source = _session!.AddSource(path, password);
        _inserted.Add(new Inserted(DocumentRef.For(_session.Inserted[source - 1].Path, password), sizes));
        LoadInFile(source);
        var next = _session.History.Current.Insert(at, Enumerable.Range(0, sizes.Count).Select(page => new PageSlot(source, page)));
        if (_session.History.Do(next)) AfterEdit(Enumerable.Range(at, sizes.Count));
    }

    // ---- writing ----

    private async void Extract()
    {
        var chosen = Chosen();
        if (chosen.Length == 0 || !await MayEditAsync(DocumentRights.Copy)) return;
        var target = await PickTargetAsync($"{Path.GetFileNameWithoutExtension(_path)} - {Strings.Get("ExtractedName")}");
        if (target is null || _session is null) return;
        if (string.Equals(target, _path, StringComparison.OrdinalIgnoreCase) || IsOpenElsewhere(target))
        {
            Tell(InfoBarSeverity.Warning, "TargetInUse");
            return;
        }

        var pages = chosen.Select(i => _slots[i]).ToArray();
        var made = _session.NewWorkFile();
        try
        {
            if (await _session.WriteCopyAsync(made, pages, _session.History.Current) != EditStatus.Ok)
            {
                Tell(InfoBarSeverity.Warning, "ExtractFailed");
                return;
            }
            File.Copy(made, target, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Pages could not be extracted: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Warning, "ExtractFailed");
            return;
        }
        OpenRequested?.Invoke(target);
    }

    private Task<string?> PickTargetAsync(string suggested) => PickAsync(async window =>
    {
        var picker = new FileSavePicker(window) { SuggestedFileName = suggested };
        // Spelled out: the native build cannot hand Windows a list made by [..].
        picker.FileTypeChoices.Add("PDF", new List<string> { ".pdf" });
        return (await picker.PickSaveFileAsync())?.Path;
    });

    /// <summary>One file window at a time: they do not block the app, so they could otherwise pile up.</summary>
    private async Task<string?> PickAsync(Func<Microsoft.UI.WindowId, Task<string?>> show)
    {
        if (_picking || XamlRoot is null) return null;
        _picking = true;
        try
        {
            return await show(XamlRoot.ContentIslandEnvironment.AppWindowId);
        }
        finally
        {
            _picking = false;
        }
    }

    internal async void SaveAs()
    {
        TakeTyping();
        if (_session is null || _saving) return;
        var target = await PickTargetAsync(Path.GetFileNameWithoutExtension(_path));
        if (target is null || _disposed) return;
        if (!string.Equals(target, _path, StringComparison.OrdinalIgnoreCase) && IsOpenElsewhere(target))
        {
            Tell(InfoBarSeverity.Warning, "TargetInUse");
            return;
        }
        await SaveToAsync(target);
    }

    private void Save() => _ = SaveAsync();

    /// <returns>False when the changes are still only here.</returns>
    internal async Task<bool> SaveAsync()
    {
        TakeTyping();
        return !HasUnsavedChanges || await SaveToAsync(_path);
    }

    private async Task<bool> SaveToAsync(string target)
    {
        if (_session is null || _saving) return false;
        _saving = true;
        SaveButton.IsEnabled = false;
        var cancel = new CancellationTokenSource();
        var button = new Button { Content = Strings.Get("Cancel") };
        button.Click += (_, _) => cancel.Cancel();
        Notice.ActionButton = button;
        Tell(InfoBarSeverity.Informational, "Saving");

        SaveResult result;
        try
        {
            KeepOriginal();
            result = await _session.SaveAsync(target, Program.Settings.KeepBackup, verbatim: _rights.HasFlag(DocumentRights.Signed), cancel.Token);
        }
        catch (OperationCanceledException)
        {
            Notice.ActionButton = null;
            Tell(InfoBarSeverity.Informational, "SaveCancelled");
            return false;
        }
        catch (Exception error)
        {
            Log.Error("Saving failed: {Error}", error.GetType().Name);
            result = SaveResult.Failed;
        }
        finally
        {
            _saving = false;
            if (!_disposed) SaveButton.IsEnabled = true;
        }
        if (_disposed) return result == SaveResult.Ok;

        Notice.ActionButton = null;
        if (result != SaveResult.Ok)
        {
            Tell(InfoBarSeverity.Error, "Save" + result);
            var another = new Button { Content = Strings.Get("SaveAs") };
            another.Click += (_, _) => SaveAs();
            Notice.ActionButton = another;
            return false;
        }

        Saved(target);
        FillInspector();
        Tell(InfoBarSeverity.Success, "Saved");
        return true;
    }

    /// <summary>
    /// Before the first save, moves the view onto a private copy of the file, which the save will
    /// not change underneath it.
    /// </summary>
    private void KeepOriginal()
    {
        var before = _session!.Original.Path;
        _session.KeepOriginal();
        if (_session.Original.Path == before) return;

        var old = _document;
        _document = DocumentRef.For(_session.Original.Path, old.Password);
        Redraw();
        Forget(old);
    }

    private void Saved(string target)
    {
        var bookmarks = _record != 0 && Program.Library is { } library ? library.Bookmarks(_record) : [];
        var before = _savedSlots;
        _savedSlots = _session!.History.Current.Pages;

        // Bookmarks follow their pages. One whose page is gone goes to the next page that is left.
        var moved = new Dictionary<long, int>();
        var places = new List<(Library.Bookmark Bookmark, int Page)>();
        foreach (var bookmark in bookmarks)
        {
            int to = -1;
            for (int old = Math.Max(bookmark.Page, 0); to < 0 && old < before.Count; old++)
                to = IndexOf(_savedSlots, before[old].Source, before[old].Page);
            if (to < 0) to = _savedSlots.Count - 1;
            places.Add((bookmark, to));
            if (to != bookmark.Page) moved[bookmark.Id] = to;
        }

        var from = _path;
        if (!string.Equals(from, target, StringComparison.OrdinalIgnoreCase))
        {
            _path = target;
            StopWatching();
            Watch();
            _record = 0;
            Guard(() =>
            {
                if (Program.Library is not { } store) return;
                _record = store.OpenDocument(_path, Library.LibraryStore.Fingerprint(_path), _pages.Count, Program.Settings.KeepHistory);
                foreach (var (bookmark, page) in places)
                    store.AddBookmark(_record, page, bookmark.Down, bookmark.Name, bookmark.Colour, bookmark.Note);
            });
            Renamed?.Invoke(this, from);
        }
        else
        {
            Guard(() =>
            {
                if (_record == 0 || Program.Library is not { } store) return;
                store.MoveBookmarks(_record, moved);
                store.OpenDocument(_path, Library.LibraryStore.Fingerprint(_path), _pages.Count, keepHistory: false);
            });
        }

        _stamp = Stamp();
        SaveSoon();
        ShowEditState();
        FillPanel();
        FillInspector();
    }
}
