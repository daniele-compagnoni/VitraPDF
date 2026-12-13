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
    private readonly SettingsStore _store;
    private readonly OpenDocuments _documents = new();
    private readonly Dictionary<string, ReaderView> _readers = [];
    private readonly HomeView _home;
    private readonly SettingsView _settingsView;
    private readonly PlaceholderView _library, _desk;
    private AppSettings _settings;
    private bool _errorShown;

    public MainWindow(SettingsStore store, AppSettings settings)
    {
        _store = store;
        _settings = settings;
        InitializeComponent();

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1200 * scale), (int)(800 * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(560 * scale);
            presenter.PreferredMinimumHeight = (int)(400 * scale);
        }

        _home = new HomeView();
        _home.OpenRequested += (_, _) => PickFiles();
        _settingsView = new SettingsView(settings);
        _settingsView.Changed += OnSettingsChanged;
        _settingsView.OpenLogsRequested += (_, _) => OpenFolder(Program.LogFolder);
        _library = new PlaceholderView("LibraryEmpty");
        _desk = new PlaceholderView("DeskEmpty");

        ApplyTheme(settings.Theme);
        ShowSpace("home");
        CrashNotice.IsOpen = CrashMarker.Take();
        Root.Loaded += OnLoaded;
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
    internal void OpenFromOutside(string[] files)
    {
        Open(files);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void Open(IEnumerable<string> files)
    {
        TabViewItem? last = null;
        foreach (var file in files)
        {
            var (index, added) = _documents.Open(file);
            if (added)
            {
                var path = _documents.Paths[index];
                var tab = new TabViewItem
                {
                    Header = Path.GetFileName(path),
                    IconSource = new SymbolIconSource { Symbol = Symbol.Document },
                    Tag = path,
                };
                ToolTipService.SetToolTip(tab, path);
                Tabs.TabItems.Insert(index, tab);
                Log.Information("Opened a document; {Count} tabs", _documents.Paths.Count);
            }
            last = (TabViewItem)Tabs.TabItems[index];
        }
        if (last is null) return;
        Tabs.SelectedItem = last;
        ShowDocument((string)last.Tag);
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
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Strings.Get("DropCaption");
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        Open(LaunchArguments.PdfFiles(items.Select(i => i.Path), Environment.CurrentDirectory));
    }

    // ---- tabs and rail ----

    private void ShowDocument(string path)
    {
        if (!_readers.TryGetValue(path, out var reader)) _readers.Add(path, reader = new ReaderView(path));
        Page.Content = reader;
        Rail.SelectedItem = null;
        Title = $"{Path.GetFileName(path)} – VitraPDF";
    }

    private void ShowSpace(string name)
    {
        Tabs.SelectedItem = null;
        Page.Content = name switch
        {
            "library" => _library,
            "desk" => _desk,
            "settings" => _settingsView,
            _ => _home,
        };
        Rail.SelectedItem = name == "settings" ? Rail.SettingsItem : Rail.MenuItems.OfType<NavigationViewItem>().First(i => (string)i.Tag == name);
        Title = "VitraPDF";
    }

    private void OnRailInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args) =>
        ShowSpace(args.IsSettingsInvoked ? "settings" : (string)args.InvokedItemContainer.Tag);

    private void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem is TabViewItem tab) ShowDocument((string)tab.Tag);
    }

    private void OnAddTab(TabView sender, object args) => PickFiles();

    private void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args) => CloseTab(Tabs.TabItems.IndexOf(args.Tab));

    private void CloseTab(int index)
    {
        if (index < 0) return;
        bool wasSelected = Tabs.SelectedIndex == index;
        if (_readers.Remove((string)((TabViewItem)Tabs.TabItems[index]).Tag, out var reader)) reader.Dispose();
        _documents.Close(index);
        Tabs.TabItems.RemoveAt(index);
        if (Tabs.TabItems.Count == 0) ShowSpace("home");
        else if (wasSelected) Tabs.SelectedIndex = Math.Min(index, Tabs.TabItems.Count - 1);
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
        bool accentChanged = settings.UseWindowsAccent != _settings.UseWindowsAccent;
        _settings = settings;
        try
        {
            _store.Save(settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning(error, "Settings could not be saved");
            Notice.Message = Strings.Get("SettingsNotSaved");
            Notice.IsOpen = true;
        }

        if (accentChanged)
        {
            ((App)Application.Current).ApplyAccent(settings.UseWindowsAccent);
            // Controls re-read the accent when the theme changes, so change it and back.
            Root.RequestedTheme = Root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        }
        ApplyTheme(settings.Theme);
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
