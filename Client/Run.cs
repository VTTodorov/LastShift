using System;
using System.Collections.Generic;
using System.Linq;
using CommonAssets.Scripts.Game;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using SPTushonka.Common.Http;
using UnityEngine;

namespace LastShift;

/// <summary>The course of a run: pick a card, fight a wave, and again.</summary>
internal static class Run
{
    private const float SecondsToChoose = 45;
    private const float SecondsBeforeWave = 10;
    private const float HoldSeconds = 0.5f;
    // On 0, because 4 is for healing.
    private const int LeaveOption = 3;
    private const int RestartOption = 0;
    private const int GiveUpOption = 1;
    private const string Green = "7CC47C";
    private const string Blue = "7CA8E0";
    private const string Orange = "E0A040";
    private const string Red = "E06060";
    private const float SecondsBeforeRestart = 1;

    private enum Phase
    {
        Off,
        Waiting,
        Level,
        Choosing,
        Breather,
        Fighting,
        Victory,
        Down,
        Over
    }

    private static Phase _phase;
    private static int _wave;
    private static float _until;
    private static float _held;
    private static int _heldOption = -1;
    private static List<Card> _cards = new();
    private static bool _downHandled;
    private static bool _mustRelease;
    private static bool _won;
    private static bool _reviving;
    private static int _level;
    private static (string Title, string Text)? _downScore;

    public static bool IsOn => _phase is Phase.Level or Phase.Choosing or Phase.Breather or Phase.Fighting or Phase.Victory;

    /// <summary>From before the player is there until the raid is gone.</summary>
    public static bool OwnsRaid => _phase != Phase.Off || Coop.Hosting;

    /// <summary>Empties the character's gear for this raid, but only if the server promised to throw the raid's result away.</summary>
    public static void Prepare(Profile profile, string location)
    {
        End();
        if (location == null || !location.StartsWith("factory4", StringComparison.OrdinalIgnoreCase)
            || !RequestHandler.GetJson("/lastshift/active").Contains("yes"))
        {
            return;
        }

        Menu.Used();
        Gear.Strip(profile);
        _phase = Phase.Waiting;
        LastShiftPlugin.LogSource.LogInfo("A run is about to start.");
    }

    public static void Tick()
    {
        if (_phase == Phase.Off)
        {
            return;
        }

        var game = Singleton<AbstractGame>.Instance;
        var me = Singleton<GameWorld>.Instance?.MainPlayer;
        if (_phase == Phase.Waiting)
        {
            if (me != null && game != null && game.Status == GameStatus.Started)
            {
                Begin();
            }

            return;
        }

        if (me == null || game == null)
        {
            End();
            return;
        }

        if (_phase == Phase.Over)
        {
            return;
        }

        LegRecovery.Tick(me, Time.frameCount);
        if (_phase == Phase.Down)
        {
            TickDown(me);
            return;
        }

        if (_wave == 0)
        {
            // Some may still have been on their way when the last run ended.
            Enemies.Purge();
        }

        if (_reviving)
        {
            // Not at the blow itself, because the game was still in the middle of it.
            _reviving = false;
            Camping.Reset();
            Perks.Revive();
            Scoring.Say(Strings.Get("<color=#E0A040>SECOND LIFE</color>"));
        }

        if (me.HealthController?.IsAlive != true)
        {
            _phase = Phase.Over;
            Camping.Reset();
            Hud.HideCards();
            var score = FinishScore(false);
            Hud.ShowTitle(score?.Title ?? Strings.Get("YOUR SHIFT IS OVER"), Strings.Format("You died in wave {0}. Your own gear is safe.\n{1}", _wave, score?.Text));
            LastShiftPlugin.LogSource.LogInfo($"Died in wave {_wave}.");
            return;
        }

        Yards.Tick(me);
        Gear.Tick(me);
        HealKeys.Tick(me);
        Body.Tick(me);
        Perks.Tick(me);
        Loot.Tick(me);
        ShowMarks(me);
        Scoring.Show();
        switch (_phase)
        {
            case Phase.Level:
                TickLevel();
                break;
            case Phase.Victory:
                TickVictory(me);
                break;
            case Phase.Choosing:
                TickChoice();
                break;
            case Phase.Breather:
                Hud.ShowTitle(Strings.Format("WAVE {0}", _wave + 1)
                    + (_wave + 1 == WavePlan.Final ? Strings.Get("  -  THE LAST ONE") : WavePlan.IsBossWave(_wave + 1) ? Strings.Get("  -  BOSS") : ""),
                    Strings.Format("in {0:0}", Math.Ceiling(_until - Time.time)));
                if (Time.time >= _until)
                {
                    StartWave();
                }

                break;
            case Phase.Fighting:
                var over = Enemies.Tick();
                Perks.Killed(me, Enemies.NewDeaths);
                Loot.DropFrom(Enemies.NewDeaths, _wave);
                Scoring.Fight(me, Enemies.NewDeaths);
                Hud.ShowTitle(Strings.Format("WAVE {0}", _wave), Strings.Format("{0} left", Enemies.Left));
                if (over)
                {
                    FinishWave();
                }
                else
                {
                    // Last, because it can be what ends the run.
                    Spotter.Tick();
                    Camping.Tick(me);
                }

                break;
        }
    }

