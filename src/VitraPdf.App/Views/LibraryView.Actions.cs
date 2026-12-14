using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Library;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace VitraPdf.App.Views;

// What can be done with documents: adding, opening, tags, collections, renaming and relinking.
public sealed partial class LibraryView
{
    private const string DefaultPattern = "{author} - {title} ({year})";
    private bool _asking;

    private LibraryItem[] Chosen => Documents.SelectedItems.Cast<LibraryEntry>().Select(e => e.Item).ToArray();

    // ---- adding ----

    private void OnAddFolder(object sender, RoutedEventArgs e) => AddFolder();

    private void OnAddFiles(object sender, RoutedEventArgs e) => AddFiles();

    /// <summary>Asks for a folder and watches it from now on.</summary>
    internal async void AddFolder(XamlRoot? from = null)
    {
        var folder = await PickAsync(from ?? XamlRoot, async window => (await new FolderPicker(window).PickSingleFolderAsync())?.Path);
        if (folder is null || Program.Library is not { } library) return;
        Change(() => library.AddFolder(folder));
        Program.Indexer?.Wake();
    }

    private async void AddFiles()
    {
        var files = await PickAsync(XamlRoot, async window =>
        {
            var picker = new FileOpenPicker(window);
            picker.FileTypeFilter.Add(".pdf");
            return (await picker.PickMultipleFilesAsync()).Select(f => f.Path).ToArray();
        });
        if (files is not null) Add(files);
    }

    /// <summary>Puts files in the library where they are.</summary>
    public void Add(IReadOnlyList<string> files)
    {
        if (files.Count == 0 || Program.Library is not { } library) return;
        Change(() =>
        {
            foreach (var path in files)
            {
                var file = new FileInfo(path);
                if (file.Exists) library.Note(file.FullName, LibraryStore.Fingerprint(file.FullName), file.Length, file.LastWriteTimeUtc.Ticks, byHand: true);
            }
        });
        Program.Indexer?.Wake();
    }

    private static async Task<T?> PickAsync<T>(XamlRoot? root, Func<Microsoft.UI.WindowId, Task<T?>> pick) where T : class
    {
        if (root is null) return null;
        try
        {
            return await pick(root.ContentIslandEnvironment.AppWindowId);
        }
        catch (COMException error)
        {
            Log.Warning("A file window could not be shown: {Error}", error.GetType().Name);
            return null;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        // A row let go of over the list it came from must not open: the window would take it so.
        if (e.DataView.Contains(DeskView.CardsFormat))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
        }
        else OnFilesOver(e);
    }

    private static void OnFilesOver(DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Strings.Get("DropAddToLibrary");
        e.Handled = true; // the window would open the files in tabs
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var paths = (await e.DataView.GetStorageItemsAsync()).Select(i => i.Path).ToArray();
        // A folder dropped here is one to watch.
        var folders = paths.Where(Directory.Exists).ToArray();
        if (folders.Length > 0 && Program.Library is { } library)
            Change(() =>
            {
                foreach (var folder in folders) library.AddFolder(folder);
            });
        Add(LaunchArguments.PdfFiles(paths, Environment.CurrentDirectory));
        Program.Indexer?.Wake();
    }

    // ---- opening ----

