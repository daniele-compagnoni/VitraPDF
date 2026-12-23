using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.App.Reader;
using VitraPdf.App.Views;
using VitraPdf.Core;
using Windows.ApplicationModel.DataTransfer;

namespace VitraPdf.App;

public sealed partial class MainWindow : Window
{
    private readonly OpenDocuments _documents = new();
    private readonly Dictionary<string, ReaderView> _readers = [];
    private readonly HomeView _home;
    private readonly SettingsView _settingsView;
    private readonly LibraryView _library;
    private readonly DeskView _desk;
    private bool _errorShown, _restoring;
    private AppWindowPresenter? _windowed; // what to go back to from full screen

    public MainWindow(bool hasFiles)
    {
        InitializeComponent();
        NoticeLife.Attach(Notice);

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        var icon = Path.Combine(AppContext.BaseDirectory, "VitraPDF.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1200 * scale), (int)(800 * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(560 * scale);
            presenter.PreferredMinimumHeight = (int)(400 * scale);
        }

        _home = new HomeView();
        _home.OpenRequested += (_, _) => PickFiles();
        _home.FileRequested += path => Open([path]);
        ConnectGuide();
        _settingsView = new SettingsView();
        _settingsView.Changed += OnSettingsChanged;
        _settingsView.ClearHistoryRequested += (_, _) => ClearHistory();
        _settingsView.OpenLogsRequested += (_, _) => OpenFolder(Program.LogFolder);
        _library = CreateLibrary();
        Overlay.Children.Add(_palette);
        _settingsView.AddFolderRequested += (_, _) => _library.AddFolder(Root.XamlRoot);
        _desk = new DeskView();
        _desk.OpenRequested += OpenAt;

        ApplyTheme(Program.Settings.Theme);
        ShowSpace("home");
        RestoreSession(hasFiles);
        CrashNotice.IsOpen = CrashMarker.Take();
        Root.Loaded += OnLoaded;
        Closed += OnClosed;
        AppWindow.Closing += OnClosing;
    }

    // ---- unsaved changes ----

