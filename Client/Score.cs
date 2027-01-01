using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LastShift;

public enum Foe
{
    Scav,
    Pmc,
    Raider,
    Boss
}

public sealed record Result(int Points, int Waves, int Kills, int Headshots, int Bosses, int Seconds, bool Survived, DateTime When, int Level = 0);

/// <summary>The points of one run. Knows nothing about the game, so that the rules can be tested without it.</summary>
public sealed class Score
{
    public const int LongShotMetres = 40;
    private const int LongShot = 50;
    private const double SecondsForStreak = 6;
    private const int PerStreakKill = 50;
    private const int MostStreak = 250;
    private const int PerWave = 250;
    private const int PerCleanWave = 500;
    private const int PerSecond = 2;

    // Waiting for the last enemy to come would otherwise be the best way to score.
    private const double MostSecondsPerWave = 120;
    private const double SurvivedFactor = 1.25;

    private double _waveSeconds;
    private double _lastKill = double.NegativeInfinity;
    private int _streak;
    private double _seconds;
    private int _earned;
    private double _timed;

    public int Kills { get; private set; }
    public int Headshots { get; private set; }
    public int Bosses { get; private set; }
    public int Waves { get; private set; }
    public int BestStreak { get; private set; }
    public int LongShots { get; private set; }
    public int CleanWaves { get; private set; }
    public int Points => _earned + (int)(_timed * PerSecond);

    /// <summary>For the points from now on.</summary>
    public double Factor { get; set; } = 1;

    public static int Worth(Foe foe)
    {
        return foe switch
        {
            Foe.Boss => 1500,
            Foe.Raider => 250,
            Foe.Pmc => 200,
            _ => 100
        };
    }

    /// <returns>What to show the player.</returns>
    public string Kill(Foe foe, bool head, float metres, double now)
    {
        var points = Worth(foe);
        var text = foe switch { Foe.Boss => Strings.Get("BOSS KILL"), Foe.Raider => Strings.Get("Raider"), Foe.Pmc => Strings.Get("PMC"), _ => Strings.Get("Scav") };
        Kills++;
        if (foe == Foe.Boss)
        {
            Bosses++;
        }

        if (head)
        {
            Headshots++;
            points += Worth(foe) / 2;
            text += Strings.Get(", headshot");
        }

        if (metres >= LongShotMetres)
        {
            points += LongShot;
            LongShots++;
            text += Strings.Format(", {0:0} m", metres);
        }

        _streak = now - _lastKill <= SecondsForStreak ? _streak + 1 : 1;
        _lastKill = now;
        BestStreak = Math.Max(BestStreak, _streak);
        if (_streak > 1)
        {
            points += Math.Min((_streak - 1) * PerStreakKill, MostStreak);
            text += Strings.Format(", {0} in a row", _streak);
        }

        return Add(points, text);
    }

    public void Fight(double seconds)
    {
        _seconds += seconds;
        _timed += Math.Min(seconds, Math.Max(0, MostSecondsPerWave - _waveSeconds));
        _waveSeconds += seconds;
    }

    public List<string> WaveCleared(int wave, bool clean)
    {
        Waves = wave;
        _waveSeconds = 0;
        var lines = new List<string> { Add(wave * PerWave, Strings.Format("Wave {0} cleared", wave)) };
        if (clean)
        {
            CleanWaves++;
            lines.Add(Add(PerCleanWave, Strings.Get("Not a scratch")));
        }

        return lines;
    }

    public Result Finish(bool survived, DateTime when, int level = 0)
    {
        return new((int)(Points * (survived ? SurvivedFactor : 1)), Waves, Kills, Headshots, Bosses, (int)_seconds, survived, when, level);
    }

    private string Add(int points, string text)
    {
        points = (int)(points * Factor);
        _earned += points;
        return $"+{points}  {text}";
    }
}

/// <summary>The ten best runs, kept in a file.</summary>
public sealed class ScoreBoard
{
    private const int Most = 10;
    private readonly string _path;

    public ScoreBoard(string path)
    {
        _path = path;
    }

    public List<Result> Load()
    {
        return File.Exists(_path) ? JsonSerializer.Deserialize<List<Result>>(File.ReadAllText(_path)) ?? new() : new();
    }

    /// <returns>The place of this run, from 1, or 0 if it is not one of the best.</returns>
    public int Add(Result result)
    {
        var best = Load().Append(result).OrderByDescending(item => item.Points).Take(Most).ToList();
        File.WriteAllText(_path + ".new", JsonSerializer.Serialize(best, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(_path + ".new", _path, true);
        return best.IndexOf(result) + 1;
    }
}
