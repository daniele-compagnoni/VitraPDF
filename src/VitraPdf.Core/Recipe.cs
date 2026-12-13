using System.Text.Json;
using System.Text.Json.Serialization;

namespace VitraPdf.Core;

/// <summary>Which pages of one input a recipe takes, and how turned.</summary>
public sealed record RecipeInput(string Range, int Turn);

/// <summary>A zone's settings, to run again on other files. Passwords are never part of one.</summary>
/// <param name="Inputs">For a merge: what to take from the first input, the second and so on.</param>
public sealed record Recipe(MergeOptions? Merge = null, SplitOptions? Split = null, TransformOptions? Transform = null,
    IReadOnlyList<RecipeInput>? Inputs = null)
{
    public string ToJson() => JsonSerializer.Serialize(this, RecipeJson.Default.Recipe);

    public static Recipe? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, RecipeJson.Default.Recipe);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSerializable(typeof(Recipe))]
internal sealed partial class RecipeJson : JsonSerializerContext;

public sealed partial record DeskState
{
    /// <summary>What is set up in a zone now, as a recipe.</summary>
    public Recipe RecipeOf(ZoneKind kind)
    {
        var zone = Zone(kind);
        return kind switch
        {
            ZoneKind.Merge => new Recipe(Merge: zone?.Merge ?? new MergeOptions(),
                Inputs: Members(kind).SelectMany(c => c.Items).Select(i => new RecipeInput(i.Range, i.Turn)).ToArray()),
            ZoneKind.Split => new Recipe(Split: zone?.Split ?? new SplitOptions()),
            _ => new Recipe(Transform: zone?.Transform ?? new TransformOptions()),
        };
    }

    /// <summary>Sets a zone up as a recipe says, for whatever is in it now.</summary>
    public DeskState Apply(ZoneKind kind, Recipe recipe)
    {
        var state = ChangeZone(kind, z => z with
        {
            Merge = recipe.Merge ?? z.Merge,
            Split = recipe.Split ?? z.Split,
            Transform = recipe.Transform ?? z.Transform,
        });
        if (kind != ZoneKind.Merge || recipe.Inputs is not { } inputs) return state;

        int at = 0;
        var changed = new Dictionary<int, DeskCard>();
        foreach (var card in state.Members(kind))
            changed[card.Id] = card with
            {
                Items = card.Items.Select(item => at < inputs.Count
                    ? item with { Range = inputs[at].Range, Turn = inputs[at++].Turn }
                    : item with { Range = "", Turn = 0 }).ToArray(),
            };
        return state with { Cards = state.Cards.Select(c => changed.GetValueOrDefault(c.Id, c)).ToArray() };
    }

    /// <summary>One item of one card, changed.</summary>
    public DeskState ChangeItem(int card, int index, Func<DeskItem, DeskItem> change)
    {
        var next = Cards.Select(c => c.Id == card && index < c.Items.Count && change(c.Items[index]) is var item && item != c.Items[index]
            ? c with { Items = c.Items.Select((old, i) => i == index ? item : old).ToArray() }
            : c).ToArray();
        return next.SequenceEqual(Cards) ? this : this with { Cards = next };
    }
}