    private void Open(IReadOnlyList<LibraryEntry> entries)
    {
        foreach (var item in entries.Select(e => e.Item).Take(10))
        {
            if (!File.Exists(item.Path)) Tell("DocumentGone", InfoBarSeverity.Warning, Path.GetFileName(item.Path));
            else OpenRequested?.Invoke(item.Path, item.Page);
        }
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Above<ListViewItem>(e.OriginalSource) is { } container && Documents.ItemFromContainer(container) is LibraryEntry entry) Open([entry]);
    }

    private void OnListKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) Open(Documents.SelectedItems.Cast<LibraryEntry>().ToArray());
        else if (e.Key == VirtualKey.Delete && Chosen.Length > 0) AskRemove(Chosen);
        else return;
        e.Handled = true;
    }

    // ---- the menu ----

    private void OnMenu(UIElement sender, ContextRequestedEventArgs args)
    {
        if (Program.Library is not { } library || Above<ListViewItem>(args.OriginalSource) is not { } container
            || Documents.ItemFromContainer(container) is not LibraryEntry under) return;
        args.Handled = true;
        if (!Documents.SelectedItems.Contains(under))
        {
            Documents.SelectedItems.Clear();
            Documents.SelectedItems.Add(under);
        }

        var entries = Documents.SelectedItems.Cast<LibraryEntry>().ToArray();
        var chosen = Chosen;
        var ids = chosen.Select(i => i.Id).ToArray();
        var one = chosen.Length == 1 ? chosen[0] : null;
        IReadOnlyList<string> tags = [];
        IReadOnlyList<Collection> collections = [];
        IReadOnlyList<Rename> renames = [];
        Keep(() => (tags, collections, renames) = (library.Tags(), library.Collections(), library.LastRenames()));

        var menu = new MenuFlyout();
        menu.Items.Add(Item("MenuOpen", () => Open(entries)));
        menu.Items.Add(Item("MenuAddToDesk", () => DeskRequested?.Invoke(chosen.Select(i => i.Path).Where(File.Exists).ToArray())));
        if (one is { Missing: false }) menu.Items.Add(Item("MenuShowInFolder", () => ShowInFolder(one.Path)));
        menu.Items.Add(new MenuFlyoutSeparator());

        bool favourite = chosen.All(i => i.Favourite);
        menu.Items.Add(Item(favourite ? "MenuUnfavourite" : "MenuFavourite", () => Change(() => library.SetFavourite(ids, !favourite))));

        var status = new MenuFlyoutSubItem { Text = Strings.Get("MenuStatus") };
        foreach (var value in Enum.GetValues<ReadingStatus>())
        {
            var item = new ToggleMenuFlyoutItem { Text = Strings.Get("Status" + value), IsChecked = chosen.All(i => i.Status == value) };
            item.Click += (_, _) => Change(() => library.SetStatus(ids, value));
            status.Items.Add(item);
        }
        menu.Items.Add(status);

        var tagMenu = new MenuFlyoutSubItem { Text = Strings.Get("MenuTags") };
        foreach (var tag in tags)
        {
            var item = new ToggleMenuFlyoutItem { Text = tag, IsChecked = chosen.All(i => i.Tags.Contains(tag)) };
            item.Click += (_, _) => Change(() => library.SetTag(ids, tag, item.IsChecked));
            tagMenu.Items.Add(item);
        }
        if (tags.Count > 0) tagMenu.Items.Add(new MenuFlyoutSeparator());
        tagMenu.Items.Add(Item("MenuNewTag", async () =>
        {
            if (await AskNameAsync("NewTagTitle", "TagNameBox") is { } name) Change(() => library.SetTag(ids, name, true));
        }));
        menu.Items.Add(tagMenu);

        var collect = new MenuFlyoutSubItem { Text = Strings.Get("MenuCollect") };
        foreach (var collection in collections.Where(c => !c.IsSmart))
        {
            var item = new MenuFlyoutItem { Text = collection.Name };
            item.Click += (_, _) => Change(() => library.SetCollected(collection.Id, ids, true));
            collect.Items.Add(item);
        }
        if (collect.Items.Count > 0) collect.Items.Add(new MenuFlyoutSeparator());
        collect.Items.Add(Item("MenuNewCollection", async () =>
        {
            if (await AskNameAsync("NewCollectionTitle", "CollectionNameBox") is not { } name) return;
            // A name already used by a saved search would turn it into a plain collection.
            if (collections.Any(c => c.IsSmart && c.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))) Tell("NameTaken", InfoBarSeverity.Warning, name);
            else Change(() => library.SetCollected(library.SaveCollection(name), ids, true));
        }));
        menu.Items.Add(collect);
        if (_place.Collection is { IsSmart: false } here)
            menu.Items.Add(Item("MenuUncollect", () => Change(() => library.SetCollected(here.Id, ids, false))));

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("MenuRenameByPattern", () => RenameByPattern(chosen)));
        if (renames.Count > 0) menu.Items.Add(Item("MenuUndoRename", UndoRename));
        if (one is { Missing: true }) menu.Items.Add(Item("MenuLocate", () => Locate(one)));
        menu.Items.Add(Item("MenuRemoveFromLibrary", () => AskRemove(chosen)));

        if (args.TryGetPosition(container, out var at)) menu.ShowAt(container, at);
        else menu.ShowAt(container);
    }

    private static void ShowInFolder(string path)
    {
        if (File.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));
    }

    private async void AskRemove(IReadOnlyList<LibraryItem> items)
    {
        var text = new TextBlock { Text = string.Format(Strings.Get("RemoveFromLibraryText"), items.Count), TextWrapping = TextWrapping.Wrap };
        if (await AskAsync("RemoveFromLibraryTitle", text, "MenuRemoveFromLibrary") && Program.Library is { } library)
            Change(() => library.Remove(items.Select(i => i.Id)));
    }

    private async void Locate(LibraryItem item)
    {
        var path = await PickAsync(XamlRoot, async window =>
        {
            var picker = new FileOpenPicker(window);
            picker.FileTypeFilter.Add(".pdf");
            return (await picker.PickSingleFileAsync())?.Path;
        });
        if (path is null || Program.Library is not { } library) return;
        Repathing?.Invoke();
        Change(() => library.Relink(item.Id, path));
        Repathed?.Invoke();
        Program.Indexer?.Wake();
    }

    private async void OnSaveSearch(object sender, RoutedEventArgs e)
    {
        var query = CurrentQuery();
        var name = await AskNameAsync("SaveSearchTitle", "CollectionNameBox", SearchBox.Text.Trim());
        if (name is null || Program.Library is not { } library) return;
        SearchBox.Text = "";
        Change(() => library.SaveCollection(name, query));
    }

    // ---- renaming ----

    private async void RenameByPattern(IReadOnlyList<LibraryItem> items)
    {
        if (Program.Library is not { } library) return;
        // A file in a tab is left alone: the tab would lose it.
        var usable = items.Where(i => !i.Missing && !IsOpen(i.Path) && File.Exists(i.Path)).ToArray();
        var parts = usable.Select(i => new NameParts(i.Path, i.Title, i.Author, i.Subject, i.Year, i.PageCount)).ToArray();

        var pattern = new TextBox { Text = DefaultPattern, Header = Strings.Get("PatternBox") };
        var help = new TextBlock { Text = Strings.Get("PatternHelp"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75 };
        var where = new TextBlock { Text = Strings.Get("RenameInPlace"), TextWrapping = TextWrapping.Wrap };
        var choose = new Button { Content = Strings.Get("RenameChooseFolder") };
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsTextSelectionEnabled = true };
        AutomationProperties.SetName(preview, Strings.Get("RenamePreview"));
        var panel = new StackPanel { Spacing = 8, Width = 440 };
        foreach (var element in new FrameworkElement[] { pattern, help, where, choose,
            new ScrollViewer { Content = preview, Height = 200 } }) panel.Children.Add(element);
        if (usable.Length < items.Count)
            panel.Children.Add(new TextBlock { Text = string.Format(Strings.Get("RenameLeftOut"), items.Count - usable.Length), TextWrapping = TextWrapping.Wrap });

        string? folder = null;
        IReadOnlyList<Rename> plan = [];
        void Preview()
        {
            plan = RenamePattern.Plan(pattern.Text, parts, File.Exists, folder).Where(r => r.From != r.To).ToArray();
            preview.Text = plan.Count == 0 ? Strings.Get("RenameNothing") : string.Join("\n\n", plan.Take(100).Select(r =>
                $"{Path.GetFileName(r.From)}\n→ {Path.GetRelativePath(folder ?? Path.GetDirectoryName(r.From)!, r.To)}"));
        }
        pattern.TextChanged += (_, _) => Preview();
        choose.Click += async (_, _) =>
        {
            folder = await PickAsync(XamlRoot, async window => (await new FolderPicker(window).PickSingleFolderAsync())?.Path) ?? folder;
            if (folder is not null) where.Text = string.Format(Strings.Get("RenameInto"), folder);
            Preview();
        };
        Preview();

        if (!await AskAsync("RenameTitle", panel, "RenameConfirm") || plan.Count == 0) return;
        Repathing?.Invoke();
        int done = 0;
        Change(() => done = Renamer.Apply(library, plan).Count);
        Repathed?.Invoke();
        Tell(done == plan.Count ? "Renamed" : "RenamedSome", done == plan.Count ? InfoBarSeverity.Success : InfoBarSeverity.Warning, done, plan.Count);
        UndoRenameButton.Visibility = done > 0 ? Visibility.Visible : Visibility.Collapsed;
        Program.Indexer?.Wake();
    }

    private void OnUndoRename(object sender, RoutedEventArgs e) => UndoRename();

    /// <summary>Puts back the names of the last renaming.</summary>
    internal void UndoRename()
    {
        if (Program.Library is not { } library) return;
        Repathing?.Invoke();
        int asked = 0, done = 0;
        Change(() => (asked, done) = (library.LastRenames().Count, Renamer.Undo(library).Count));
        Repathed?.Invoke();
        if (asked == 0) return;
        Tell(done == asked ? "RenameUndone" : "RenameUndoneSome", done == asked ? InfoBarSeverity.Success : InfoBarSeverity.Warning, done, asked);
        UndoRenameButton.Visibility = Visibility.Collapsed;
        Program.Indexer?.Wake();
    }

    // ---- asking and telling ----

    private void Tell(string message, InfoBarSeverity severity, params object[] values)
    {
        UndoRenameButton.Visibility = Visibility.Collapsed;
        Notice.Severity = severity;
        Notice.Message = string.Format(Strings.Get(message), values);
        Notice.IsOpen = true;
    }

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
        catch (COMException)
        {
            return false; // another dialog is already open
        }
        finally
        {
            _asking = false;
        }
    }

    private async Task<string?> AskNameAsync(string title, string label, string value = "")
    {
        var box = new TextBox { Text = value };
        AutomationProperties.SetName(box, Strings.Get(label));
        box.PlaceholderText = Strings.Get(label);
        box.Loaded += (_, _) => box.SelectAll();
        return await AskAsync(title, box, "Apply") && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }
}
