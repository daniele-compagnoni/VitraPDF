using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Library;
using VitraPdf.Qpdf;

namespace VitraPdf.App.Views;

// Running a zone, keeping what it makes, and saving that where it is wanted.
public sealed partial class DeskView
{
    private const string PartialExtension = ".partial";

    private CancellationTokenSource? _job;
    private bool _damagedAccepted;
    private readonly List<string> _partials = [];

    /// <summary>Whether a file is a result that has not been saved anywhere yet.</summary>
    private static bool IsResult(string path) =>
        path.StartsWith(Program.ResultsFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        CommitPanel(); // what has been typed counts, even if the box still has the focus
        switch (_active)
        {
            case ZoneKind.Merge: await WorkAsync("Merging", MergeAsync); break;
            case ZoneKind.Split: await WorkAsync("Splitting", SplitAsync); break;
            case ZoneKind.Transform: await WorkAsync("Transforming", TransformAsync); break;
        }
    }

    private void OnCancelWork(object sender, RoutedEventArgs e) => _job?.Cancel();

    /// <summary>One piece of work at a time, shown, and able to be stopped.</summary>
    private async Task WorkAsync(string doing, Func<CancellationToken, Task> work)
    {
        if (_job is not null) return;
        using var job = new CancellationTokenSource();
        _job = job;
        _damagedAccepted = false;
        Notice.IsOpen = false; // what was said about the last one
        _partials.Clear();
        Busy.Visibility = Visibility.Visible;
        var started = DateTime.UtcNow;
        Ring.IsActive = true;
        BusyText.Text = Strings.Get(doing);
        RunButton.IsEnabled = DeskBox.IsEnabled = DeskMenu.IsEnabled = false;
        try
        {
            await work(job.Token);
            Notifications.Finished(started, "NotifyDeskDone");
        }
        catch (OperationCanceledException)
        {
            Tell(InfoBarSeverity.Informational, "Cancelled");
        }
        catch (Exception error)
        {
            Log.Warning("Work on the desk failed: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Error, "WorkFailed");
        }
        finally
        {
            RemovePartials(); // whatever a stopped or failed job had half written
            _job = null;
            Busy.Visibility = Visibility.Collapsed;
            Ring.IsActive = false;
            DeskBox.IsEnabled = DeskMenu.IsEnabled = true;
            ShowOutcome();
        }
    }

    /// <summary>Somewhere to write to, moved into place only once the file is whole.</summary>
    private string NewPartial()
    {
        var folder = Path.Combine(Program.WorkFolder, "desk");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + PartialExtension);
        _partials.Add(path);
        return path;
    }

    private void RemovePartials()
    {
        foreach (var path in _partials)
            try
            {
                File.Delete(path); // nothing happens if it has been moved into place
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log.Warning("A half-written file could not be removed: {Error}", error.GetType().Name); // cleared at next start
            }
        _partials.Clear();
    }

    private static string KeepResult(string written, string name)
    {
        Directory.CreateDirectory(Program.ResultsFolder);
        var path = OutputName.Free(Program.ResultsFolder, name, File.Exists);
        File.Move(written, path);
        return path;
    }

    /// <returns>False when nothing was written; the reason has then been said.</returns>
    private async Task<bool> WriteAsync(EditJob job, string name, CancellationToken cancel)
    {
        var status = await Program.Editor(job, cancel);
        if (status == EditStatus.Damaged)
        {
            if (!_damagedAccepted)
            {
                var text = new TextBlock { Text = string.Format(Strings.Get("DamagedInput"), name), TextWrapping = TextWrapping.Wrap };
                _damagedAccepted = await AskAsync("DamagedTitle", text, "DamagedContinue");
                if (!_damagedAccepted) throw new OperationCanceledException();
            }
            status = await Program.Editor(job with { AllowDamaged = true }, cancel);
        }
        if (status == EditStatus.Ok) return true;
        Tell(InfoBarSeverity.Error, status == EditStatus.NeedsPassword ? "InputLocked" : "WriteFailed", name);
        return false;
    }

    /// <summary>Puts new files beside a zone, as unsaved cards.</summary>
    private void AddResults(ZoneKind kind, IReadOnlyList<string> paths)
    {
        int before = _history.Current.Cards.Count;
        Change(state =>
        {
            foreach (var path in paths)
            {
                var (x, y) = state.Beside(kind);
                state = state.Add([new DeskItem(path)], x, y);
            }
            return state;
        }, deliver: false);
        var added = _history.Current.Cards.Skip(before).Select(c => c.Id).ToArray();
        Surface.Select(added);
        _active = kind; // selecting the results must not take the panel elsewhere
        RefreshPanel();
        if (added.Length > 0 && Surface.Cards.TryGetValue(added[0], out var first))
        {
            Surface.UpdateLayout();
            Surface.Reveal(first);
        }
    }

