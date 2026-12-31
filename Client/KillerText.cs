using System.Collections.Generic;
using System.Linq;

namespace LastShift;

public enum Cause
{
    Shot,
    Blast,
    Melee,
    Bleeding,
    Camping,
    Fall,
    Unknown
}

/// <summary>What the end screen says about the killer. Knows nothing about the game, so that it can be tested without it.</summary>
public static class KillerText
{
    /// <param name="who">Nobody if the game does not know.</param>
    /// <param name="health">What the killer has left, from 0 to 1, or less than 0 if that is not known.</param>
    public static string Describe(Cause cause, string who, bool self, string gun, string ammo, string part, float metres, float health)
    {
        if (cause == Cause.Camping)
        {
            return Text(Strings.Get("CAMPING"), Strings.Get("You stayed around the same spot for too long"));
        }

        if (cause == Cause.Fall)
        {
            return Text(Strings.Get("A FALL"));
        }

        if (self)
        {
            return Text(Strings.Get("YOURSELF"), cause == Cause.Blast ? Strings.Get("Your own explosion") : cause == Cause.Bleeding ? Strings.Get("You bled out") : "");
        }

        if (string.IsNullOrEmpty(who))
        {
            return Text(cause switch { Cause.Bleeding => Strings.Get("BLOOD LOSS"), Cause.Blast => Strings.Get("AN EXPLOSION"), _ => Strings.Get("SOMETHING UNKNOWN") });
        }

        var how = cause switch
        {
            Cause.Blast => Strings.Get("Explosion"),
            Cause.Bleeding => Strings.Get("You bled out after their hit"),
            _ => string.Join(", ", new[] { gun, cause == Cause.Shot ? ammo : null }.Where(name => !string.IsNullOrEmpty(name)))
        };
        var hit = cause is Cause.Shot or Cause.Melee && !string.IsNullOrEmpty(part) ? Strings.Format("Hit in the {0}", part) : "";
        return Text(who, Row(how), Row(hit, Strings.Format("{0:0} m away", metres), health < 0 ? "" : health == 0 ? Strings.Get("died too") : Strings.Format("had {0:0}% health left", health * 100)));
    }

    private static string Row(params string[] parts)
    {
        return string.Join("  -  ", parts.Where(part => part.Length > 0));
    }

    private static string Text(string title, params string[] rows)
    {
        var lines = new List<string> { Strings.Get("<size=17>KILLED BY</size>"), $"<size=30><color=#FF5050><b>{title}</b></color></size>" };
        lines.AddRange(rows.Where(row => row.Length > 0));
        return string.Join("\n", lines);
    }
}
