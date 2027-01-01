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
    private const float SecondsArmed = 4;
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
    private const float SecondsToJoin = 20;
    private const float SecondsBetweenHandsChecks = 0.5f;

    // The others leave first, or they would be thrown out.
    private const float SecondsToLeave = 1.5f;
    private const float MostSecondsToLeave = 12;

    private enum Phase
    {
        Off,
        Waiting,

        // In somebody else's run, until they say how it stands.
        Joining,
        Level,
        Choosing,

        // Done, but not everyone in the team is.
        Picked,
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

    // For a team. The first run is 1.
    private static int _run;
    private static int _ready = -1;
    private static bool _lying;
    private static bool _mustLieDown;
    private static float _nextHandsCheck;
    private static bool _leaving;
    private static bool _survived;
    private static float _leaveFrom;
    private static (string Title, string Text)? _downScore;

    public static bool IsOn => _phase is Phase.Level or Phase.Choosing or Phase.Picked or Phase.Breather or Phase.Fighting or Phase.Victory;

    /// <summary>Down, while the rest of the team goes on.</summary>
    public static bool IsLying => _lying || _phase == Phase.Down;

    /// <summary>From before the player is there until the raid is gone.</summary>
    public static bool OwnsRaid => _phase != Phase.Off;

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

        Hands.Tick(me);
        if (Team.InRaid)
        {
            TeamGear.Tick(me);
            TellTeam();
        }

        if (_phase == Phase.Over)
        {
            if (_leaving && Time.time >= _leaveFrom && (Team.IsGuest || !Team.HasConnections || Time.time >= _leaveFrom + MostSecondsToLeave))
            {
                _leaving = false;
                Team.Stop(_survived);
            }

            return;
        }

        if (_phase == Phase.Joining)
        {
            Hud.ShowTitle("JOINING THE SHIFT", Team.State != null ? "The host is choosing the level"
                : Time.time < _until ? "" : "The host is not playing Last Shift. Your own gear is safe, and nothing that happens here counts.");
            Follow(me);
            return;
        }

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
            Scoring.Say("<color=#E0A040>SECOND LIFE</color>");
        }

        if (_lying)
        {
            TickLying(me);
        }

        if (me.HealthController?.IsAlive != true)
        {
            _phase = Phase.Over;
            Camping.Reset();
            Hud.HideCards();
            var score = FinishScore(false);
            Hud.ShowTitle(score?.Title ?? "YOUR SHIFT IS OVER", $"You died in wave {_wave}. Your own gear is safe.\n{score?.Text}");
            LastShiftPlugin.LogSource.LogInfo($"Died in wave {_wave}.");
            return;
        }

        Yards.Tick(me);
        Gear.Tick(me);
        if (!_lying)
        {
            HealKeys.Tick(me);
        }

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
            case Phase.Picked:
                TickPicked();
                break;
            case Phase.Breather:
                if (IsUnarmed)
                {
                    _until = Math.Max(_until, Time.time + SecondsArmed);
                }

                Hud.ShowTitle($"WAVE {_wave + 1}{(_wave + 1 == WavePlan.Final ? "  -  THE LAST ONE" : WavePlan.IsBossWave(_wave + 1) ? "  -  BOSS" : "")}", $"in {Math.Ceiling(_until - Time.time):0}");
                if (Time.time >= _until && !Team.IsGuest)
                {
                    StartWave();
                }

                break;
            case Phase.Fighting:
                var over = false;
                if (Team.IsGuest)
                {
                    Enemies.Watch();
                }
                else
                {
                    over = Enemies.Tick();
                }

                Perks.Killed(me, Enemies.NewDeaths);
                Loot.DropFrom(Enemies.NewDeaths, _wave);
                Scoring.Fight(me, Enemies.NewDeaths);
                Hud.ShowTitle($"WAVE {_wave}", $"{Enemies.Left} left");
                if (over)
                {
                    FinishWave();
                }
                else if (_lying)
                {
                    if (!Team.IsGuest && Team.OthersDown(_run))
                    {
                        AllDown();
                    }
                }
                else
                {
                    // Last, because it can be what ends the run.
                    Spotter.Tick();
                    Camping.Tick(me);
                }

                break;
        }

        // After the last deaths of a wave were counted.
        if (Team.IsGuest)
        {
            Follow(me);
        }
    }

    private static void TellTeam()
    {
        Team.Tell(new MemberStatus(_run, IsUnarmed ? -1 : _ready, IsLying, Perks.Has(Perk.Overtime), Perks.Has(Perk.Hunted)));
        TeamPhase? phase = _phase switch
        {
            Phase.Level => TeamPhase.Level,
            Phase.Choosing or Phase.Picked => TeamPhase.Choosing,
            Phase.Breather => TeamPhase.Breather,
            Phase.Fighting => TeamPhase.Fighting,
            Phase.Victory => TeamPhase.Victory,
            Phase.Down => TeamPhase.Down,
            Phase.Over => TeamPhase.Leaving,
            _ => null
        };
        if (phase != null)
        {
            Team.Tell(new TeamState(_run, phase.Value, _wave, Career.Level, Math.Max(0, _until - Time.time), Enemies.Left, _survived));
        }
    }

    /// <summary>Does what the host's run has done since the last look, one step at a time.</summary>
    private static void Follow(Player me)
    {
        var state = Team.State;
        if (state == null || _phase == Phase.Over)
        {
            return;
        }

        switch (state.Phase)
        {
            case TeamPhase.Leaving:
                Leave(state.Survived);
                return;
            case TeamPhase.Level:
                return;
            case TeamPhase.Down:
                if (state.Run == _run && _phase != Phase.Down)
                {
                    AllDown();
                }

                return;
        }

        if (state.Run != _run)
        {
            JoinRun(me, state);
        }
        else if (_phase == Phase.Fighting && (state.Phase != TeamPhase.Fighting || _wave < state.Wave))
        {
            FinishWave();
        }
        else if (_phase == Phase.Victory && state.Phase != TeamPhase.Victory)
        {
            Hud.HideCards();
            _mustRelease = true;
            Choose(Cards.Offer(_wave));
        }
        else if (_phase == Phase.Choosing && state.Phase is TeamPhase.Breather or TeamPhase.Fighting)
        {
            TakeAny();
        }
        else if (_phase == Phase.Picked && state.Phase == TeamPhase.Breather)
        {
            StartBreather(state.Seconds);
        }
        else if (_phase is Phase.Picked or Phase.Breather && state.Phase == TeamPhase.Fighting)
        {
            _wave = state.Wave - 1;
            StartWave();
        }
    }

    private static void JoinRun(Player me, TeamState state)
    {
        if (_run != 0)
        {
            FinishScore(_won);
            CleanUp(me);
        }
        else
        {
            Perks.Unprotect();
        }

        // Whoever died before is not for this player.
        Team.TakeDeaths();
        _run = state.Run;
        _wave = state.Phase == TeamPhase.Fighting ? state.Wave - 1 : state.Wave;
        _mustRelease = true;
        Career.Follow(state.Level);
        StartRun();
    }

    /// <summary>The first look after the blow that brought the player down, and every one until they are up again.</summary>
    private static void TickLying(Player me)
    {
        if (_mustLieDown)
        {
            // Not at the blow itself, because the game was still in the middle of it.
            _mustLieDown = false;
            Team.ForgetHelp();
            Perks.Protect();
            Camping.Reset();
            SetLying(me, true);
            _nextHandsCheck = Time.time + SecondsBetweenHandsChecks;
        }
        else if (Time.time >= _nextHandsCheck)
        {
            // The weapon keys and the one for standing up still work.
            _nextHandsCheck = Time.time + SecondsBetweenHandsChecks;
            LieDown(me);
            if (!Hands.AreEmpty(me))
            {
                Hands.Empty(me);
            }
        }

        var help = Team.Help(me);
        if (help >= 1)
        {
            GetUp(me);
            Scoring.Say("<color=#7CC47C>Back on your feet</color>");
            return;
        }

        Hud.ShowWarning($"<color=#FF5050><b>YOU ARE DOWN</b></color>\n{(help > 0 ? $"A teammate is getting you up: {help * 100:0}%" : "A teammate can get you up by standing next to you. Otherwise you are back after this wave.")}");
    }

    private static void GetUp(Player me)
    {
        if (!_lying)
        {
            return;
        }

        _lying = false;
        if (_mustLieDown)
        {
            _mustLieDown = false;
        }
        else
        {
            SetLying(me, false);
        }

        Hud.ShowWarning("");
        Killer.Reset();
        Perks.Revive();
        LastShiftPlugin.LogSource.LogInfo("Up again.");
    }

    /// <summary>In a tight spot there is no room to lie, so they crouch there.</summary>
    private static void LieDown(Player me)
    {
        me.MovementContext.SetPoseLevel(0, true);
        me.MovementContext.IsInPronePose = true;
    }

    private static void SetLying(Player me, bool lying)
    {
        var body = me.CharacterController?.TryCast<SimpleCharacterController>();
        if (body != null)
        {
            body.IsMoveIgnored = lying;
        }

        me.MovementContext.IsAxesIgnored = lying;
        if (lying)
        {
            LieDown(me);
            me.TrySaveLastItemInHands();
            Hands.Empty(me);
        }
        else
        {
            me.MovementContext.IsInPronePose = false;
            me.MovementContext.SetPoseLevel(1, true);
            Hands.TakeLast(me);
        }
    }

    /// <summary>Nobody is left to get anyone up.</summary>
    private static void AllDown()
    {
        LastShiftPlugin.LogSource.LogInfo($"Everyone is down in wave {_wave}.");
        if (_lying && !_mustLieDown)
        {
            SetLying(Singleton<GameWorld>.Instance.MainPlayer, false);
        }

        _lying = _mustLieDown = false;
        Hud.ShowWarning("");
        _phase = Phase.Down;
        _downHandled = false;
    }

    /// <summary>The player does not really die during a run, so that there can be another one right away.</summary>
    /// <returns>Whether the player lives on.</returns>
    public static bool CatchDeath(Player player, EDamageType type)
    {
        if (player?.IsYourPlayer != true || (!IsOn && _phase is not (Phase.Down or Phase.Joining)))
        {
            return false;
        }

        if (_reviving || _lying || _phase == Phase.Joining)
        {
            return true;
        }

        if (_phase != Phase.Down && Perks.UseSecondLife())
        {
            LastShiftPlugin.LogSource.LogInfo($"Second life used in wave {_wave}.");
            _reviving = true;
            return true;
        }

        if (_phase != Phase.Down && Team.IsShared)
        {
            LastShiftPlugin.LogSource.LogInfo($"Down in wave {_wave}, the team goes on.");
            if (_phase == Phase.Fighting)
            {
                Killer.Remember(player, type);
                _lying = _mustLieDown = true;
            }
            else
            {
                // Between two waves there is nothing to lose.
                _reviving = true;
            }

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
        if (Team.IsGuest)
        {
            _phase = Phase.Joining;
            _until = Time.time + SecondsToJoin;
            Perks.Protect();
        }
        else if (Career.Open > 0)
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
        _ready = -1;
        if (!Team.IsGuest)
        {
            _run++;
        }

        _won = false;
        Scoring.Start();
        if (Career.Has(Rule.Fragile))
        {
            Perks.Toughen(Levels.DamageTaken);
        }

        if (Career.Has(Rule.Cursed))
        {
            var curse = Cards.StartingCurse();
            Scoring.Say($"<color=#{Red}>Your curse: {curse.Name}</color>\n{curse.Text}");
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
            _level == Career.Open ? null : new("HARDER", Red, Levels.Name(_level + 1), $"Adds:\n{Levels.Text((Rule)(_level + 1))}", new())
        };
        Hud.ShowTitle("CHOOSE YOUR LEVEL", _level == Career.Open && _level < Levels.Highest ? $"Win at {Levels.Name(_level).ToLowerInvariant()} to open level {_level + 1}" : "Hold 2 to start");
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
        if (Team.IsGuest)
        {
            Hud.ShowTitle("YOU WON THE SHIFT", $"{Levels.Name(Career.Level)} beaten\n{Career.News}\nThe host decides how it goes on");
            return;
        }

        var level = Career.Level;
        var next = Math.Min(level + 1, Levels.Highest);
        var cards = new List<Card>
        {
            new("ENDLESS", Orange, "Keep going", "Pick a card and see how far you get.\nIf you go down, you get half pay. You can leave after every boss wave.", new()),
            new(next > level ? "NEXT SHIFT" : "ONCE MORE", Blue, Levels.Name(next), $"Take the full pay and start over right here.{(next > level ? $"\nAdds: {Levels.Text((Rule)next)}" : "")}", new()),
            new("ENOUGH", Green, "Go home", "Leave alive with the full pay.", new())
        };
        Hud.ShowTitle(level == Levels.Highest ? "YOU BEAT THE HARDEST SHIFT" : "YOU WON THE SHIFT", $"{Levels.Name(level)} beaten\n{Career.News}");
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
            Leave(true);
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
        Hud.ShowTitle($"YOU WENT DOWN IN WAVE {_wave}", _downScore == null ? "" : $"{_downScore?.Title}\n{_downScore?.Text}{(Career.News.Length > 0 ? "\n" : "")}{Career.News}{(Team.IsGuest ? "\nThe host decides how it goes on" : "")}");
        if (Team.IsGuest)
        {
            Hud.ShowKiller(Killer.Text);
            Follow(me);
            return;
        }

        var cards = new List<Card>
        {
            new("AGAIN", Green, "Restart", $"A new run right here, without loading the map again.{(Career.Open > 0 ? $"\n\n{Levels.Name(Career.Level)}" : "")}", new()),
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
        else if (Team.InRaid)
        {
            LastShiftPlugin.LogSource.LogInfo("Gave up.");
            Leave(false);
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
        CleanUp(me);
        if (chooseLevel)
        {
            ChooseLevel();
        }
        else
        {
            StartRun();
        }
    }

    /// <summary>What the last run left behind, when there is another one in the same raid.</summary>
    private static void CleanUp(Player me)
    {
        GetUp(me);
        Hud.Dim(false);
        Hud.HideCards();
        Hud.ShowKiller("");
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
            foreach (var (where, text) in Spotter.Marks(me).Concat(Loot.Marks()).Concat(Team.Marks(me)))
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
        // First, because the gore mod still has to find its bodies.
        Stains.Clear();
        Loot.ClearBodies();
        Spotter.Reset();
        var pmc = Singleton<GameWorld>.Instance.MainPlayer.Side == EPlayerSide.Usec ? "pmcBEAR" : "pmcUSEC";
        if (Team.IsGuest)
        {
            LastShiftPlugin.LogSource.LogInfo($"Wave {_wave}, run by the host.");
            Enemies.WatchWave();
        }
        else
        {
            var overtime = Perks.Has(Perk.Overtime) || Team.OthersHave(_run, member => member.Overtime);
            var hunted = Perks.Has(Perk.Hunted) || Team.OthersHave(_run, member => member.Hunted);
            var wave = WavePlan.ForTeam(WavePlan.Build(_wave, pmc, Career.Level, overtime, hunted), Team.Size);
            LastShiftPlugin.LogSource.LogInfo($"Wave {_wave} for {Team.Size}: {string.Join(", ", wave)}.");
            Enemies.Send(wave);
        }

        Perks.Heal();
        Scoring.WaveStarts(Singleton<GameWorld>.Instance.MainPlayer);
    }

    private static void FinishWave()
    {
        LastShiftPlugin.Detail($"Wave {_wave} is over.");
        GetUp(Singleton<GameWorld>.Instance.MainPlayer);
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
        var noHurry = _wave > 0 && WavePlan.IsBossWave(_wave);
        var mayLeave = noHurry && !Team.IsGuest;
        var title = _wave == 0 ? "PICK YOUR FIRST GUN" : $"WAVE {_wave} CLEARED";
        var hint = mayLeave ? "Pick a card and go on, or hold 0 to leave with double pay" : noHurry ? "Pick a card" : $"Pick a card  -  {Math.Ceiling(_until - Time.time):0}";
        Hud.ShowTitle(title, $"{hint}  -  Heals on 4, 5, 6: {Heals.Text}");

        // Someone who may leave can think about it for as long as they want, and the others with them.
        if (noHurry)
        {
            _until = Time.time + SecondsToChoose;
        }

        var option = HeldOption(mayLeave ? LeaveOption + 1 : _cards.Count);
        Hud.ShowCards(_cards, option, _held / HoldSeconds);
        Hud.ShowList(_wave == 0 ? Career.Describe(4) : Cards.Collection.Length == 0 ? "" : $"<b>YOUR PERKS</b>\n{Cards.Collection}");
        if (_held >= HoldSeconds)
        {
            if (option == LeaveOption)
            {
                Leave(true);
                return;
            }

            if (option < _cards.Count)
            {
                Take(_cards[option]);
            }
        }
        else if (Time.time >= _until)
        {
            TakeAny();
        }
    }

    private static void TakeAny()
    {
        Take(_cards[UnityEngine.Random.Range(0, _cards.Count)]);
    }

    /// <summary>The first gun can take a while to load, and nobody should meet the first wave with a knife.</summary>
    private static bool IsUnarmed => _wave == 0 && _ready == 0 && Gear.IsBusy;

    private static void TickPicked()
    {
        Hud.ShowTitle("WAITING FOR YOUR TEAM", Team.ReadyText(_run, _wave));
        if (!Team.IsGuest && (Time.time >= _until || Team.AllReady(_run, _wave)))
        {
            StartBreather(SecondsBeforeWave);
        }
    }

    private static void StartBreather(float seconds)
    {
        _phase = Phase.Breather;
        _until = Time.time + seconds;
    }

    private static void Take(Card card)
    {
        LastShiftPlugin.Detail($"Picked: {card.Name}.");
        Hud.HideCards();
        _ready = _wave;
        if (Team.IsShared)
        {
            _phase = Phase.Picked;
        }
        else
        {
            StartBreather(SecondsBeforeWave);
        }

        Gear.Give(card.Items);
        card.Taken?.Invoke();
        Cards.Remember(card);
    }

    private static void Leave(bool survived)
    {
        var me = Singleton<GameWorld>.Instance.MainPlayer;
        _phase = Phase.Over;
        Hud.HideCards();
        Hud.Dim(false);
        Hud.ShowKiller("");
        GetUp(me);
        var score = FinishScore(survived);
        if (_won && !Team.IsGuest)
        {
            Career.Choose(Career.Level + 1);
        }

        if (Team.InRaid)
        {
            Perks.Protect();
            Hud.ShowTitle(score?.Title ?? (survived ? "SHIFT DONE" : "YOUR SHIFT IS OVER"), $"{score?.Text}\n{Career.News}");
            LastShiftPlugin.LogSource.LogInfo($"Leaving after wave {_wave} with the team.");
            _survived = survived;
            _leaving = true;
            _leaveFrom = Time.time + SecondsToLeave;
            return;
        }

        var game = Singleton<AbstractGame>.Instance.TryCast<LocalGame>();
        string exit = null;
        foreach (var point in ExfiltrationController.Instance.EligiblePoints(me.Profile))
        {
            exit = point.Settings.Name;
            break;
        }

        Hud.ShowTitle(score?.Title ?? "SHIFT DONE", $"You survived {_wave} waves.\n{score?.Text}\n{Career.News}");
        LastShiftPlugin.LogSource.LogInfo($"Leaving after wave {_wave} through {exit}.");
        game.Stop(me.ProfileId, ExitStatus.Survived, exit, 0);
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

    private static void End()
    {
        if (_phase != Phase.Off)
        {
            Camping.Reset();
            Hud.HideAll();
            FinishScore(false);
        }

        Yards.Open();
        _phase = Phase.Off;
        _reviving = _won = _lying = _mustLieDown = _leaving = _survived = false;
        _run = 0;
        _ready = -1;
        Career.Follow(null);
        Team.Reset();
        _wave = 0;
        _cards = new();
        Enemies.Reset();
        Perks.Reset();
        Gear.Reset();
        Hands.Reset();
        Cards.Reset();
        Loot.Reset();
        Spotter.Reset();
        Killer.Reset();
        Heals.Reset();
        HealKeys.Reset();
    }
}
