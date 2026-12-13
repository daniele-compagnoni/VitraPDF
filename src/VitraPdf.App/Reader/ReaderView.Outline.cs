using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VitraPdf.Core;
using Windows.System;

namespace VitraPdf.App.Reader;

/// <summary>Changing the outline, from the side panel.</summary>
public sealed partial class ReaderView
{
    private int _outlineAt = -1; // the entry last used, among those listed
    private readonly List<int> _listed = []; // which entry each row of the list is

    /// <summary>The outline as it will be saved. Until it is edited, that is the file's own.</summary>
    private IReadOnlyList<OutlineItem> OutlineModel()
    {
        var edited = _session?.History.Current.Outline;
        var items = edited ?? (_outline ?? []).Select((e, i) => new OutlineItem(e.Title, e.Depth, e.Page < 0 ? -1 : 0, e.Page, i)).ToArray();
        return OutlineEdit.Prune(items, _slots);
    }

    private async Task ReviseOutlineAsync(Func<IReadOnlyList<OutlineItem>, IReadOnlyList<OutlineItem>> change)
    {
        if (_outline is null || !await MayEditAsync(DocumentRights.Modify)) return;
        var now = OutlineModel();
        var next = change(now);
        if (ReferenceEquals(next, now) || next.SequenceEqual(now)) return;
        if (!_session!.History.Do(_session.History.Current with { Outline = next })) return;
        ShowEditState();
        if (PanelTabs.SelectedItem == OutlineTab) ListOutline();
    }

    /// <summary>Opens whatever an entry is under, so that it can be seen.</summary>
    private void Reveal(IReadOnlyList<OutlineItem> items, int at)
    {
        int depth = items[at].Depth;
        for (int i = at - 1; i >= 0 && depth > 0; i--)
        {
            if (items[i].Depth >= depth) continue;
            _openEntries.Add(i);
            depth = items[i].Depth;
        }
    }

    private async void OnAddOutlineEntry(object sender, RoutedEventArgs e)
    {
        int after = _outlineAt >= 0 && _outlineAt < _listed.Count ? _listed[_outlineAt] : -1;
        if (_pages.Count == 0 || !await MayEditAsync(DocumentRights.Modify)) return;
        var slot = _slots[_current];
        var title = await AskTextAsync("AddEntryTitle", string.Format(Strings.Get("PageName"), _current + 1));
        if (title is null) return;
        await ReviseOutlineAsync(items =>
        {
            var next = OutlineEdit.Add(items, after, new OutlineItem(title, 0, slot.Source, slot.Page));
            Reveal(next, after < 0 || after >= items.Count ? next.Count - 1 : OutlineEdit.End(items, after));
            return next;
        });
    }

    private async Task<string?> AskTextAsync(string heading, string value)
    {
        var box = new TextBox { Text = value };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, Strings.Get("EntryTitle"));
        box.Loaded += (_, _) => box.SelectAll();
        return await AskAsync(heading, box, "Apply") && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }

    private async void RenameEntry(int at)
    {
        var items = OutlineModel();
        if (at >= items.Count || !await MayEditAsync(DocumentRights.Modify)) return;
        var title = await AskTextAsync("RenameEntryTitle", items[at].Title);
        if (title is not null) await ReviseOutlineAsync(all => at < all.Count ? OutlineEdit.Rename(all, at, title) : all);
    }

    private void DeleteEntry(int at) => _ = ReviseOutlineAsync(all => at < all.Count ? OutlineEdit.Delete(all, at) : all);

    private void MoveEntry(int at, int step) => _ = ReviseOutlineAsync(all => at < all.Count ? OutlineEdit.Move(all, at, step) : all);

    private void NestEntry(int at, int step) => _ = ReviseOutlineAsync(all =>
    {
        if (at >= all.Count) return all;
        var next = OutlineEdit.Nest(all, at, step);
        if (!ReferenceEquals(next, all)) Reveal(next, at);
        return next;
    });

    private void PointEntryHere(int at) => _ = ReviseOutlineAsync(all =>
    {
        if (at >= all.Count || _current >= _slots.Count) return all;
        var slot = _slots[_current];
        return all.Select((item, i) => i == at ? item with { Source = slot.Source, Page = slot.Page } : item).ToArray();
    });

    private MenuFlyout OutlineMenu(int at)
    {
        _listed.Add(at);
        var menu = new MenuFlyout();
        void Add(string name, Action action)
        {
            var item = new MenuFlyoutItem { Text = Strings.Get(name) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("EntryRename", () => RenameEntry(at));
        Add("EntryHere", () => PointEntryHere(at));
        Add("EntryUp", () => MoveEntry(at, -1));
        Add("EntryDown", () => MoveEntry(at, 1));
        Add("EntryIn", () => NestEntry(at, 1));
        Add("EntryOut", () => NestEntry(at, -1));
        Add("EntryDelete", () => DeleteEntry(at));
        return menu;
    }

    /// <summary>F2 renames, Delete removes, Alt with the arrows moves and nests.</summary>
    private void OnOutlineKey(object sender, KeyRoutedEventArgs e)
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot) as ListViewItem;
        int row = focused is null ? -1 : OutlineList.IndexFromContainer(focused);
        if (row < 0 || row >= _listed.Count) return;
        int at = _listed[row];
        bool alt = Held(VirtualKey.Menu);
        switch (e.Key)
        {
            case VirtualKey.F2: RenameEntry(at); break;
            case VirtualKey.Delete: DeleteEntry(at); break;
            case VirtualKey.Up when alt: MoveEntry(at, -1); break;
            case VirtualKey.Down when alt: MoveEntry(at, 1); break;
            case VirtualKey.Right when alt: NestEntry(at, 1); break;
            case VirtualKey.Left when alt: NestEntry(at, -1); break;
            default: return;
        }
        e.Handled = true;
    }
}
