using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LastShift;

/// <summary>The levels and goals of this player, kept in a file next to the scores.</summary>
internal static class Career
{
    private static readonly string FilePath = Path.Combine(BepInEx.Paths.ConfigPath, "LastShift.progress.json");
    private static readonly List<string> New = new();
    private static Progress _progress;

    private static Progress Current => _progress ??= Load();

    private static int? _hostLevel;

    /// <summary>The host's, in a team.</summary>
    public static int Level => _hostLevel ?? Current.Level;
    public static int Open => Current.Open;

    /// <summary>What was unlocked in this run, for the end screen.</summary>
    public static string News => New.Count == 0 ? "" : $"<color=#E0A040>Unlocked: {string.Join(", ", New)}</color>";

    public static void RunStarts()
    {
        New.Clear();
    }

    public static bool Has(Rule rule)
    {
        return Levels.Has(Level, rule);
    }

    public static bool IsLocked(string name)
    {
        return Current.IsLocked(name);
    }

    public static List<string> OpenGuns()
    {
        return Current.OpenGuns();
    }

    public static string Describe(int most)
    {
        return Current.Describe(most);
    }

    /// <summary>For the runs of somebody else. Nothing to go back to the player's own.</summary>
    public static void Follow(int? level)
    {
        _hostLevel = level;
    }

    /// <summary>Only between two runs.</summary>
    public static void Choose(int level)
    {
        Current.Level = Math.Clamp(level, 0, Current.Open);
        Save();
    }

    public static void Killed()
    {
        Current.Kills++;
    }

    public static void Won()
    {
        if (Current.Won(Level))
        {
            New.Add($"level {Current.Open}");
        }

        LastShiftPlugin.LogSource.LogInfo($"Won at level {Level}. Level {Current.Open} is open.");
        Save();
    }

    public static void Check(Facts facts)
    {
        var reached = Current.Check(facts with { TotalKills = Current.Kills });
        foreach (var goal in reached)
        {
            New.Add(goal.RewardText);
            Scoring.Say($"<color=#E0A040>GOAL: {goal.Text}\nUnlocked: {goal.RewardText}</color>");
            LastShiftPlugin.LogSource.LogInfo($"Goal reached: {goal.Text}. Unlocked: {goal.RewardText}.");
        }

        if (reached.Count > 0)
        {
            Save();
        }
    }

    public static void Save()
    {
        try
        {
            Current.Save(FilePath);
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"Could not save the progress. {exception.Message}");
        }
    }

    private static Progress Load()
    {
        try
        {
            var progress = Progress.Load(FilePath);
            if (progress != null)
            {
                return progress;
            }

            // Whoever got through the last wave before there was a win has won.
            progress = new();
            if (Scoring.All().Any(result => result.Waves >= WavePlan.Final))
            {
                progress.Won(0);
                progress.Check(new Facts(WonLevel: 0));
            }

            return progress;
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"Could not read the progress. {exception.Message}");
            return new();
        }
    }
}
