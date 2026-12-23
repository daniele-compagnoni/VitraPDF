using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Serilog;
using VitraPdf.App.Reader;
using VitraPdf.App.Views;
using VitraPdf.Core;
using VitraPdf.Library;
using Windows.ApplicationModel.DataTransfer;

namespace VitraPdf.App;

// The library's ties to the rest of the window, and the command palette.
public sealed partial class MainWindow
{
    private const int MostRecent = 50;

    private readonly CommandPalette _palette = new();

    private LibraryView CreateLibrary()
    {
        var library = new LibraryView
        {
            IsOpen = path => _documents.Paths.Contains(path, StringComparer.OrdinalIgnoreCase),
        };
        library.OpenRequested += OpenAt;
        library.DeskRequested += AddToDesk;
        library.Repathing += () => _desk.SaveNow();
        library.Repathed += () => _desk.Reload();
        return library;
    }

    private void AddToDesk(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        _desk.Add(files);
        ShowSpace("desk");
    }

    // ---- dropping on the rail's Desk button ----

    private void OnDeskRailDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(DeskView.CardsFormat) && !e.DataView.Contains(DeskView.TabFormat)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Strings.Get("DropAddToDesk");
        e.Handled = true; // the window would open them in tabs
    }

    private async void OnDeskRailDrop(object sender, DragEventArgs e)
    {
        var format = e.DataView.Contains(DeskView.CardsFormat) ? DeskView.CardsFormat
            : e.DataView.Contains(DeskView.TabFormat) ? DeskView.TabFormat : null;
        if (format is null) return;
        e.Handled = true;
        if (await e.DataView.GetDataAsync(format) is string paths) AddToDesk(paths.Split('\n').Where(File.Exists).ToArray());
    }

    // ---- the command palette ----

    private void OnPaletteKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (_palette.IsOpen) _palette.Close();
        else OpenPalette();
    }

    private void OpenPalette()
    {
        var commands = new List<PaletteEntry>();
        void Add(string name, Action run, string keys = "") => commands.Add(new PaletteEntry(Strings.Get(name), run, keys));

        if (Page.Content is ReaderView reader)
        {
            commands.AddRange(reader.PaletteCommands().Select(c => new PaletteEntry(c.Name, c.Run, c.Keys)));
            var path = _documents.Paths[Tabs.SelectedIndex];
            Add("CmdDocumentToDesk", () => AddToDesk([path]));
            Add("CmdDocumentToLibrary", () => _library.Add([path]));
        }
        Add("CmdOpen", PickFiles, "Ctrl+O");
        Add("CmdHome", () => Visit("home"));
        Add("CmdLibrary", () => Visit("library"));
        Add("CmdDesk", () => Visit("desk"));
        Add("CmdTour", StartTour);
        Add("CmdGuide", () => Visit("guide"), "F1");
        Add("CmdSettings", () => Visit("settings"));
        if (Tabs.SelectedIndex >= 0)
        {
            Add("CmdCloseTab", () => CloseTab(Tabs.SelectedIndex), "Ctrl+W");
            Add("CmdFullScreen", ToggleFullScreen, "F11");
        }
        if (Tabs.TabItems.Count > 1) Add("CmdNextTab", () => StepTab(1), "Ctrl+Tab");
        Add("CmdAddFolder", () => _library.AddFolder(Root.XamlRoot));
        Add("CmdRescan", () => Program.Indexer?.Wake());
        Add("CmdUndoRename", () =>
        {
            Visit("library");
            _library.UndoRename();
        });
        Add("CmdThemeLight", () => _settingsView.ChooseTheme(ThemeChoice.Light));
        Add("CmdThemeDark", () => _settingsView.ChooseTheme(ThemeChoice.Dark));
        Add("CmdThemeSystem", () => _settingsView.ChooseTheme(ThemeChoice.System));

        foreach (var open in _documents.Paths)
        {
            var path = open;
            commands.Add(new PaletteEntry(string.Format(Strings.Get("CmdSwitchTo"), Path.GetFileName(path)), () => OpenAt(path, -1)));
        }

        _palette.Open(commands, Files, typed => new PaletteEntry(string.Format(Strings.Get("CmdSearchLibrary"), typed), () =>
        {
            Visit("library");
            _library.Search(typed);
        }));
    }

    private void Visit(string space)
    {
        ShowSpace(space);
        SaveSession();
    }

    /// <summary>The documents the palette can open by name: those read lately, then the library.</summary>
    private IReadOnlyList<PaletteEntry> Files()
    {
        if (Program.Library is not { } library) return [];
        try
        {
            return library.Recent(MostRecent).Select(d => d.Path)
                .Concat(library.Find(LibraryQuery.All, LibraryOrder.Name).Where(i => !i.Missing)
                    .Select(i => i.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(File.Exists)
                .Select(path => new PaletteEntry(Path.GetFileName(path), () => OpenAt(path, -1), Path.GetDirectoryName(path) ?? ""))
                .ToList();
        }
        catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning("The library could not be read: {Error}", error.GetType().Name);
            return [];
        }
    }
}
