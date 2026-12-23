using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VitraPdf.Core;
using Windows.Foundation;

namespace VitraPdf.App.Views;

// Cards let go over another card: what can be done with the two.
public sealed partial class DeskView
{
    private void SetUpPairing()
    {
        Surface.PairHint = Strings.Get("PairHint");
        Surface.TargetFor = (moving, dx, dy) => _history.Current.CardUnder(moving, dx, dy)?.Id;
        Surface.PairDropped += ShowPairMenu;
    }

    /// <summary>What a card is called in a sentence: a stack by its name, a document by its file, a page by both.</summary>
    private static string Called(DeskCard card)
    {
        if (card.IsStack) return card.Name.Length > 0 ? card.Name : string.Format(Strings.Get("PairStackOf"), card.Items.Count);
        var item = card.Items[0];
        var name = Path.GetFileNameWithoutExtension(item.Path);
        return item.Page >= 0 ? $"{name} ({string.Format(Strings.Get("PageName"), item.Page + 1)})" : name;
    }

    private static string Short(string text) => text.Length <= 28 ? text : text[..27] + "…";

    private void ShowPairMenu(int targetId, IReadOnlyList<int> droppedIds, Point at)
    {
        var state = _history.Current;
        var target = state.Cards.FirstOrDefault(c => c.Id == targetId);
        var dropped = DeskState.ReadingOrder(state.Cards.Where(c => droppedIds.Contains(c.Id))).ToArray();
        if (target is null || dropped.Length == 0) return;

        var menu = new MenuFlyout();
        void Add(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        string StackName(DeskState current) => string.Format(Strings.Get("StackName"), current.Cards.Count(c => c.IsStack) + 1);
        string with = dropped.Length == 1 ? Short(Called(dropped[0])) : string.Format(Strings.Get("PairSeveral"), dropped.Length);
        string under = Short(Called(target));

        if (target.IsStack)
        {
            Add(string.Format(Strings.Get("PairAddToStack"), with, under), () => Change(s => s.Combine(droppedIds, targetId, false)));
        }
        else
        {
            // The names may say which goes first; otherwise the one underneath does. The other order is always there.
            bool first = dropped.Length == 1 && DeskState.DroppedBelongsFirst(dropped[0], target);
            (string a, string b) = first ? (with, under) : (under, with);
            Add(string.Format(Strings.Get(first ? "PairStackInOrder" : "PairStackThen"), a, b),
                () => Change(s => s.Combine(droppedIds, targetId, first, StackName(s))));
            Add(string.Format(Strings.Get("PairStackThen"), b, a),
                () => Change(s => s.Combine(droppedIds, targetId, !first, StackName(s))));
        }
        Add(Strings.Get("PairBeside"), () => Change(s => s.Beside(droppedIds, targetId)));
        menu.ShowAt(Surface, at);
    }
}