    /// <summary>The player does not really die during a run, so that there can be another one right away.</summary>
    /// <returns>Whether the player lives on.</returns>
    public static bool CatchDeath(Player player, EDamageType type)
    {
        if (OwnsRaid)
        {
            WaveCleanup.Capture(player);
        }

        if (player?.IsYourPlayer != true || (!IsOn && _phase != Phase.Down))
        {
            return false;
        }

        if (_reviving)
        {
            return true;
        }

        if (_phase != Phase.Down && Perks.UseSecondLife())
        {
            LastShiftPlugin.LogSource.LogInfo($"Second life used in wave {_wave}.");
            _reviving = true;
            return true;
        }

        if (_phase != Phase.Down)
        {
            LastShiftPlugin.LogSource.LogInfo($"Down in wave {_wave}.");
            _phase = Phase.Down;
            _downHandled = false;
            Killer.Remember(player, type);
        }

        return true;
    }

    private static void Begin()
    {
        Yards.Close();
        if (Career.Open > 0)
        {
            ChooseLevel();
        }
        else
        {
            StartRun();
        }
    }

    private static void ChooseLevel()
    {
        _phase = Phase.Level;
        _level = Career.Level;
        _heldOption = -1;
        _held = 0;
    }

    private static void StartRun()
    {
        LastShiftPlugin.LogSource.LogInfo($"New run, level {Career.Level}.");
        _won = false;
        Scoring.Start();
        if (Career.Has(Rule.Fragile))
        {
            Perks.Toughen(Levels.DamageTaken);
        }

        if (Career.Has(Rule.Cursed))
        {
            var curse = Cards.StartingCurse();
            Scoring.Say(Strings.Format("<color=#{0}>Your curse: {1}</color>\n{2}", Red, Strings.Get(curse.Name), Strings.Get(curse.Text)));
            LastShiftPlugin.Detail($"Starting curse: {curse.Name}.");
        }

        Gear.Give(Cards.StartingGear());
        Heals.After(_wave);
        Choose(Cards.FirstGuns());
    }

    /// <summary>1 and 3 go down and up, 2 starts.</summary>
    private static void TickLevel()
    {
        var cards = new List<Card>
        {
            _level == 0 ? null : new("EASIER", Green, Levels.Name(_level - 1), "One level down.", new()),
            new("THIS SHIFT", Blue, Levels.Name(_level), Levels.Describe(_level), new()),
            _level == Career.Open ? null : new("HARDER", Red, Levels.Name(_level + 1), Strings.Format("Adds:\n{0}", Levels.Text((Rule)(_level + 1))), new())
        };
        Hud.ShowTitle(Strings.Get("CHOOSE YOUR LEVEL"), _level == Career.Open && _level < Levels.Highest
            ? Strings.Format("Win at {0} to open level {1}", Levels.Name(_level).ToLowerInvariant(), _level + 1)
            : Strings.Get("Hold 2 to start"));
        var option = HeldOption(cards.Count);
        Hud.ShowCards(cards, option, _held / HoldSeconds);
        Hud.ShowList(Career.Describe(4));
        if (_held < HoldSeconds || option < 0 || cards[option] == null)
        {
            return;
        }

        _held = 0;
        if (option == 1)
        {
            // The same key would also pick the first gun.
            _mustRelease = true;
            Career.Choose(_level);
            StartRun();
        }
        else
        {
            _level += option - 1;
        }
    }

