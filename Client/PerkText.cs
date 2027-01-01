using System.Collections.Generic;
using System.Linq;

namespace LastShift;

/// <param name="State">How far it is right now, or nothing.</param>
public sealed record OwnedPerk(string Name, string Text, bool IsCurse, string State = "");

/// <summary>The list of perks in the inventory. Knows nothing about the game, so that it can be tested without it.</summary>
public static class PerkText
{
    public static string List(IReadOnlyList<OwnedPerk> owned)
    {
        if (owned.Count == 0)
        {
            return "<b>YOUR PERKS</b>\n\n<color=#9A9A9A>None yet. You can pick one after each wave.</color>";
        }

        // Some can be picked more than once, and all of them count.
        var lines = owned.GroupBy(perk => perk.Name).Select(same =>
        {
            var perk = same.Last();
            var times = same.Count() > 1 ? $"  x{same.Count()}" : "";
            var state = perk.State.Length > 0 ? $"  <color=#7CC47C>{perk.State}</color>" : "";
            return $"<color=#{(perk.IsCurse ? "E06060" : "E0A040")}><b>{perk.Name}</b>{times}</color>{state}\n{perk.Text}";
        });
        return $"<b>YOUR PERKS</b>\n\n{string.Join("\n\n", lines)}";
    }
}
