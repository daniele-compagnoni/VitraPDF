using VitraPdf.Core;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Reader;

/// <summary>
/// Which file and page each page on screen comes from. Until a document is edited, page n is simply
/// page n of the file; afterwards pages have moved, turned, gone, or come from other files.
/// </summary>
public sealed partial class ReaderView
{
    private sealed record Inserted(DocumentRef Document, IReadOnlyList<PageSize> Sizes);

    private readonly List<Inserted> _inserted = []; // source 1 and up
    private IReadOnlyList<PageSize> _sourcePages = []; // of _document
    private IReadOnlyList<PageSlot> _slots = [];
    private IReadOnlyList<PageSlot> _savedSlots = []; // what each page of the file on disk is

    private DocumentRef DocumentOf(int source) => source == 0 ? _document : _inserted[source - 1].Document;

    private PageSize SourceSize(PageSlot slot) => (slot.Source == 0 ? _sourcePages : _inserted[slot.Source - 1].Sizes)[slot.Page];

    /// <summary>Where to draw a page from.</summary>
    private (DocumentRef Document, int Page) At(int index) => (DocumentOf(_slots[index].Source), _slots[index].Page);

    /// <summary>The turn the page is drawn with: its own, and the one for looking only.</summary>
    private int TurnOf(int index) => (_slots[index].Turn + _turn) & 3;

    private (int Document, int Page) KeyOf(int index) => (At(index).Document.Id, _slots[index].Page);

    /// <returns>Where a page of a source is now, or -1 when it has been deleted.</returns>
    private int ViewOf(int source, int page) => IndexOf(_slots, source, page);

    private static int IndexOf(IReadOnlyList<PageSlot> slots, int source, int page)
    {
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].Source == source && slots[i].Page == page) return i;
        return -1;
    }

    /// <summary>A page number of the file on disk, as bookmarks and reading positions keep it.</summary>
    private int FromStored(int page) => page >= 0 && page < _savedSlots.Count ? ViewOf(_savedSlots[page].Source, _savedSlots[page].Page) : -1;

    /// <returns>-1 for a page the file on disk does not have yet.</returns>
    private int ToStored(int index) => index >= 0 && index < _slots.Count ? IndexOf(_savedSlots, _slots[index].Source, _slots[index].Page) : -1;

    private void UseSlots(IReadOnlyList<PageSlot> slots)
    {
        _slots = slots;
        _pages = slots.Select(slot => SourceSize(slot).Turned(slot.Turn)).ToArray();
    }
}
