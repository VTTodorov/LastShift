using System.Collections.Generic;
using System.Linq;

namespace LastShift;

/// <summary>The player has one primary and one secondary. Pistols and the smallest submachine guns are secondaries.</summary>
internal static class GunRoles
{
    private const int EnoughToPickFrom = 5;

    private static readonly HashSet<string> Small = new()
    {
        "Kedr", "Klin", "UZI PRO", "MP5K", "MP9", "MP7A1", "SR-2M Veresk",
        "P90", "Vector 9x19",
        "Silenced MPX", "MP5 SilentOps", "MP7 DEVGRU", "P90 DEVGRU", "SR-2M tactical", "Vector .45"
    };

    public static bool IsSecondary(Gun gun)
    {
        return gun.Pistol || Small.Contains(gun.Name);
    }

    /// <summary>What can be offered that far into the run. There are few strong secondaries, so some steps also get those of the one before.</summary>
    public static List<Gun> At(int step, bool secondary)
    {
        var guns = Only(step, secondary);
        for (var before = step - 1; guns.Count < EnoughToPickFrom && before >= 0; before--)
        {
            guns.AddRange(Only(before, secondary));
        }

        return guns;
    }

    private static List<Gun> Only(int step, bool secondary)
    {
        return GunList.All.Where(gun => gun.Step == step && IsSecondary(gun) == secondary).ToList();
    }
}
