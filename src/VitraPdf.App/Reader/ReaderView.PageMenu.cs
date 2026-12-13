using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace VitraPdf.App.Reader;

/// <summary>The page commands: from the menu, the thumbnails, the keyboard and dragging.</summary>
public sealed partial class ReaderView
{
    private int[] _dragged = [];

    private void OnUndoButton(object sender, RoutedEventArgs e) => Undo();

    private void OnRedoButton(object sender, RoutedEventArgs e) => Redo();

    private void OnSaveButton(object sender, RoutedEventArgs e) => Save();

    private void OnSaveAs(object sender, RoutedEventArgs e) => SaveAs();

    private void OnTurnRight(object sender, RoutedEventArgs e) => RotatePages(1);

    private void OnTurnLeft(object sender, RoutedEventArgs e) => RotatePages(3);

    private void OnTurnAll(object sender, RoutedEventArgs e) => RotateAllPages(1);

    private void OnDuplicate(object sender, RoutedEventArgs e) => DuplicatePages();

    private void OnDelete(object sender, RoutedEventArgs e) => DeletePages();

    private void OnMoveUp(object sender, RoutedEventArgs e) => MovePages(-1);

    private void OnMoveDown(object sender, RoutedEventArgs e) => MovePages(1);

    private void OnInsertFile(object sender, RoutedEventArgs e) => InsertFromFile();

    private void OnInsertBlank(object sender, RoutedEventArgs e) => InsertBlank();

    private void OnExtract(object sender, RoutedEventArgs e) => Extract();

    private void OnThumbnailKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Delete) DeletePages();
        else if (e.Key is VirtualKey.Up or VirtualKey.Down && Held(VirtualKey.Menu)) MovePages(e.Key == VirtualKey.Up ? -1 : 1);
        else return;
        e.Handled = true;
    }

    private void OnThumbnailRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        // A right click on a page that is not chosen chooses it alone.
        if (e.OriginalSource is FrameworkElement source && ItemUnder(e.GetPosition(Thumbs)) is int page && !Thumbs.SelectedItems.Contains(page))
            Select([page]);
        ShowPageMenu(e.GetPosition(Thumbs));
        e.Handled = true;
    }

    /// <summary>The menu key on the keyboard.</summary>
    private void OnThumbnailContext(UIElement sender, ContextRequestedEventArgs args)
    {
        if (args.TryGetPosition(Thumbs, out _)) return; // the pointer is handled above
        ShowPageMenu(new Point(Thumbs.ActualWidth / 2, 40));
        args.Handled = true;
    }

    private void ShowPageMenu(Point at)
    {
        var menu = new MenuFlyout();
        void Add(string name, Action action)
        {
            var item = new MenuFlyoutItem { Text = Strings.Get(name) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("MenuTurnRight", () => RotatePages(1));
        Add("MenuTurnLeft", () => RotatePages(3));
        Add("MenuDuplicate", DuplicatePages);
        Add("MenuDelete", DeletePages);
        Add("MenuInsertFile", InsertFromFile);
        Add("MenuInsertBlank", InsertBlank);
        Add("MenuExtract", Extract);
        menu.ShowAt(Thumbs, at);
    }

    private int? ItemUnder(Point point)
    {
        for (int i = 0; i < Thumbs.Items.Count; i++)
        {
            if (Thumbs.ContainerFromIndex(i) is not FrameworkElement row) continue;
            var top = row.TransformToVisual(Thumbs).TransformPoint(new Point(0, 0)).Y;
            if (point.Y >= top && point.Y < top + row.ActualHeight) return i;
        }
        return null;
    }

    private void OnThumbnailDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        _dragged = e.Items.OfType<int>().Order().ToArray();
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void OnThumbnailDragOver(object sender, DragEventArgs e)
    {
        if (_dragged.Length > 0) e.AcceptedOperation = DataPackageOperation.Move;
    }

    private void OnThumbnailDrop(object sender, DragEventArgs e)
    {
        var dragged = _dragged;
        _dragged = [];
        if (dragged.Length == 0) return;
        e.Handled = true;
        _ = DropPagesAsync(dragged, DropPosition(e.GetPosition(Thumbs)));
    }

    /// <summary>In front of the first row whose middle is below the pointer, or at the end.</summary>
    private int DropPosition(Point point)
    {
        int after = Thumbs.Items.Count;
        for (int i = Thumbs.Items.Count - 1; i >= 0; i--)
        {
            if (Thumbs.ContainerFromIndex(i) is not FrameworkElement row) continue;
            var top = row.TransformToVisual(Thumbs).TransformPoint(new Point(0, 0)).Y;
            if (point.Y < top + row.ActualHeight / 2) after = i;
            else return i + 1;
        }
        return after;
    }
}
