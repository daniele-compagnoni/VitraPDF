using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Desk;
using VitraPdf.Qpdf;
using VitraPdf.RenderHost;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace VitraPdf.App.Views;

// What can be done with cards: opening, the menu, and dragging in and out.
public sealed partial class DeskView
{
    /// <summary>A tab being dragged: the path of its document.</summary>
    internal const string TabFormat = "VitraPdfTab";

    /// <summary>Cards being dragged: the paths of their documents, a line each.</summary>
    internal const string CardsFormat = "VitraPdfDesk";

    private DeskCardView? _draggedOut;

    private IEnumerable<DeskCard> Chosen => _history.Current.Cards.Where(c => Surface.Selection.Contains(c.Id));

    private void Open(int id)
    {
        var card = _history.Current.Cards.FirstOrDefault(c => c.Id == id);
        if (card is null) return;
        if (card.IsStack) Change(state => state.Unstack([id]));
        else if (!File.Exists(card.Items[0].Path)) Tell(InfoBarSeverity.Warning, "FileMissing");
        else OpenRequested?.Invoke(card.Items[0].Path, card.Items[0].Page);
    }

    private void ShowMenu(Point at)
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string name, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = Strings.Get(name), IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }

        var chosen = Chosen.ToArray();
        if (chosen.Length == 0)
        {
            menu.Items.Add(Item("MenuAddFiles", () => OnAddFiles(this, new RoutedEventArgs())));
            menu.Items.Add(Item("MenuSelectAll", () => Surface.Select(_history.Current.Cards.Select(c => c.Id)), _history.Current.Cards.Count > 0));
            menu.Items.Add(Item("MenuFitAll", Surface.FitAll));
        }
        else
        {
            var one = chosen.Length == 1 ? chosen[0] : null;
            if (one is { IsStack: false })
            {
                menu.Items.Add(Item("MenuOpen", () => Open(one.Id)));
                if (one.Items[0].Page < 0) menu.Items.Add(Item("MenuSpread", () => Spread(one)));
                menu.Items.Add(Item("MenuShowInFolder", () => ShowInFolder(one.Items[0].Path)));
            }
            if (chosen.Length > 1) menu.Items.Add(Item("MenuStack", Stack));
            if (chosen.Any(c => c.IsStack)) menu.Items.Add(Item("MenuUnstack", Unstack));
            if (one is { IsStack: true }) menu.Items.Add(Item("MenuRenameStack", () => RenameStack(one)));
            if (chosen.Length > 1)
            {
                var align = new MenuFlyoutSubItem { Text = Strings.Get("MenuAlign") };
                foreach (var edge in Enum.GetValues<DeskEdge>())
                    align.Items.Add(Item("Align" + edge, () => Change(state => state.Align(Surface.Selection, edge))));
                menu.Items.Add(align);
                menu.Items.Add(Item("MenuArrange", () => Change(state => state.Arrange(Surface.Selection, Columns))));
            }
            if (chosen.SelectMany(c => c.Items).Any(i => IsResult(i.Path))) menu.Items.Add(Item("MenuSaveResult", SaveChosen));
            menu.Items.Add(MoveToMenu(chosen.Select(c => c.Id).ToArray()));
            menu.Items.Add(Item("MenuCopyFiles", CopyFiles));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item("MenuRemove", RemoveChosen));
        }
        menu.ShowAt(Surface, at);
    }

    private void Spread(DeskCard card)
    {
        if (!_facts.TryGetValue(card.Items[0].Path, out var facts) || facts.Status != OpenStatus.Ok || facts.Missing)
            Tell(InfoBarSeverity.Warning, "CannotSpread");
        else if (facts.Pages.Count > DeskState.MostSpread)
            Tell(InfoBarSeverity.Warning, "TooManyToSpread", DeskState.MostSpread);
        else Change(state => state.Spread(card.Id, facts.Pages.Count));
    }

    private async void RenameStack(DeskCard card)
    {
        var name = await AskNameAsync("RenameStackTitle", card.Name);
        if (name is not null) Change(state => state.Rename(card.Id, name));
    }

    private static void ShowInFolder(string path)
    {
        if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));
    }

    // ---- giving files to other programs ----

    /// <summary>The files the cards stand for. A page card becomes a one-page document.</summary>
    private static async Task<List<IStorageItem>> FilesAsync(IReadOnlyList<DeskItem> items)
    {
        var files = new List<IStorageItem>();
        var made = Path.Combine(Program.WorkFolder, "desk", Guid.NewGuid().ToString("N"));
        foreach (var item in items.Distinct())
        {
            if (!File.Exists(item.Path)) continue;
            var path = item.Path;
            if (item.Page >= 0)
            {
                Directory.CreateDirectory(made);
                path = Path.Combine(made, $"{Path.GetFileNameWithoutExtension(item.Path)} - {string.Format(Strings.Get("PageName"), item.Page + 1)}.pdf");
                var job = new EditJob(item.Path, null, [], [new PageSlot(0, item.Page)], path);
                if (await Program.Editor(job, CancellationToken.None) != EditStatus.Ok) continue;
            }
            files.Add(await StorageFile.GetFileFromPathAsync(path));
        }
        return files;
    }

    private async void CopyFiles()
    {
        var items = Chosen.SelectMany(c => c.Items).ToArray();
        if (items.Length == 0) return;
        try
        {
            var files = await FilesAsync(items);
            if (files.Count == 0)
            {
                Tell(InfoBarSeverity.Warning, "NothingToGive");
                return;
            }
            var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            data.SetStorageItems(files, readOnly: false);
            Clipboard.SetContent(data);
            Tell(InfoBarSeverity.Success, "FilesCopied", files.Count);
        }
        catch (Exception error)
        {
            Log.Warning("Files could not be copied: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Warning, "NothingToGive");
        }
    }

    private async void DragOut(DeskCardView card, PointerPoint pointer)
    {
        var items = Chosen.SelectMany(c => c.Items).ToArray();
        if (items.Length == 0) return;

        async void Starting(UIElement sender, DragStartingEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var files = await FilesAsync(items);
                args.Data.SetData(CardsFormat, string.Join('\n', items.Select(i => i.Path).Distinct()));
                if (files.Count > 0) args.Data.SetStorageItems(files, readOnly: false);
                args.Data.RequestedOperation = DataPackageOperation.Copy;
                args.AllowedOperations = DataPackageOperation.Copy;
            }
            catch (Exception error)
            {
                Log.Warning("A drag could not be started: {Error}", error.GetType().Name);
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        }

        _draggedOut = card;
        card.DragStarting += Starting;
        try
        {
            card.CanDrag = true;
            await card.StartDragAsync(pointer);
        }
        catch (Exception error)
        {
            Log.Warning("A drag did not work: {Error}", error.GetType().Name);
        }
        finally
        {
            card.DragStarting -= Starting;
            card.CanDrag = false;
            _draggedOut = null;
        }
    }

    // ---- taking files in ----

    private void OnSurfaceDragOver(object sender, DragEventArgs e)
    {
        bool back = _draggedOut is not null && e.DataView.Contains(CardsFormat);
        if (!back && !e.DataView.Contains(TabFormat) && !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = e.AllowedOperations.HasFlag(DataPackageOperation.Copy) ? DataPackageOperation.Copy : DataPackageOperation.Move;
        var under = Surface.ToDesk(e.GetPosition(Surface));
        Surface.LightUnder(under);
        e.DragUIOverride.Caption = Surface.ZoneAt(under)?.DropText ?? Strings.Get(back ? "DropMoveHere" : "DropAddToDesk");
        e.Handled = true; // the window would open the files in tabs
    }

    private void OnSurfaceDragLeave(object sender, DragEventArgs e) => Surface.LightUnder(null);

    private async void OnSurfaceDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var at = Surface.ToDesk(e.GetPosition(Surface));
        var into = Surface.ZoneAt(at)?.Kind;
        Surface.LightUnder(null);
        if (_draggedOut is { } card && e.DataView.Contains(CardsFormat))
        {
            double dx = at.X - card.X - DeskState.CardWidth / 2, dy = at.Y - card.Y - DeskState.CardHeight / 2;
            Change(state => state.Move(Surface.Selection, dx, dy));
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            string[] files;
            if (e.DataView.Contains(TabFormat)) files = await e.DataView.GetDataAsync(TabFormat) is string tab ? [tab] : [];
            else if (e.DataView.Contains(StandardDataFormats.StorageItems))
                files = LaunchArguments.PdfFiles((await e.DataView.GetStorageItemsAsync()).Select(i => i.Path), Environment.CurrentDirectory);
            else return;
            Add(files, new Point(at.X - DeskState.CardWidth / 2, at.Y - DeskState.CardHeight / 2), into);
        }
        catch (Exception error)
        {
            Log.Warning("Dropped files could not be added: {Error}", error.GetType().Name);
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ---- measuring ----

    /// <summary>Fills the desk with 200 cards and drags them all; for the phase's speed check.</summary>
    private async Task BenchmarkAsync(string report)
    {
        if (_history.Current.Cards is not [var first, ..]) return;
        var item = first.Items[0];
        foreach (var kind in _history.Current.Zones.Select(z => z.Kind).ToArray()) Change(state => state.HideZone(kind), deliver: false);
        int pages = _facts.TryGetValue(item.Path, out var facts) ? Math.Max(facts.Pages.Count, 1) : 1;
        var items = Enumerable.Range(0, 200).Select(i => item with { Page = i % pages }).ToArray();

        using var process = Process.GetCurrentProcess();
        var clock = Stopwatch.StartNew();
        Change(_ => DeskState.Empty.Add(items, 0, 0, columns: 20));
        Surface.UpdateLayout();
        double placed = clock.Elapsed.TotalSeconds;
        while (_refreshing) await Task.Delay(100);
        double drawn = clock.Elapsed.TotalSeconds;
        Surface.FitAll();
        await Task.Delay(1000);
        double rate = await Surface.MeasureDragAsync(TimeSpan.FromSeconds(5));
        process.Refresh();
        await File.WriteAllTextAsync(report, FormattableString.Invariant(
            $"cards {_history.Current.Cards.Count}\nplaced_s {placed:F2}\ndrawn_s {drawn:F2}\ndrag_fps {rate:F0}\nprivate_mb {process.PrivateMemorySize64 / 1048576}\n"));
    }
}
