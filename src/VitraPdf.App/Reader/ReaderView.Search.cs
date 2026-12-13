using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using VitraPdf.Core;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace VitraPdf.App.Reader;

/// <summary>Searching the whole document, a few pages at a time so results show as they are found.</summary>
public sealed partial class ReaderView
{
    private const int PagesAtATime = 16, MostHits = 1000;

    private readonly List<SearchHit> _hits = [];
    private CancellationTokenSource? _search;
    private DispatcherQueueTimer? _typing;
    private int _hit = -1;

    private void OnSearchButton(object sender, RoutedEventArgs e) => OpenSearch();

    private void OpenSearch()
    {
        if (_pages.Count == 0 || Toolbar.Visibility == Visibility.Collapsed) return;
        SearchBar.Visibility = Visibility.Visible;
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.SelectAll();
        if (_hits.Count == 0 && SearchBox.Text.Length > 0) StartSearch();
    }

    private void CloseSearch()
    {
        _search?.Cancel();
        _typing?.Stop();
        SearchBar.Visibility = Visibility.Collapsed;
        ClearHits();
        if (PanelTabs.SelectedItem == ResultsTab) PanelTabs.SelectedItem = PagesTab;
        Scroller.Focus(FocusState.Programmatic);
    }

    private void OnCloseSearch(object sender, RoutedEventArgs e) => CloseSearch();

    private void ClearHits()
    {
        _hits.Clear();
        _hit = -1;
        ResultsList.Items.Clear();
        SearchCount.Text = "";
        MarkAll();
    }

    private void OnSearchText(object sender, TextChangedEventArgs e)
    {
        if (_typing is null)
        {
            _typing = DispatcherQueue.CreateTimer();
            _typing.Interval = TimeSpan.FromMilliseconds(250);
            _typing.IsRepeating = false;
            _typing.Tick += (_, _) => StartSearch();
        }
        _typing.Stop();
        _typing.Start();
    }

    private void OnSearchOption(object sender, RoutedEventArgs e) => StartSearch();

    private void OnSearchKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        if (_typing?.IsRunning == true)
        {
            _typing.Stop();
            StartSearch();
        }
        else StepHit(Held(VirtualKey.Shift) ? -1 : 1);
    }

    private async void StartSearch()
    {
        _search?.Cancel();
        var search = _search = new CancellationTokenSource();
        ClearHits();
        var query = SearchBox.Text;
        if (query.Length == 0 || SearchBar.Visibility != Visibility.Visible) return;

        bool matchCase = CaseButton.IsChecked == true, wholeWord = WordButton.IsChecked == true;
        var slots = _slots;
        int from = _current;
        SearchCount.Text = Strings.Get("Searching");
        PanelTabs.SelectedItem = ResultsTab;
        ShowPanel(true);
        try
        {
            for (int first = 0; first < slots.Count && _hits.Count < MostHits;)
            {
                // A run of pages that follow each other in one file is searched in one go.
                int run = 1;
                while (run < PagesAtATime && first + run < slots.Count && slots[first + run].Source == slots[first].Source
                    && slots[first + run].Page == slots[first].Page + run) run++;
                var found = await Program.Renderer.SearchAsync(DocumentOf(slots[first].Source), query, matchCase, wholeWord,
                    slots[first].Page, run, MostHits - _hits.Count, search.Token);
                if (search.IsCancellationRequested || _disposed) return;
                int start = first, startPage = slots[first].Page;
                first += run;
                foreach (var inFile in found)
                {
                    var hit = inFile with { Page = start + inFile.Page - startPage };
                    _hits.Add(hit);
                    ResultsList.Items.Add(new PanelRow(string.Format(Strings.Get("PageName"), hit.Page + 1), hit.Snippet) { Item = _hits.Count - 1 });
                }
                if (found.Count > 0)
                {
                    PanelEmpty.Visibility = Visibility.Collapsed;
                    MarkAll();
                }
                // Jump to the first match at or after the page being read, as soon as there is one.
                if (_hit < 0 && _hits.FindIndex(h => h.Page >= from) is var next && next >= 0) ShowHit(next);
                else ShowCount(searching: true);
            }
            if (_hit < 0 && _hits.Count > 0) ShowHit(0);
            ShowCount(searching: false);
            if (_hits.Count == 0 && PanelTabs.SelectedItem == ResultsTab) Empty("NoResults");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Warning("The search failed: {Error}", error.GetType().Name);
            SearchCount.Text = Strings.Get("SearchFailed");
        }
    }

    private void ShowCount(bool searching)
    {
        var total = _hits.Count >= MostHits ? $"{MostHits}+" : _hits.Count.ToString();
        SearchCount.Text = _hits.Count == 0 ? Strings.Get(searching ? "Searching" : "NoResults")
            : string.Format(Strings.Get("HitCount"), _hit + 1, total) + (searching ? " …" : "");
    }

    private void StepHit(int step)
    {
        if (_hits.Count > 0) ShowHit((_hit + step + _hits.Count) % _hits.Count);
    }

    private void OnNextHit(object sender, RoutedEventArgs e) => StepHit(1);

    private void OnPreviousHit(object sender, RoutedEventArgs e) => StepHit(-1);

    private void OnResultClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PanelRow { Item: int index }) ShowHit(index);
    }

    private void ShowHit(int index)
    {
        _hit = index;
        var hit = _hits[index];
        ResultsList.SelectedIndex = index;
        if (ResultsList.SelectedItem is not null) ResultsList.ScrollIntoView(ResultsList.SelectedItem);
        ShowCount(searching: false);
        Reveal(hit.Page, hit.Areas.Length > 0 ? hit.Areas[0] : new NormRect(0, 0, 0, 0));
        MarkAll();
    }

    /// <summary>Scrolls until an area of a page is comfortably in the window.</summary>
    private void Reveal(int page, NormRect area)
    {
        if (_layout is null) return;
        var turned = area.Turned(TurnOf(page));
        double zoom = Scroller.ZoomFactor, height = Scroller.ViewportHeight / zoom, width = Scroller.ViewportWidth / zoom;
        double top = Scroller.VerticalOffset / zoom, left = Scroller.HorizontalOffset / zoom;

        if (!Single || page == _current)
        {
            var box = BoxOf(page);
            double y = box.Y + turned.Top * box.Height, x = box.X + turned.Left * box.Width;
            if (y > top + height * 0.1 && y < top + height * 0.8 && x >= left && x < left + width - 40) return; // already there
        }

        _navigation.Leaving(Here());
        ShowHistory();
        var target = BoxOf(Single ? _current : page);
        double down = Math.Max(turned.Top - height / 3 / target.Height, 0);
        Show(new Place(page, Math.Max(down, 0.0001)));
        if (_layout.Width * TargetZoom > Scroller.ViewportWidth)
            Scroller.ChangeView((BoxOf(page).X + turned.Left * BoxOf(page).Width - width / 3) * TargetZoom, null, (float)TargetZoom, true);
    }
}
