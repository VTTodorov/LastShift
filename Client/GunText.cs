using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Il2Cpp;

namespace LastShift;

/// <summary>What is on a gun, for its card.</summary>
internal static class GunText
{
    // The game's own groups of parts, in the order of the card.
    private static readonly (string Title, string[] Groups)[] Lines =
    {
        ("Sight", new[] { "55818ad54bdc2ddc698b4569", "55818acf4bdc2dde698b456b", "55818add4bdc2d5b648b456f", "55818ae44bdc2dde698b456c", "55818aeb4bdc2ddc698b456a" }),
        ("Silencer", new[] { "550aa4cd4bdc2dd8348b456c" }),
        ("Muzzle", new[] { "550aa4bf4bdc2dd6348b456b", "550aa4dd4bdc2dc9348b4569" }),
        ("Grip", new[] { "55818af64bdc2d5b648b4570" }),
        ("Laser/light", new[] { "55818b164bdc2ddc698b456c", "55818b084bdc2d5b648b4571", "55818b0e4bdc2dde698b456e" }),
        ("Bipod", new[] { "55818afb4bdc2dde698b456d" }),
        ("Stock", new[] { "55818a594bdc2db9688b456a" })
    };

    /// <param name="choosesSight">Whether the player gets to choose the sight after this.</param>
    public static string Attachments(Item weapon, bool choosesSight)
    {
        var parts = weapon.GetAllItems().ToManagedList().Where(part => part.Id != weapon.Id).ToList();
        var lines = new List<string>();
        foreach (var (title, groups) in Lines)
        {
            var names = title == "Sight" && choosesSight
                ? new List<string> { "you choose next" }
                : parts.Where(part => groups.Contains(part.Template.ParentId.Value.ToString())).Select(part => part.ShortName.Localized()).Distinct().ToList();
            if (title == "Sight" && names.Count == 0)
            {
                names.Add("iron sights");
            }

            if (names.Count > 0)
            {
                lines.Add($"<color=#9A9A9A>{title}:</color> {string.Join(", ", names)}");
            }
        }

        return string.Join("\n", lines);
    }
}