    private static string Stem(string path) => Path.GetFileNameWithoutExtension(path);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private SourceFile Source(string path) => new(path, _passwords.GetValueOrDefault(path));

    private static SecurityChange? Protection(PasswordBox box) =>
        box.Password.Length == 0 ? null : new SecurityChange(false, box.Password, box.Password);

    private async Task MergeAsync(CancellationToken cancel)
    {
        var (slots, inputs, _) = PlanMerge();
        if (slots is not { Count: > 0 }) return;
        var options = _history.Current.Zone(ZoneKind.Merge)?.Merge ?? new MergeOptions();
        var name = OutputName.Make(options.Name.Length == 0 ? MergeOptions.DefaultName : options.Name,
            Stem(inputs[0].Item.Path), Today, inputs.Count);
        var about = options.Title.Length + options.Author.Length == 0 ? null
            : DocumentProperties.Empty.With("Title", options.Title).With("Author", options.Author);
        var password = MergePassword.Password;

        var written = NewPartial();
        var job = new EditJob("", null, inputs.Select(n => Source(n.Item.Path)).ToArray(), slots, written,
            Properties: about, Security: Protection(MergePassword),
            Assemble: new AssembleOptions(options.Outline, inputs.Select(n => Stem(n.Item.Path)).ToArray()));
        if (!await WriteAsync(job, name, cancel)) return;

        var result = KeepResult(written, name);
        if (password.Length > 0) _passwords[result] = password;
        MergePassword.Password = "";
        AddResults(ZoneKind.Merge, [result]);
    }

    private async Task SplitAsync(CancellationToken cancel)
    {
        var inputs = InputsOf(ZoneKind.Split);
        var options = _history.Current.Zone(ZoneKind.Split)?.Split ?? new SplitOptions();
        var pattern = options.Name.Length == 0 ? SplitOptions.DefaultName : options.Name;
        var results = new List<string>();

        foreach (var input in inputs)
        {
            var path = input.Item.Path;
            var source = Source(path);
            var all = input.Item.Page >= 0 ? [input.Item.Page] : Enumerable.Range(0, PageCountOf(input.Item)).ToArray();

            EditJob Part(IReadOnlyList<int> pages, string output) => new("", null, [source],
                pages.Select(p => new PageSlot(1, all[p])).ToArray(), output,
                Assemble: new AssembleOptions(OutlineMode.Keep, [Stem(path)]));

            IReadOnlyList<(string Title, IReadOnlyList<int> Pages)> parts;
            switch (options.Mode)
            {
                case SplitMode.Bookmarks:
                    var details = await Program.InspectAsync(source, cancel);
                    parts = details is null || input.Item.Page >= 0 ? [] : Plan.AtBookmarks(details.Outline, all.Length);
                    if (parts.Count == 0) Tell(InfoBarSeverity.Warning, "NoSplitBookmarks", Path.GetFileName(path));
                    break;
                case SplitMode.Size:
                    var limit = (long)(options.Megabytes * 1024 * 1024);
                    var sized = await Plan.BySizeAsync(all.Length, limit, async (first, length) =>
                    {
                        var trial = NewPartial();
                        if (!await WriteAsync(Part(Enumerable.Range(first, length).ToArray(), trial), Path.GetFileName(path), cancel))
                            throw new IOException("A part could not be measured.");
                        var size = new FileInfo(trial).Length;
                        File.Delete(trial);
                        return size;
                    });
                    parts = sized.Select(p => ("", p)).ToArray();
                    break;
                case SplitMode.Ranges:
                    parts = Plan.TryRanges(options.Ranges, all.Length, out var ranges, out _) ? ranges.Select(p => ("", p)).ToArray() : [];
                    break;
                case SplitMode.OddEven:
                    parts = Plan.OddAndEven(all.Length).Select(p => ("", p)).ToArray();
                    break;
                default:
                    parts = Plan.Every(all.Length, options.Pages).Select(p => ("", p)).ToArray();
                    break;
            }
            if (results.Count + parts.Count > MostParts)
            {
                Tell(InfoBarSeverity.Warning, "TooManyParts", results.Count + parts.Count, MostParts);
                break;
            }

            for (int i = 0; i < parts.Count; i++)
            {
                var (title, pages) = parts[i];
                // A part cut at a bookmark is best named for it, unless a name was asked for.
                var name = OutputName.Make(title.Length > 0 && pattern == SplitOptions.DefaultName ? "{title}" : pattern,
                    Stem(path), Today, inputs.Count, i + 1, title);
                BusyText.Text = string.Format(Strings.Get("SplittingPart"), i + 1, parts.Count);
                var written = NewPartial();
                if (!await WriteAsync(Part(pages, written), name, cancel)) return;
                results.Add(KeepResult(written, name));
            }
        }
        if (results.Count > 0) AddResults(ZoneKind.Split, results);
    }

