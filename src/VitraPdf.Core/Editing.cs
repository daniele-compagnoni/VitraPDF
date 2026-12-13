namespace VitraPdf.Core;

/// <summary>One page of the document as edited, saying where it comes from.</summary>
/// <param name="Source">0 is the document being edited; 1 and up are files pages were inserted from.</param>
/// <param name="Page">The page's index in that source.</param>
/// <param name="Turn">Quarter turns clockwise added to how the source shows it.</param>
public sealed record PageSlot(int Source, int Page, int Turn = 0);

/// <summary>
/// The document as it will be saved, described as changes to an original that is never touched.
/// Every edit makes a new state, so undo is only going back to the one before.
/// </summary>
public sealed record EditState(IReadOnlyList<PageSlot> Pages, DocumentProperties? Properties = null, SecurityChange? Security = null,
    IReadOnlyList<OutlineItem>? Outline = null, IReadOnlyList<Attachment>? Attachments = null, IReadOnlyList<LabelRange>? Labels = null)
{
    /// <summary>A document as it is on disk.</summary>
    public static EditState Unchanged(int pageCount) => new(Enumerable.Range(0, pageCount).Select(i => new PageSlot(0, i)).ToArray());

    /// <remarks>Null means "as in the file".</remarks>
    public bool Same(EditState other) => Pages.SequenceEqual(other.Pages) && Equals(Properties, other.Properties) && Security == other.Security
        && Alike(Outline, other.Outline) && Alike(Attachments, other.Attachments) && Alike(Labels, other.Labels);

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

    /// <summary>Puts a copy of each chosen page straight after it.</summary>
    public EditState Duplicate(IReadOnlyCollection<int> at)
    {
        var chosen = at.ToHashSet();
        return this with { Pages = Pages.SelectMany((p, i) => chosen.Contains(i) ? new[] { p, p } : [p]).ToArray() };
    }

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
}
