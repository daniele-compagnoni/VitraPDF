namespace VitraPdf.Core;

/// <summary>One page of the document as edited, saying where it comes from.</summary>
/// <param name="Source">0 is the document being edited; 1 and up are files pages were inserted from.</param>
/// <param name="Page">The page's index in that source.</param>
/// <param name="Turn">Quarter turns clockwise added to how the source shows it.</param>
/// <param name="Copy">Tells apart copies of one page, which have their own annotations.</param>
public sealed record PageSlot(int Source, int Page, int Turn = 0, int Copy = 0)
{
    public PageRef Ref => new(Source, Page, Copy);
}

/// <summary>
/// The document as it will be saved, described as changes to an original that is never touched.
/// Every edit makes a new state, so undo is only going back to the one before.
/// </summary>
public sealed record EditState(IReadOnlyList<PageSlot> Pages, DocumentProperties? Properties = null, SecurityChange? Security = null,
    IReadOnlyList<OutlineItem>? Outline = null, IReadOnlyList<Attachment>? Attachments = null, IReadOnlyList<LabelRange>? Labels = null,
    IReadOnlyList<Mark>? Marks = null, IReadOnlyList<MarkRef>? Removed = null, IReadOnlyList<FieldValue>? Fields = null)
{
    /// <summary>A document as it is on disk.</summary>
    public static EditState Unchanged(int pageCount) => new(Enumerable.Range(0, pageCount).Select(i => new PageSlot(0, i)).ToArray());

    /// <remarks>Null means "as in the file".</remarks>
    public bool Same(EditState other) => Pages.SequenceEqual(other.Pages) && Equals(Properties, other.Properties) && Security == other.Security
        && Alike(Outline, other.Outline) && Alike(Attachments, other.Attachments) && Alike(Labels, other.Labels)
        && Alike(Marks, other.Marks) && Alike(Removed, other.Removed) && Alike(Fields, other.Fields);

    private static bool Alike<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) => a is null ? b is null : b is not null && a.SequenceEqual(b);

    public EditState Rotate(IReadOnlyCollection<int> at, int quarters)
    {
        var chosen = at.ToHashSet();
        return this with { Pages = Pages.Select((p, i) => chosen.Contains(i) ? p with { Turn = (p.Turn + quarters) & 3 } : p).ToArray() };
    }

    /// <summary>A document keeps at least one page: deleting all of them changes nothing.</summary>
    public EditState Delete(IReadOnlyCollection<int> at)
    {
        var chosen = at.ToHashSet();
        var left = Pages.Where((_, i) => !chosen.Contains(i)).ToArray();
        return left.Length == 0 || left.Length == Pages.Count ? this : this with { Pages = left };
    }

    /// <summary>Puts a copy of each chosen page straight after it, with annotations of its own.</summary>
    public EditState Duplicate(IReadOnlyCollection<int> at)
    {
        var chosen = at.ToHashSet();
        var copies = Pages.GroupBy(p => (p.Source, p.Page)).ToDictionary(g => g.Key, g => g.Max(p => p.Copy));
        var pages = new List<PageSlot>();
        var marks = Marks?.ToList() ?? [];
        var removed = Removed?.ToList() ?? [];
        for (int i = 0; i < Pages.Count; i++)
        {
            var page = Pages[i];
            pages.Add(page);
            if (!chosen.Contains(i)) continue;
            var copy = page with { Copy = ++copies[(page.Source, page.Page)] };
            pages.Add(copy);
            marks.AddRange((Marks ?? []).Where(m => m.Page == page.Ref).Select(m => m with { Page = copy.Ref }));
            removed.AddRange((Removed ?? []).Where(r => r.Page == page.Ref).Select(r => r with { Page = copy.Ref }));
        }
        return this with { Pages = pages, Marks = OrNone(marks), Removed = OrNone(removed) };
    }

    /// <summary>Adds an annotation, or takes the place of the one it is a change of.</summary>
    public EditState Put(Mark mark)
    {
        var marks = Marks?.ToList() ?? [];
        int at = marks.FindIndex(mark.Is);
        if (at < 0) marks.Add(mark);
        else marks[at] = mark;
        return this with { Marks = marks };
    }

    public EditState Erase(Mark mark) => this with
    {
        Marks = OrNone((Marks ?? []).Where(m => !m.Is(mark)).ToList()),
        Removed = mark.Existing < 0 ? Removed : [.. Removed ?? [], new MarkRef(mark.Page, mark.Existing)],
    };

    public EditState Fill(FieldValue value) => this with
    {
        Fields = [.. (Fields ?? []).Where(f => f.Source != value.Source || f.Name != value.Name), value],
    };

    /// <summary>A page's annotations as they now are: the file's, less those removed or replaced, and then the new.</summary>
    /// <param name="inFile">The annotations of the source page, whichever copy of it this is.</param>
    public IReadOnlyList<Mark> MarksOn(PageSlot slot, IEnumerable<Mark> inFile)
    {
        var page = slot.Ref;
        var changed = (Marks ?? []).Where(m => m.Page == page).ToList();
        var result = new List<Mark>();
        foreach (var mark in inFile)
        {
            if (Removed?.Contains(new MarkRef(page, mark.Existing)) == true) continue;
            int at = changed.FindIndex(m => m.Existing == mark.Existing);
            if (at < 0) result.Add(mark with { Page = page });
            else
            {
                result.Add(changed[at]);
                changed.RemoveAt(at);
            }
        }
        result.AddRange(changed.Where(m => m.Existing < 0));
        return result;
    }

    private static List<T>? OrNone<T>(List<T> list) => list.Count == 0 ? null : list;

    /// <summary>Moves pages, keeping their order among themselves.</summary>
    /// <param name="before">The position, counted before anything moves, that they end up in front of.</param>
    public EditState Move(IReadOnlyCollection<int> at, int before)
    {
        var chosen = at.Where(i => i >= 0 && i < Pages.Count).ToHashSet();
        before = Math.Clamp(before, 0, Pages.Count);
        var rest = Pages.Where((_, i) => !chosen.Contains(i)).ToList();
        rest.InsertRange(before - chosen.Count(i => i < before), chosen.Order().Select(i => Pages[i]));
        return rest.SequenceEqual(Pages) ? this : this with { Pages = rest };
    }

    public EditState Insert(int before, IEnumerable<PageSlot> pages)
    {
        var all = Pages.ToList();
        all.InsertRange(Math.Clamp(before, 0, Pages.Count), pages);
        return this with { Pages = all };
    }
}

