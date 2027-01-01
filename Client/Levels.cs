using System;
using System.Collections.Generic;
using System.Linq;

namespace LastShift;

/// <summary>What gets harder, in the order of the levels. Every level keeps the rules of those before it.</summary>
public enum Rule
{
    WeakHeals = 1,
    OneMore,
    Bodyguards,
    Fragile,
    FewDrops,
    TwoCards,
    Cursed,
    MoreBosses
}

/// <summary>Knows nothing about the game, so that it can be tested without it.</summary>
public static class Levels
{
    public const int Highest = 8;
    public const int WavesBehind = 2;
    public const float DamageTaken = 1.15f;
    public const float Drops = 0.5f;

    public static bool Has(int level, Rule rule)
    {
        return level >= (int)rule;
    }

    /// <summary>For the points of a run.</summary>
    public static double Factor(int level)
    {
        return 1 + 0.1 * level;
    }

    public static string Name(int level)
    {
        return level == 0 ? "Normal shift" : $"Level {level}";
    }

    public static string Text(Rule rule)
    {
        return rule switch
        {
            Rule.WeakHeals => "Your heals are two waves behind",
            Rule.OneMore => "One more enemy in every wave",
            Rule.Bodyguards => "Two raiders come with every boss wave",
            Rule.Fragile => "You take 15% more damage",
            Rule.FewDrops => "Enemies drop half as much",
            Rule.TwoCards => "Two cards to pick from, not three",
            Rule.Cursed => "You start with a random curse",
            _ => "One more boss in every boss wave"
        };
    }

    /// <summary>All the rules of a level, for its card.</summary>
    public static string Describe(int level)
    {
        return level == 0
            ? "No extra rules."
            : $"{string.Join("\n", Enumerable.Range(1, level).Select(rule => Text((Rule)rule)))}\n<color=#7CC47C>+{level * 10}% points</color>";
    }
}

/// <summary>Who comes in which wave.</summary>
public static class WavePlan
{
    public const int Final = 10;
    private const int BossEvery = 5;
    private const double MorePerTeammate = 0.5;

    // The game gets slow with more.
    private const int MostOfAKind = 20;

    public static bool IsBossWave(int wave)
    {
        return wave % BossEvery == 0;
    }

    /// <param name="pmc">The other side's, who are always hostile.</param>
    public static List<(string Role, int Count)> Build(int number, string pmc, int level, bool overtime, bool hunted)
    {
        // cursedAssault is the scav of the game's own "tagged and cursed" mode, who hunts instead of patrolling.
        List<(string Role, int Count)> wave = number switch
        {
            1 => new() { ("cursedAssault", 3) },
            2 => new() { ("cursedAssault", 5) },
            3 => new() { ("cursedAssault", 7) },
            4 => new() { (pmc, 3) },
            5 => new() { ("bossTagilla", 1), ("cursedAssault", 3) },
            6 => new() { (pmc, 6) },
            7 => new() { ("pmcBot", 5) },
            8 => new() { (pmc, 8) },
            9 => new() { ("pmcBot", 7) },
            10 => new() { ("bossKilla", 1), ("bossTagilla", 1), ("cursedAssault", 4) },
            _ when IsBossWave(number) => new() { ("bossKilla", 1), ("bossTagilla", 1), ("cursedAssault", Math.Min(number - 6, 10)) },
            _ => new() { (number % 2 == 0 ? pmc : "pmcBot", Math.Min(number - 2, 14)) }
        };

        var more = (overtime ? 2 : 0) + (Levels.Has(level, Rule.OneMore) ? 1 : 0);
        wave[^1] = (wave[^1].Role, wave[^1].Count + more);
        if (IsBossWave(number))
        {
            if (Levels.Has(level, Rule.Bodyguards))
            {
                wave.Add(("pmcBot", 2));
            }

            if (Levels.Has(level, Rule.MoreBosses))
            {
                wave.Insert(0, ("bossKilla", 1));
            }
        }
        else if (hunted)
        {
            wave.Insert(0, ("bossTagilla", 1));
        }

        return wave;
    }

    /// <summary>Half as many again for every teammate. The bosses stay as they are, everyone shoots at them.</summary>
    public static List<(string Role, int Count)> ForTeam(List<(string Role, int Count)> wave, int players)
    {
        return wave.ConvertAll(part => part.Role.StartsWith("boss") || players <= 1
            ? part
            : (part.Role, Math.Max(part.Count, Math.Min((int)Math.Ceiling(part.Count * (1 + MorePerTeammate * (players - 1))), MostOfAKind))));
    }
}