    /// <summary>After the last planned wave. The player has all the time in the world.</summary>
    private static void TickVictory(Player me)
    {
        var level = Career.Level;
        var next = Math.Min(level + 1, Levels.Highest);
        var cards = new List<Card>
        {
            new("ENDLESS", Orange, "Keep going", "Pick a card and see how far you get.\nIf you go down, you get half pay. You can leave after every boss wave.", new()),
            new(next > level ? "NEXT SHIFT" : "ONCE MORE", Blue, Levels.Name(next), Strings.Get("Take the full pay and start over right here.")
                + (next > level ? Strings.Format("\nAdds: {0}", Levels.Text((Rule)next)) : ""), new()),
            new("ENOUGH", Green, "Go home", "Leave alive with the full pay.", new())
        };
        Hud.ShowTitle(Strings.Get(level == Levels.Highest ? "YOU BEAT THE HARDEST SHIFT" : "YOU WON THE SHIFT"),
            Strings.Format("{0} beaten\n{1}", Levels.Name(level), Career.News));
        var option = HeldOption(cards.Count);
        Hud.ShowCards(cards, option, _held / HoldSeconds);
        Hud.ShowList(Career.Describe(4));
        if (option < 0 || _held < HoldSeconds)
        {
            return;
        }

        Hud.HideCards();
        _mustRelease = true;
        if (option == 0)
        {
            LastShiftPlugin.LogSource.LogInfo("Going on after the win.");
            Choose(Cards.Offer(_wave));
        }
        else if (option == 1)
        {
            var score = FinishScore(true);
            Career.Choose(next);
            Restart(me, false);
            Scoring.Say(score?.Title ?? "");
        }
        else
        {
            Leave();
        }
    }

    private static void TickDown(Player me)
    {
        Enemies.Purge();
        if (!_downHandled)
        {
            // Not at the blow itself, because the game was still in the middle of it.
            _downHandled = true;
            _downScore = FinishScore(false);
            _heldOption = -1;
            _held = 0;
            _until = Time.time + SecondsBeforeRestart;

            // Whoever goes down with a weapon key pressed has not chosen anything.
            _mustRelease = true;
            Perks.Protect();
            Camping.Reset();
            Hud.HideCards();
            Hud.ShowMarks(Array.Empty<(Vector2, string)>());
            Hud.ShowScore("");
        }

        Hud.Dim(true);
        Hud.ShowTitle(Strings.Format("YOU WENT DOWN IN WAVE {0}", _wave), _downScore == null ? "" : $"{_downScore?.Title}\n{_downScore?.Text}{(Career.News.Length > 0 ? "\n" : "")}{Career.News}");
        var cards = new List<Card>
        {
            new("AGAIN", Green, "Restart", Strings.Get("A new run right here, without loading the map again.")
                + (Career.Open > 0 ? $"\n\n{Levels.Name(Career.Level)}" : ""), new()),
            new("ENOUGH", Red, "Give up", "End the raid. Your own gear is safe.", new())
        };
        if (Career.Open > 0)
        {
            cards.Add(new("AGAIN", Blue, "Change level", "A new run right here, at a level you choose.", new()));
        }

        var option = Time.time < _until ? -1 : HeldOption(cards.Count);
        Hud.ShowList(Career.Describe(4));
        Hud.ShowCards(cards, option, _held / HoldSeconds);
        Hud.ShowKiller(Killer.Text);
        if (option < 0 || _held < HoldSeconds)
        {
            return;
        }

        Hud.Dim(false);
        Hud.HideCards();
        Hud.ShowKiller("");
        if (option != GiveUpOption)
        {
            Restart(me, option != RestartOption);
        }
        else
        {
            LastShiftPlugin.LogSource.LogInfo("Gave up.");
            _phase = Phase.Over;
            me.ActiveHealthController.Kill(EDamageType.Bullet);
        }
    }

