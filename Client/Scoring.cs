using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using EFT;
using SPTushonka.Common.Http;
using UnityEngine;

namespace LastShift;

/// <summary>Feeds the score of the current run from the game, and shows it.</summary>
internal static class Scoring
{
    private const float LineSeconds = 5;
    private const int MostLines = 5;
    private const float ScratchHealth = 1;

    private static readonly ScoreBoard Board = new(Path.Combine(BepInEx.Paths.ConfigPath, "LastShift.scores.json"));
    private static readonly List<(string Text, float Until)> Lines = new();
    private static Score _score;
    private static float _health;
    private static bool _clean;
    private static int _best;
    private static bool _pistolBoss;

    public static void Start()
    {
        _score = new() { Factor = Levels.Factor(Career.Level) };
        _pistolBoss = false;
        Career.RunStarts();
        _best = Best()?.Points ?? 0;
        Lines.Clear();
    }

    public static Result Best()
    {
        return All().FirstOrDefault();
    }

    /// <summary>The best runs, best first.</summary>
    public static List<Result> All()
    {
        try
        {
            return Board.Load();
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"Could not read the best scores. {exception.Message}");
            return new();
        }
    }

    public static void WaveStarts(Player me)
    {
        _clean = true;
        _health = Health(me);
    }

    public static void Fight(Player me, IReadOnlyList<Death> deaths)
    {
        _score.Fight(Time.deltaTime);
        var health = Health(me);
        _clean &= health > _health - ScratchHealth;
        _health = health;
        foreach (var death in deaths)
        {
            var line = death.ByPlayer ? _score.Kill(FoeOf(death.Role), death.Head, death.Metres, Time.time) : null;
            LastShiftPlugin.Detail($"Death: {death}. {line ?? "Not by the player, no points."}");
            if (line != null)
            {
                Say(line);
                Career.Killed();
                _pistolBoss |= FoeOf(death.Role) == Foe.Boss && Cards.Gun?.Pistol == true;
                Career.Check(FactsNow());
            }
        }
    }

    /// <summary>The last planned wave is over.</summary>
    public static void Won()
    {
        Career.Won();
        Career.Check(FactsNow() with { WonLevel = Career.Level });
    }

    private static Facts FactsNow()
    {
        return new(_score.Waves, _score.Headshots, _score.Bosses, _score.BestStreak, _score.LongShots, _score.CleanWaves, _pistolBoss);
    }

    public static void WaveCleared(int wave)
    {
        _score.WaveCleared(wave, _clean).ForEach(Say);
        Career.Check(FactsNow());
    }

    public static void Show()
    {
        if (_score == null)
        {
            return;
        }

        Lines.RemoveAll(line => Time.time >= line.Until);
        var record = _best > 0 && _score.Points > _best ? Strings.Get("<color=#E0A040>NEW BEST</color>") : _best > 0 ? Strings.Format("Best {0:N0}", _best) : "";
        Hud.ShowScore($"<size=30><b>{_score.Points:N0}</b></size>\n<size=16>{record}</size>\n{string.Join("\n", Lines.Select(line => line.Text))}");
    }

    /// <summary>Counts once per run, however it ends.</summary>
    /// <returns>A headline and the details, or nothing if there is no run to count.</returns>
    public static (string Title, string Text)? Finish(bool survived)
    {
        if (_score == null)
        {
            return null;
        }

        var result = _score.Finish(survived, DateTime.Now, Career.Level);
        Career.Save();
        _score = null;
        if (result.Points == 0)
        {
            return null;
        }

        var place = 0;
        try
        {
            place = Board.Add(result);
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"Could not save the score. {exception.Message}");
        }

        LastShiftPlugin.LogSource.LogInfo($"Score: {result}, place {place}.");
        var pay = Report(result);
        var rank = place == 1 ? Strings.Get("  -  NEW BEST") : place > 1 ? Strings.Format("  -  number {0} of your best", place) : "";
        return (Strings.Format("SCORE {0:N0}{1}", result.Points, rank),
            (result.Level > 0 ? Strings.Format("Level {0}, ", result.Level) : "") +
            Strings.Format("{0} waves, {1} kills, {2} headshots, {3} bosses, {4}:{5:00} of fighting{6}\n{7}",
                result.Waves, result.Kills, result.Headshots, result.Bosses, result.Seconds / 60, result.Seconds % 60,
                survived ? Strings.Get(", +25% for leaving alive") : "", pay));
    }

    /// <summary>The server pays by mail, right away, so that a restart pays for the run before it.</summary>
    private static string Report(Result result)
    {
        try
        {
            var answer = RequestHandler.PostJson("/lastshift/score",
                $"{{\"Points\":{result.Points},\"Waves\":{result.Waves},\"Kills\":{result.Kills},\"Language\":\"{(Strings.Russian ? "ru" : "en")}\",\"Survived\":{(result.Survived ? "true" : "false")}}}");
            var paid = answer.Trim('"').Split(' ');
            if (paid.Length == 2 && paid[0] == "paid" && int.TryParse(paid[1], out var roubles))
            {
                LastShiftPlugin.LogSource.LogInfo($"Paid {roubles} roubles.");
                return Strings.Format("<color=#7CC47C>{0:N0} roubles from the Shift Foreman, in your messages</color>", roubles);
            }

            throw new InvalidOperationException($"The server answered \"{answer}\".");
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"The run was not paid. {exception.Message}");
            return Strings.Get("The pay could not be sent");
        }
    }

    public static void Multiply(double factor)
    {
        _score.Factor *= factor;
    }

    public static void Say(string line)
    {
        Lines.Add((line, Time.time + LineSeconds));
        if (Lines.Count > MostLines)
        {
            Lines.RemoveAt(0);
        }
    }

    private static float Health(Player me)
    {
        return me.HealthController.GetBodyPartHealth(EBodyPart.Common).Current;
    }

    private static Foe FoeOf(WildSpawnType role)
    {
        return role switch
        {
            WildSpawnType.pmcBEAR or WildSpawnType.pmcUSEC => Foe.Pmc,
            WildSpawnType.pmcBot => Foe.Raider,
            _ when role.ToString().StartsWith("boss") => Foe.Boss,
            _ => Foe.Scav
        };
    }
}
