using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LastShift;

/// <summary>What the goals look at.</summary>
/// <param name="TotalKills">In all runs together.</param>
/// <param name="WonLevel">The level that was won in this run, or -1.</param>
public sealed record Facts(int Waves = 0, int Headshots = 0, int Bosses = 0, int BestStreak = 0, int LongShots = 0, int CleanWaves = 0, bool PistolBoss = false, int TotalKills = 0, int WonLevel = -1);

/// <param name="Reward">The name of the card or the gun that it unlocks.</param>
public sealed record Goal(string Id, string Text, string Reward, bool IsGun, Func<Facts, bool> Met)
{
    public string RewardText => IsGun ? $"{Reward} as a first gun" : $"{Reward} card";
}

/// <summary>They open more to choose from, and never make the player stronger from the start.</summary>
public static class Goals
{
    public static readonly Goal[] All =
    {
        new("wave3", "Clear wave 3", "Mossberg 590A1", true, facts => facts.Waves >= 3),
        new("streak", "Get 4 kills in a row, each within 6 seconds", "Lucky charm", false, facts => facts.BestStreak >= 4),
        new("heads", "Get 10 headshots in one run", "Reaper", false, facts => facts.Headshots >= 10),
        new("boss", "Kill a boss", "SKS", true, facts => facts.Bosses >= 1),
        new("kills", "Kill 100 enemies in all your runs", "Second life", false, facts => facts.TotalKills >= 100),
        new("clean", "Clear 3 waves in one run without being hurt", "Saiga-9", true, facts => facts.CleanWaves >= 3),
        new("far", "Get 3 kills from 40 m or more in one run", "Hunted", false, facts => facts.LongShots >= 3),
        new("pistol", "Kill a boss while your gun is a pistol", "Desert Eagle .50", true, facts => facts.PistolBoss),
        new("win", "Win a shift", "All in", false, facts => facts.WonLevel >= 0),
        new("win3", "Win at level 3 or higher", "PPSh-41", true, facts => facts.WonLevel >= 3)
    };
}

/// <summary>What stays from run to run.</summary>
public sealed class Progress
{
    /// <summary>The highest level that may be played.</summary>
    public int Open { get; set; }

    /// <summary>The level played last.</summary>
    public int Level { get; set; }

    public int Kills { get; set; }
    public int Wins { get; set; }
    public List<string> Done { get; set; } = new();

    public bool IsLocked(string name)
    {
        return Goals.All.Any(goal => goal.Reward == name && !Done.Contains(goal.Id));
    }

    public List<string> OpenGuns()
    {
        return Goals.All.Where(goal => goal.IsGun && Done.Contains(goal.Id)).Select(goal => goal.Reward).ToList();
    }

    /// <returns>The goals that were reached just now.</returns>
    public List<Goal> Check(Facts facts)
    {
        var reached = Goals.All.Where(goal => !Done.Contains(goal.Id) && goal.Met(facts)).ToList();
        Done.AddRange(reached.Select(goal => goal.Id));
        return reached;
    }

    /// <returns>Whether that opened a new level.</returns>
    public bool Won(int level)
    {
        Wins++;
        if (level < Open || Open >= Levels.Highest)
        {
            return false;
        }

        // A teammate can have brought them to a level far above their own.
        Open++;
        return true;
    }

    /// <summary>What the player can do next.</summary>
    public string Describe(int most)
    {
        var open = Goals.All.Where(goal => !Done.Contains(goal.Id)).ToList();
        var lines = open.Take(most).Select(goal => $"{goal.Text}{(goal.Id == "kills" ? $" ({Kills})" : "")}\n<color=#9A9A9A>{goal.RewardText}</color>");
        return $"<b>GOALS  {Goals.All.Length - open.Count}/{Goals.All.Length}</b>\n{string.Join("\n", lines)}".TrimEnd();
    }

    /// <summary>A file that cannot be read is put aside, not overwritten.</summary>
    public static Progress Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var progress = JsonSerializer.Deserialize<Progress>(File.ReadAllText(path)) ?? new();
            progress.Done ??= new();
            progress.Open = Math.Clamp(progress.Open, 0, Levels.Highest);
            progress.Level = Math.Clamp(progress.Level, 0, progress.Open);
            return progress;
        }
        catch (JsonException)
        {
            File.Move(path, path + ".broken", true);
            return null;
        }
    }

    public void Save(string path)
    {
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".new", path, true);
    }
}