    private bool _closeAnyway, _asking;

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        foreach (var reader in _readers.Values) reader.TakeTyping();
        if (_closeAnyway || !_readers.Values.Any(r => r.HasUnsavedChanges)) return;
        args.Cancel = true;
        if (_asking) return;
        foreach (var reader in _readers.Values.Where(r => r.HasUnsavedChanges).ToArray())
        {
            var tab = TabOf(reader.FilePath);
            if (tab is not null) Tabs.SelectedItem = tab;
            if (!await MayDiscardAsync(reader)) return;
        }
        _closeAnyway = true;
        Close();
    }

    /// <summary>Asks what to do with unsaved changes.</summary>
    /// <returns>False to keep the document open.</returns>
    private async Task<bool> MayDiscardAsync(ReaderView reader)
    {
        if (_asking) return false;
        _asking = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme,
                Title = Strings.Get("UnsavedTitle"),
                Content = new TextBlock { Text = string.Format(Strings.Get("UnsavedText"), Path.GetFileName(reader.FilePath)), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = Strings.Get("Save"),
                SecondaryButtonText = Strings.Get("DontSave"),
                CloseButtonText = Strings.Get("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            return await dialog.ShowAsync() switch
            {
                ContentDialogResult.Primary => await reader.SaveAsync(),
                ContentDialogResult.Secondary => true,
                _ => false,
            };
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

    private TabViewItem? TabOf(string path) => Tabs.TabItems.Cast<TabViewItem>().FirstOrDefault(t => (string)t.Tag == path);

    private void OnDirtyChanged(ReaderView reader)
    {
        if (TabOf(reader.FilePath) is { } tab)
            tab.Header = (reader.HasUnsavedChanges ? "\u25CF " : "") + Path.GetFileName(reader.FilePath);
    }

    private void OnRenamed(ReaderView reader, string from)
    {
        if (TabOf(from) is not { } tab) return;
        int index = Tabs.TabItems.IndexOf(tab);
        _documents.Rename(index, reader.FilePath);
        _readers.Remove(from);
        _readers[reader.FilePath] = reader;
        tab.Tag = reader.FilePath;
        tab.Header = Path.GetFileName(reader.FilePath);
        ToolTipService.SetToolTip(tab, reader.FilePath);
        if (Tabs.SelectedItem == (object)tab) Title = $"{Path.GetFileName(reader.FilePath)} \u2013 VitraPDF";
        SaveSession();
    }

    // ---- the session ----

    /// <summary>Brings back last time's tabs. A tab's document is read only when it is first shown.</summary>
    private void RestoreSession(bool hasFiles)
    {
        if (!Program.Settings.RestoreSession || Program.Library is not { } library) return;
        TabViewItem? front = null;
        _restoring = true;
        try
        {
            var (paths, active) = library.Session();
            for (int i = 0; i < paths.Count; i++)
            {
                if (!File.Exists(paths[i])) continue;
                var tab = AddTab(paths[i]);
                if (i == active) front = tab;
            }
        }
        catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning("The last tabs could not be read: {Error}", error.GetType().Name);
        }
        finally
        {
            _restoring = false;
        }

        // Files given on the command line come to the front instead.
        if (front is null || hasFiles) return;
        Tabs.SelectedItem = front;
        ShowDocument((string)front.Tag);
    }

    private void SaveSession()
    {
        if (_restoring || Program.Library is not { } library) return;
        bool keep = Program.Settings.RestoreSession;
        try
        {
            library.SaveSession(keep ? _documents.Paths : [], keep ? Tabs.SelectedIndex : -1);
        }
        catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning("The tabs could not be remembered: {Error}", error.GetType().Name);
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        foreach (var reader in _readers.Values) reader.SaveState();
        _desk.SaveNow();
        SaveSession();
        foreach (var reader in _readers.Values) reader.Dispose(); // removes the private copies
        RecentOnTaskbar.Refresh();
    }

    private void ClearHistory()
    {
        try
        {
            Program.Library?.ClearHistory();
            foreach (var reader in _readers.Values) reader.RecordAgain();
            SaveSession(); // the tabs open now are not history
            _home.Forget();
            RecentOnTaskbar.Refresh();
        }
        catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning("The history could not be cleared: {Error}", error.GetType().Name);
            Tell("HistoryNotCleared");
        }
    }

    private void Tell(string message)
    {
        Notice.Message = Strings.Get(message);
        Notice.IsOpen = true;
    }

    // ---- full screen ----

    private void ToggleFullScreen()
    {
        if (_windowed is null)
        {
            if (Page.Content is not ReaderView) return;
            _windowed = AppWindow.Presenter;
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else
        {
            AppWindow.SetPresenter(_windowed);
            _windowed = null;
        }

        bool immersive = _windowed is not null;
        TitleRow.Height = new GridLength(immersive ? 0 : 48);
        TitleArea.Visibility = Notices.Visibility = immersive ? Visibility.Collapsed : Visibility.Visible;
        Rail.IsPaneVisible = !immersive;
        foreach (var reader in _readers.Values) reader.SetImmersive(immersive);
    }

    private void OnFullScreenKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ToggleFullScreen();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Log.Information("Window shown after {Milliseconds:F0} ms", (DateTime.Now - process.StartTime).TotalMilliseconds);
#if DEBUG
        // Lets the crash screen be tried without breaking anything.
        var test = Environment.GetEnvironmentVariable("VITRAPDF_CRASH_TEST");
        if (test == "event") throw new InvalidOperationException("Crash test: event handler");
        if (test == "async") CrashLater();
        if (test == "queued") ((App)Application.Current).Post(DispatcherQueue, () => throw new InvalidOperationException("Crash test: queued work"));
#endif
    }

#if DEBUG
    private static async void CrashLater()
    {
        await Task.Delay(500);
        throw new InvalidOperationException("Crash test: after await");
    }
#endif

    // ---- opening ----

    /// <summary>Files from the command line, Explorer or a second copy of the app.</summary>
    internal void OpenFromOutside(string[] arguments)
    {
        var request = LaunchRequest.Parse(arguments, Environment.CurrentDirectory);
        if (request.Files.Count == 0 || request.Verb == LaunchVerb.Open) Open(request.Files);
        else
        {
            ShowSpace("desk");
            _desk.Receive(request);
        }
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void Open(IEnumerable<string> files)
    {
        TabViewItem? last = null;
        foreach (var file in files) last = AddTab(file);
        if (last is null) return;
        Tabs.SelectedItem = last;
        ShowDocument((string)last.Tag);
        SaveSession();
    }

    /// <summary>Opens a document from the desk, at one of its pages when given.</summary>
    private void OpenAt(string file, int page)
    {
        Open([file]);
        if (page >= 0 && Page.Content is ReaderView reader) reader.ShowPage(page);
    }

    private void OnTabDragStarting(TabView sender, TabViewTabDragStartingEventArgs args) =>
        args.Data.SetData(DeskView.TabFormat, (string)args.Tab.Tag);

    /// <returns>The file's tab, made if it did not have one.</returns>
    private TabViewItem AddTab(string file)
    {
        var (index, added) = _documents.Open(file);
        if (!added) return (TabViewItem)Tabs.TabItems[index];

        var path = _documents.Paths[index];
        var tab = new TabViewItem
        {
            Header = Path.GetFileName(path),
            IconSource = new SymbolIconSource { Symbol = Symbol.Document },
            Tag = path,
        };
        ToolTipService.SetToolTip(tab, path);
        var toDesk = new MenuFlyoutItem { Text = Strings.Get("TabAddToDesk") };
        toDesk.Click += (_, _) =>
        {
            _desk.Add([(string)tab.Tag]);
            ShowSpace("desk");
        };
        var toLibrary = new MenuFlyoutItem { Text = Strings.Get("TabAddToLibrary") };
        toLibrary.Click += (_, _) => _library.Add([(string)tab.Tag]);
        tab.ContextFlyout = new MenuFlyout { Items = { toDesk, toLibrary } };
        Tabs.TabItems.Insert(index, tab);
        Log.Information("Opened a document; {Count} tabs", _documents.Paths.Count);
        return tab;
    }

    private async void PickFiles() // void, so an error reaches the crash screen
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".pdf");
        var picked = await picker.PickMultipleFilesAsync();
        Open(picked.Select(f => f.Path));
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) && !e.DataView.Contains(DeskView.CardsFormat)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Strings.Get("DropCaption");
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        // Cards from the desk open their own documents, not the copies made for other programs.
        if (e.DataView.Contains(DeskView.CardsFormat))
        {
            if (await e.DataView.GetDataAsync(DeskView.CardsFormat) is string paths) Open(paths.Split('\n').Where(File.Exists).ToArray());
            return;
        }
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        Open(LaunchArguments.PdfFiles(items.Select(i => i.Path), Environment.CurrentDirectory));
    }

    // ---- tabs and rail ----

    private void ShowDocument(string path)
    {
        if (!_readers.TryGetValue(path, out var reader))
        {
            _readers.Add(path, reader = new ReaderView(path, Program.Settings.PageColours));
            reader.ColoursChanged += OnColoursChanged;
            reader.FullScreenRequested += ToggleFullScreen;
            reader.DirtyChanged += OnDirtyChanged;
            reader.Renamed += OnRenamed;
            reader.OpenRequested += made => Open([made]);
            reader.IsOpenElsewhere = other => TabOf(Path.GetFullPath(other)) is not null;
            if (_windowed is not null) reader.SetImmersive(true);
        }
        Page.Content = reader;
        Rail.SelectedItem = null;
        Title = $"{Path.GetFileName(path)} – VitraPDF";
    }

    private void ShowSpace(string name)
    {
        if (_windowed is not null) ToggleFullScreen();
        _palette.Close(restoreFocus: false);
        Tabs.SelectedItem = null;
        Page.Content = name switch
        {
            "library" => _library,
            "desk" => _desk,
            "guide" => _guide,
            "settings" => _settingsView,
            _ => _home,
        };
        Rail.SelectedItem = name == "settings" ? Rail.SettingsItem : Rail.MenuItems.Concat(Rail.FooterMenuItems).OfType<NavigationViewItem>().First(i => (string)i.Tag == name);
        Title = "VitraPDF";
    }

    private void OnRailInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        ShowSpace(args.IsSettingsInvoked ? "settings" : (string)args.InvokedItemContainer.Tag);
        SaveSession();
    }

    private void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_restoring || Tabs.SelectedItem is not TabViewItem tab) return;
        ShowDocument((string)tab.Tag);
        SaveSession();
    }

    private void OnAddTab(TabView sender, object args) => PickFiles();

    private void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args) => CloseTab(Tabs.TabItems.IndexOf(args.Tab));

    private async void CloseTab(int index)
    {
        if (index < 0) return;
        var closing = (TabViewItem)Tabs.TabItems[index];
        if (_readers.TryGetValue((string)closing.Tag, out var typed)) typed.TakeTyping();
        if (_readers.TryGetValue((string)closing.Tag, out var edited) && edited.HasUnsavedChanges)
        {
            Tabs.SelectedItem = closing;
            if (!await MayDiscardAsync(edited)) return;
            index = Tabs.TabItems.IndexOf(closing);
            if (index < 0) return;
        }
        bool wasSelected = Tabs.SelectedIndex == index;
        if (_readers.Remove((string)((TabViewItem)Tabs.TabItems[index]).Tag, out var reader)) reader.Dispose();
        _documents.Close(index);
        Tabs.TabItems.RemoveAt(index);
        if (Tabs.TabItems.Count == 0) ShowSpace("home");
        else if (wasSelected) Tabs.SelectedIndex = Math.Min(index, Tabs.TabItems.Count - 1);
        SaveSession();
    }

    /// <summary>Keeps the document list in the same order as the tabs after a drag.</summary>
    private void OnTabsChanged(TabView sender, Windows.Foundation.Collections.IVectorChangedEventArgs args)
    {
        if (Tabs.TabItems.Count != _documents.Paths.Count) return; // mid-move
        for (int i = 0; i < Tabs.TabItems.Count; i++)
        {
            var path = (string)((TabViewItem)Tabs.TabItems[i]).Tag;
            int current = _documents.Paths.ToList().IndexOf(path);
            if (current != i && current >= 0) _documents.Move(current, i);
        }
        SaveSession();
    }

    private void StepTab(int step)
    {
        int count = Tabs.TabItems.Count;
        if (count > 0) Tabs.SelectedIndex = Tabs.SelectedIndex < 0 ? 0 : (Tabs.SelectedIndex + step + count) % count;
    }

    private void OnOpenKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        PickFiles();
    }

    private void OnCloseKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CloseTab(Tabs.SelectedIndex);
    }

    private void OnNextTabKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        StepTab(1);
    }

    private void OnPreviousTabKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        StepTab(-1);
    }

    // ---- settings and theme ----

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        bool accentChanged = settings.UseWindowsAccent != Program.Settings.UseWindowsAccent;
        bool sessionChanged = settings.RestoreSession != Program.Settings.RestoreSession;
        Save(settings);

        if (accentChanged)
        {
            ((App)Application.Current).ApplyAccent(settings.UseWindowsAccent);
            // Controls re-read the accent when the theme changes, so change it and back.
            Root.RequestedTheme = Root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        }
        ApplyTheme(settings.Theme);
        if (sessionChanged) SaveSession();
        RecentOnTaskbar.Refresh();
    }

    private void OnColoursChanged(PageColours colours)
    {
        Save(Program.Settings with { PageColours = colours });
        foreach (var reader in _readers.Values) reader.SetColours(colours);
    }

    private void Save(AppSettings settings)
    {
        Program.Settings = settings;
        try
        {
            Program.SettingsFile.Save(settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning(error, "Settings could not be saved");
            Tell("SettingsNotSaved");
        }
    }

    private void ApplyTheme(ThemeChoice theme)
    {
        Root.RequestedTheme = theme switch
        {
            ThemeChoice.Light => ElementTheme.Light,
            ThemeChoice.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            ThemeChoice.Light => TitleBarTheme.Light,
            ThemeChoice.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
    }

    // ---- errors and folders ----

    /// <summary>The friendly crash screen.</summary>
    /// <returns>False when there is no window to show it on.</returns>
    internal bool ShowError()
    {
        if (Root.XamlRoot is null) return false;
        if (_errorShown) return true;
        _errorShown = true;

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.ActualTheme,
            Title = Strings.Get("ErrorTitle"),
            Content = new TextBlock { Text = Strings.Get("ErrorText"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Get("ErrorContinue"),
            SecondaryButtonText = Strings.Get("ErrorOpenLogs"),
            CloseButtonText = Strings.Get("ErrorClose"),
            DefaultButton = ContentDialogButton.Primary,
        };
        _ = ShowAsync();
        return true;

        async Task ShowAsync()
        {
            var choice = await dialog.ShowAsync();
            _errorShown = false;
            if (choice == ContentDialogResult.Secondary) OpenFolder(Program.LogFolder);
            else if (choice == ContentDialogResult.None) Close();
        }
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e) => OpenFolder(Program.LogFolder);

    private static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
    }

    [LibraryImport("user32")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