    private async Task TransformAsync(CancellationToken cancel)
    {
        var inputs = InputsOf(ZoneKind.Transform);
        var options = _history.Current.Zone(ZoneKind.Transform)?.Transform ?? new TransformOptions();
        var password = TransformPassword.Password;
        var results = new List<string>();
        (string Key, string Value)[] fields =
            [("Title", options.Title), ("Author", options.Author), ("Subject", options.Subject), ("Keywords", options.Keywords)];

        foreach (var input in inputs)
        {
            var path = input.Item.Path;
            var source = Source(path);
            var pages = input.Item.Page >= 0 ? [input.Item.Page] : Enumerable.Range(0, PageCountOf(input.Item)).ToArray();

            DocumentProperties? about = null;
            if (options.ClearMetadata || fields.Any(f => f.Value.Length > 0))
            {
                var details = await Program.InspectAsync(source, cancel);
                if (details is null)
                {
                    Tell(InfoBarSeverity.Error, "InputUnreadable", Path.GetFileName(path));
                    return;
                }
                about = details.Properties;
                if (options.ClearMetadata) about = about with { Info = [], Xmp = null, RemoveHidden = true };
                foreach (var (key, value) in fields.Where(f => f.Value.Length > 0))
                {
                    about = about.With(key, value);
                    if (about.Xmp is not null) about = about with { Xmp = Xmp.Match(about.Xmp, about, only: key) };
                }
            }

            var name = OutputName.Make(Strings.Get("TransformedName"), Stem(path), Today);
            var written = NewPartial();
            var job = new EditJob(path, source.Password, [], pages.Select(p => new PageSlot(0, p, options.Turn)).ToArray(), written,
                Properties: about, Security: Protection(TransformPassword), Finish: options.Finish);
            if (!await WriteAsync(job, Path.GetFileName(path), cancel)) return;
            var result = KeepResult(written, name);
            if (password.Length > 0 || source.Password is not null) _passwords[result] = password.Length > 0 ? password : source.Password!;
            results.Add(result);
        }
        TransformPassword.Password = "";
        if (results.Count > 0) AddResults(ZoneKind.Transform, results);
    }

    // ---- saving ----

    /// <summary>Cards that have just come into the out tray are saved to its folder.</summary>
    private void DeliverArrivals(DeskState before, DeskState after)
    {
        if (after.Zone(ZoneKind.OutTray) is null) return;
        var had = before.Members(ZoneKind.OutTray).SelectMany(c => c.Items).Select(i => (i.Path, i.Page)).ToHashSet();
        var arrived = after.Members(ZoneKind.OutTray).SelectMany(c => c.Items).Where(i => !had.Contains((i.Path, i.Page))).ToArray();
        if (arrived.Length > 0) _ = SaveToTrayAsync(arrived);
    }