    private static void Restart(Player me, bool chooseLevel)
    {
        LastShiftPlugin.LogSource.LogInfo("Starting over.");
        _mustRelease = true;
        _wave = 0;
        TellServer(0);
        Enemies.Reset();
        Perks.Reset();
        Perks.Unprotect();
        Loot.Clear();
        Spotter.Reset();
        Killer.Reset();
        Cards.Reset();
        Heals.Reset();
        HealKeys.Reset();
        Gear.StartOver(me);
        if (chooseLevel)
        {
            ChooseLevel();
        }
        else
        {
            StartRun();
        }
    }

    /// <summary>Also counts how long it is held.</summary>
    private static int HeldOption(int count)
    {
        var option = -1;
        for (var i = 0; i < count; i++)
        {
            if (Input.GetKey(i == LeaveOption ? KeyCode.Alpha0 : KeyCode.Alpha1 + i))
            {
                option = i;
            }
        }

        // Or the key that starts a new run would also pick its first gun.
        _mustRelease &= option >= 0;
        if (_mustRelease)
        {
            option = -1;
        }

        _held = option >= 0 && option == _heldOption ? _held + Time.deltaTime : 0;
        _heldOption = option;
        return option;
    }

    private static void TellServer(int wave)
    {
        try
        {
            RequestHandler.PostJson("/lastshift/wave", $"{{\"Wave\":{wave}}}");
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"The server did not hear about wave {wave}, so the pay may be wrong. {exception.Message}");
        }
    }

    private static void ShowMarks(Player me)
    {
        var camera = Camera.main;
        var marks = new List<(Vector2, string)>();
        if (camera != null)
        {
            foreach (var (where, text) in Spotter.Marks(me).Concat(Loot.Marks()))
            {
                var place = camera.WorldToViewportPoint(where);
                if (place.z > 0)
                {
                    marks.Add((new Vector2(place.x, place.y), text));
                }
            }
        }

        Hud.ShowMarks(marks);
    }

    private static void StartWave()
    {
        _wave++;
        _phase = Phase.Fighting;
        Loot.ClearBodies();
        WaveCleanup.AfterBodies();
        Spotter.Reset();
        var pmc = Singleton<GameWorld>.Instance.MainPlayer.Side == EPlayerSide.Usec ? "pmcBEAR" : "pmcUSEC";
        var wave = WavePlan.Build(_wave, pmc, Career.Level, Perks.Has(Perk.Overtime), Perks.Has(Perk.Hunted));
        LastShiftPlugin.LogSource.LogInfo($"Wave {_wave}: {string.Join(", ", wave)}.");
        if (Coop.Client == null)
            Enemies.Send(wave);
        else
            Coop.Client.StartWave(_wave, Career.Level, Perks.Has(Perk.Overtime), Perks.Has(Perk.Hunted),
                Perks.Has(Perk.Executioner), Perks.Has(Perk.Shockwave));
        Perks.Heal();
        Scoring.WaveStarts(Singleton<GameWorld>.Instance.MainPlayer);
    }

    private static void FinishWave()
    {
        LastShiftPlugin.Detail($"Wave {_wave} is over.");
        Spotter.Reset();
        Camping.Reset();
        Scoring.WaveCleared(_wave);
        Loot.WaveCleared(_wave);
        TellServer(_wave);
        Perks.WaveCleared(Singleton<GameWorld>.Instance.MainPlayer);
        Gear.Restock();
        Heals.After(_wave);
        if (_wave == WavePlan.Final)
        {
            _won = true;
            _phase = Phase.Victory;
            _mustRelease = true;
            _heldOption = -1;
            _held = 0;
            Scoring.Won();
        }
        else
        {
            Choose(Cards.Offer(_wave));
        }
    }

    private static void Choose(List<Card> cards)
    {
        _cards = cards;
        _phase = Phase.Choosing;
        _until = Time.time + SecondsToChoose;
        _heldOption = -1;
        _held = 0;
        foreach (var card in cards)
        {
            Gear.Load(card.Items);
        }

        LastShiftPlugin.Detail($"Offered: {string.Join(", ", cards.ConvertAll(card => card.Name))}.");
    }

    private static void TickChoice()
    {
        var mayLeave = _wave > 0 && WavePlan.IsBossWave(_wave);
        var title = _wave == 0 ? Strings.Get("PICK YOUR FIRST GUN") : Strings.Format("WAVE {0} CLEARED", _wave);
        var hint = mayLeave ? Strings.Get("Pick a card and go on, or hold 0 to leave with double pay") : Strings.Format("Pick a card  -  {0:0}", Math.Ceiling(_until - Time.time));
        Hud.ShowTitle(title, Strings.Format("{0}  -  Heals on 4, 5, 6: {1}", hint, Heals.Text));

        // Someone who may leave can think about it for as long as they want.
        if (mayLeave)
        {
            _until = Time.time + SecondsToChoose;
        }

        var option = HeldOption(mayLeave ? LeaveOption + 1 : _cards.Count);
        Hud.ShowCards(_cards, option, _held / HoldSeconds);
        Hud.ShowList(_wave == 0 ? Career.Describe(4) : Cards.Collection.Length == 0 ? "" : Strings.Get("<b>YOUR PERKS</b>\n") + Cards.Collection);
        if (_held >= HoldSeconds)
        {
            if (option == LeaveOption)
            {
                Leave();
                return;
            }

            if (option < _cards.Count)
            {
                Take(_cards[option]);
            }
        }
        else if (Time.time >= _until)
        {
            Take(_cards[UnityEngine.Random.Range(0, _cards.Count)]);
        }
    }

    private static void Take(Card card)
    {
        LastShiftPlugin.Detail($"Picked: {card.Name}.");
        Hud.HideCards();
        _phase = Phase.Breather;
        _until = Time.time + SecondsBeforeWave;
        Gear.Give(card.Items);
        card.Taken?.Invoke();
        Cards.Remember(card);
    }

    private static void Leave()
    {
        var me = Singleton<GameWorld>.Instance.MainPlayer;
        string exit = null;
        foreach (var point in ExfiltrationController.Instance.EligiblePoints(me.Profile))
        {
            exit = point.Settings.Name;
            break;
        }

        _phase = Phase.Over;
        Hud.HideCards();
        var score = FinishScore(true);
        if (_won)
        {
            Career.Choose(Career.Level + 1);
        }

        Hud.ShowTitle(score?.Title ?? Strings.Get("SHIFT DONE"), Strings.Format("You survived {0} waves.\n{1}", _wave, score?.Text) + $"\n{Career.News}");
        LastShiftPlugin.LogSource.LogInfo($"Leaving after wave {_wave} through {exit}.");
        if (Coop.Client != null)
            Coop.Client.Leave(me.ProfileId, exit);
        else
            Singleton<AbstractGame>.Instance.TryCast<LocalGame>().Stop(me.ProfileId, ExitStatus.Survived, exit, 0);
    }

    /// <summary>Shown again in the menu, where there is time to read it.</summary>
    private static (string Title, string Text)? FinishScore(bool survived)
    {
        var score = Scoring.Finish(survived);
        if (score != null)
        {
            Menu.ShowScore(score.Value.Title, score.Value.Text);
        }

        return score;
    }

    internal static void End()
    {
        if (_phase != Phase.Off)
        {
            Camping.Reset();
            Hud.HideAll();
            FinishScore(false);
        }

        Yards.Open();
        _phase = Phase.Off;
        _reviving = _won = false;
        _wave = 0;
        _cards = new();
        WaveCleanup.EndRaid();
        Enemies.Reset();
        Perks.Reset();
        Gear.Reset();
        Cards.Reset();
        Loot.Reset();
        Spotter.Reset();
        Killer.Reset();
        Heals.Reset();
        HealKeys.Reset();
    }
}