/// <summary>Undo and redo, and whether there is anything to save.</summary>
public sealed class EditHistory(EditState original)
{
    private readonly Stack<EditState> _undo = new(), _redo = new();
    private EditState _saved = original;

    public EditState Current { get; private set; } = original;

    /// <summary>What the file holds, as far as this editing goes.</summary>
    public EditState Saved => _saved;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public bool IsModified => !Current.Same(_saved);

    /// <returns>False when the new state changes nothing.</returns>
    public bool Do(EditState next)
    {
        if (next.Same(Current)) return false;
        _undo.Push(Current);
        _redo.Clear();
        Current = next;
        return true;
    }

    public bool Undo() => Step(_undo, _redo);

    public bool Redo() => Step(_redo, _undo);

    /// <summary>Gives up the unsaved changes.</summary>
    public void Revert() => Current = _saved;

    private bool Step(Stack<EditState> from, Stack<EditState> to)
    {
        if (from.Count == 0) return false;
        to.Push(Current);
        Current = from.Pop();
        return true;
    }

    /// <param name="saved">What went into the file, if editing went on while it was being written.</param>
    public void MarkSaved(EditState? saved = null) => _saved = saved ?? Current;
}

/// <summary>What may be done with a document, as far as its restrictions say.</summary>
[Flags]
public enum DocumentRights : byte
{
    None = 0,
    Modify = 1,
    /// <summary>Insert, delete, move and turn pages.</summary>
    Assemble = 2,
    Copy = 4,
    /// <summary>Not a permission: it has signatures, which a change would break.</summary>
    Signed = 8,
    /// <summary>Add and change annotations.</summary>
    Comment = 16,
    FillForms = 32,
}