    private async Task SaveToTrayAsync(IReadOnlyList<DeskItem> items)
    {
        if (_history.Current.Zone(ZoneKind.OutTray) is not { } zone) return;
        var folder = zone.Folder;
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            if (await PickFolderAsync() is not { } chosen) return;
            folder = chosen;
            Change(state => state.ChangeZone(ZoneKind.OutTray, z => z with { Folder = folder }), deliver: false);
        }
        await SaveIntoAsync(items, folder);
    }

    private async Task SaveIntoAsync(IReadOnlyList<DeskItem> items, string folder)
    {
        int saved = 0;
        try
        {
            foreach (var item in items.DistinctBy(i => (i.Path, i.Page)))
            {
                var path = item.Path;
                if (!File.Exists(path)) continue;
                if (item.Page >= 0)
                {
                    var name = $"{Stem(path)} - {string.Format(Strings.Get("PageName"), item.Page + 1)}";
                    var written = NewPartial();
                    var job = new EditJob(path, _passwords.GetValueOrDefault(path), [], [new PageSlot(0, item.Page)], written);
                    if (!await WriteAsync(job, name, CancellationToken.None)) continue;
                    var target = OutputName.Free(folder, name, File.Exists);
                    await Task.Run(() => File.Move(written, target));
                }
                else
                {
                    // Already there: nothing to do.
                    if (string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)) continue;
                    var target = OutputName.Free(folder, Stem(path), File.Exists);
                    await Task.Run(() => File.Copy(path, target));
                    Saved(path, target);
                }
                saved++;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Log.Warning("A file could not be saved: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Error, "SaveToFolderFailed", folder);
            return;
        }
        if (saved > 0) Tell(InfoBarSeverity.Success, saved == 1 ? "SavedOne" : "SavedMany", saved, folder);
    }

    /// <summary>A result now lives somewhere of the user's choosing, so its cards point there.</summary>
    private void Saved(string from, string to)
    {
        if (!IsResult(from)) return;
        if (_passwords.TryGetValue(from, out var password)) _passwords[to] = password;
        _history.Amend(_history.Current.Repoint(from, to)); // saving is not something undo takes back
        ShowState();
        SaveSoon();
        _ = RefreshCardsAsync();
    }

    /// <summary>Saves the chosen results: one where asked, several into a folder.</summary>
    private async void SaveChosen()
    {
        var results = Chosen.SelectMany(c => c.Items).Where(i => i.Page < 0 && IsResult(i.Path) && File.Exists(i.Path))
            .DistinctBy(i => i.Path).ToArray();
        if (results.Length == 0) return;
        if (results.Length > 1)
        {
            if (await PickFolderAsync() is { } folder) await SaveIntoAsync(results, folder);
            return;
        }

        var from = results[0].Path;
        if (await PickSaveAsync(Stem(from)) is not { } to || string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            await Task.Run(() => File.Copy(from, to, overwrite: true)); // the window has asked about replacing
            Saved(from, to);
            Tell(InfoBarSeverity.Success, "SavedOne", 1, Path.GetDirectoryName(to)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("A file could not be saved: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Error, "SaveToFolderFailed", Path.GetDirectoryName(to)!);
        }
    }

    // ---- file windows ----

    /// <summary>One file window at a time.</summary>
    private async Task<T?> PickAsync<T>(Func<Microsoft.UI.WindowId, Task<T?>> pick) where T : class
    {
        if (XamlRoot is null || _asking) return null;
        _asking = true;
        try
        {
            return await pick(XamlRoot.ContentIslandEnvironment.AppWindowId);
        }
        catch (System.Runtime.InteropServices.COMException error)
        {
            Log.Warning("A file window could not be shown: {Error}", error.GetType().Name);
            return null;
        }
        finally
        {
            _asking = false;
        }
    }

    private async Task<IReadOnlyList<string>> PickFilesAsync() => await PickAsync<string[]>(async window =>
    {
        var picker = new FileOpenPicker(window);
        picker.FileTypeFilter.Add(".pdf");
        return (await picker.PickMultipleFilesAsync()).Select(f => f.Path).ToArray();
    }) ?? [];

    private Task<string?> PickFolderAsync() =>
        PickAsync(async window => (await new FolderPicker(window).PickSingleFolderAsync())?.Path);

    private Task<string?> PickSaveAsync(string suggested) => PickAsync(async window =>
    {
        var picker = new FileSavePicker(window) { SuggestedFileName = suggested };
        // Spelled out: the native build cannot hand Windows a list made by [..].
        picker.FileTypeChoices.Add("PDF", new List<string> { ".pdf" });
        return (await picker.PickSaveFileAsync())?.Path;
    });

    private async void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync() is not { } folder) return;
        Change(state => state.ChangeZone(ZoneKind.OutTray, z => z with { Folder = folder }), deliver: false);
        // Whatever was waiting in the tray for a folder can go now.
        var waiting = _history.Current.Members(ZoneKind.OutTray).SelectMany(c => c.Items).ToArray();
        if (waiting.Length > 0) await SaveIntoAsync(waiting, folder);
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (_history.Current.Zone(ZoneKind.OutTray)?.Folder is { } folder && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    // ---- recipes ----

    private void OnRecipeMenu(object? sender, object e)
    {
        RecipeMenu.Items.Clear();
        if (_active is not { } kind) return;
        IReadOnlyList<SavedRecipe> recipes = [];
        Keep(library => recipes = library.Recipes(kind));

        MenuFlyoutItem Item(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            return item;
        }

        foreach (var recipe in recipes)
            RecipeMenu.Items.Add(Item(recipe.Name, () =>
            {
                if (Recipe.FromJson(recipe.Settings) is { } settings) Change(state => state.Apply(kind, settings), deliver: false);
            }));
        if (recipes.Count > 0) RecipeMenu.Items.Add(new MenuFlyoutSeparator());
        RecipeMenu.Items.Add(Item(Strings.Get("SaveRecipe"), () => SaveRecipe(kind)));
        if (recipes.Count == 0) return;
        var delete = new MenuFlyoutSubItem { Text = Strings.Get("DeleteRecipe") };
        foreach (var recipe in recipes) delete.Items.Add(Item(recipe.Name, () => Keep(library => library.DeleteRecipe(recipe.Id))));
        RecipeMenu.Items.Add(delete);
    }

    private async void SaveRecipe(ZoneKind kind)
    {
        CommitPanel();
        var name = await AskNameAsync("SaveRecipeTitle", "", "RecipeNameBox");
        if (name is not null) Keep(library => library.SaveRecipe(kind, name, _history.Current.RecipeOf(kind).ToJson()));
    }
}
