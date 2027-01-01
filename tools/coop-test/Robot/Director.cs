using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InputSystem;
using EFT.UI;
using Fika.Core.Main.Utils;
using Fika.Core.UI.Custom;
using JsonType;
using UnityEngine;

namespace LastShift.Robot;

/// <summary>
/// The course of a test. Both robots go through the same steps, and look at each other's state instead of a clock.
/// </summary>
internal static class Director
{
    private static readonly string[] Dogtags = { "6662e9f37fa79a6d83730fa0" };
    private static readonly Stack<IEnumerator> Steps = new();
    private static bool _host;
    private static bool _finished;
    private static bool _mayFight = true;
    private static bool _mayHelp = true;
    private static float _nextSave;
    private static float _nextLook;
    private static float _nextPush;
    private static float _waveStarted;
    private static float _longest;
    private static string _step = "starting";
    private static string _where = "";
    private static Snapshot _other;
    private static int _frames;
    private static float _framesFrom;
    private static float _fps;

    public static string Where => $"{_step}, {_where}";

    public static void Start(bool host)
    {
        _host = host;
        Steps.Push(Course());
    }

    public static void Tick()
    {
        if (_finished)
        {
            return;
        }

        try
        {
            Look();
            _longest = Mathf.Max(_longest, Time.unscaledDeltaTime);
            if (Mod.Phase != "Fighting")
            {
                _waveStarted = Time.time;
                _longest = Mod.Phase == "Breather" ? 0 : _longest;
            }
            else if (!Mod.IsLying)
            {
                Play();
            }

            var step = Steps.Peek();
            if (!step.MoveNext())
            {
                Steps.Pop();
                if (Steps.Count == 0)
                {
                    Finish();
                }
            }
            else if (step.Current is IEnumerator inner)
            {
                Steps.Push(inner);
            }
        }
        catch (GiveUpException exception)
        {
            Report.Check(exception.Message, false);
            Finish();
        }
        catch (Exception exception)
        {
            Report.Check($"The robot itself failed while {_step}: {exception}", false);
            Finish();
        }
    }

    private static void Finish()
    {
        _finished = true;
        KeyPatch.Held = null;
        Report.Say("The end.");
        Report.Done();
        Application.Quit();
    }

    /// <summary>A few times per second: quiet, slow, and tell the other one how it stands.</summary>
    private static void Look()
    {
        _frames++;
        if (Time.unscaledTime < _nextSave)
        {
            return;
        }

        _nextSave = Time.unscaledTime + 0.25f;
        AudioListener.volume = 0;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 45;
        Application.runInBackground = true;
        if (Time.unscaledTime - _framesFrom > 2)
        {
            _fps = _frames / (Time.unscaledTime - _framesFrom);
            (_frames, _framesFrom) = (0, Time.unscaledTime);
        }

        var state = new Snapshot { Step = _step, Phase = Mod.Phase, Run = Mod.Run, Wave = Mod.Wave, At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Fps = _fps };
        _where = $"{state.Phase} {state.Wave}";
        var me = Body.Me;
        if (me != null && state.Phase != "Off")
        {
            state.Id = me.ProfileId;
            state.Level = Mod.Level;
            state.Left = Mod.Left;
            state.EnemiesSeen = Mod.Hostile.Count;
            state.Lying = Mod.IsLying;
            state.Hands = Body.Hands(me);
            state.Health = Body.Health(me);
            state.Place = new[] { me.Position.x, me.Position.y, me.Position.z };
            state.Gear = Body.Gear(me);
            var mate = Mod.Mates.FirstOrDefault();
            if (mate != null)
            {
                state.MatePlace = new[] { mate.Position.x, mate.Position.y, mate.Position.z };
                state.MateGear = Body.Gear(mate);
            }
        }

        Report.Save(state);
        _other = Report.Other() ?? _other;
        if (Time.unscaledTime >= _nextLook)
        {
            _nextLook = Time.unscaledTime + 10;
            if (_step == "menu")
            {
                ScreenCapture.CaptureScreenshot(Report.FileFor("menu.png"));
            }

            Report.SaveErrors();
        }
    }

    private static void Play()
    {
        if (_mayHelp && _other?.Lying == true)
        {
            Body.Release();
            if (Mod.Mates.FirstOrDefault() is { } mate && Vector3.Distance(mate.Position, Body.Me.Position) > 1.5f)
            {
                Body.Me.Teleport(mate.Position + Vector3.up * 0.1f, true);
            }
        }
        else if (_mayFight)
        {
            Body.Fight(true);
        }
        else
        {
            Body.Release();
        }

        // Some hide where the robots cannot see them.
        if (_host && _mayFight && Time.time > _waveStarted + 45 && Time.time >= _nextPush)
        {
            _nextPush = Time.time + 20;
            Report.Say($"Helped to finish wave {Mod.Wave}, {Mod.Left} left.");
            Mod.Call("Enemies", "Purge");
        }
    }

    private static IEnumerator Course()
    {
        yield return Menu();
        yield return Begin();
        yield return FirstGun(1);

        Step("wave 1");
        yield return WaveStarts(1);
        yield return Picture("wave");
        yield return WaveEnds();
        yield return Card(1);

        Step("the guest goes down while aiming");
        yield return WaveStarts(2);
        yield return Down(!_host, true);
        yield return WaveEnds();
        yield return Card(0);

        Step("the host goes down while aiming");
        yield return WaveStarts(3);
        yield return Down(_host, true);
        yield return Inventory();
        yield return WaveEnds();
        yield return Card(2);

        Step("nobody helps the guest");
        yield return WaveStarts(4);
        yield return Down(!_host, false);
        yield return WaveEnds();
        yield return Card(1);

        Step("everyone goes down");
        yield return WaveStarts(5);
        yield return EveryoneDown();
        yield return Again();
        yield return FirstGun(2);

        Step("winning");
        yield return Jump(WavePlan.Final);
        yield return WaveStarts(WavePlan.Final);
        yield return WaveEnds();
        yield return Victory();
        yield return FirstGun(3);

        Step("leaving after a boss");
        yield return Jump(5);
        yield return WaveStarts(5);
        yield return WaveEnds();
        yield return Leave();
    }

    private static void Step(string name)
    {
        _step = name;
        Report.Say($"--- {name}");
    }

    private static IEnumerator Menu()
    {
        Step("menu");
        CharacterSelectionScreen choice = null;
        yield return Until("the characters are shown", () => (choice ??= UnityEngine.Object.FindAnyObjectByType<CharacterSelectionScreen>()) != null && choice.isActiveAndEnabled
            && choice._pveSlotView?._actionButton?.isActiveAndEnabled == true, 120);
        yield return Wait(2);
        choice._pveSlotView._actionButton.OnClick.Invoke();
        yield return Until("the menu opens", () => TarkovApplication.Exist(out var app) && app.Session?.Profile != null
            && CommonUI.Instance?.MenuScreen?.isActiveAndEnabled == true, 180);
        yield return Wait(6);
    }

    private static IEnumerator Begin()
    {
        Step("starting the raid");
        TarkovApplication.Exist(out var app);
        var raid = app._raidSettings;
        var factory = app.Session.LocationSettings.locations["55f2d3fd4bdc2d5f408b4567"];
        raid.RaidMode = ERaidMode.Local;
        raid.IsPveOffline = true;
        raid.isInTransition = false;
        raid.Side = ESideType.Pmc;
        raid.SelectedDateTime = EDateTime.CURR;
        raid.SelectedLocation = (LocationSettings.Location)Mod.Call("MapEntry", "Create", factory);
        Mod.Set("MapEntry", "_chosen", true);
        if (_host)
        {
            var create = FikaBackendUtils.CreateMatch(FikaBackendUtils.Profile.ProfileId, FikaBackendUtils.PMCName, raid);
            yield return Until("the host opens a match", () => create.IsCompleted, 30);
            create.GetAwaiter().GetResult();
        }
        else
        {
            yield return Until("the host loads", () => _other?.Step == "loading", 240);
            yield return Wait(4);
            var joined = false;
            for (var i = 0; i < 20 && !joined; i++)
            {
                typeof(FikaBackendUtils).GetProperty(nameof(FikaBackendUtils.HostLocationId)).SetValue(null, "factory4_day");
                var join = MatchMakerUIScript.JoinMatch(FikaBackendUtils.Profile.ProfileId, HostId, null, false);
                yield return Until("the guest hears from the host", () => join.IsCompleted, 60);
                joined = join.IsCompletedSuccessfully && join.Result;
                yield return Wait(joined ? 0 : 4);
            }

            if (!Report.Check("the guest joins the match", joined))
            {
                throw new GiveUpException("no match, no test");
            }
        }

        Step("loading");
        app.CurrentRaidNum++;

        // As the game does behind its loading screen, or it loads only a little in every frame.
        Singleton<Diz.Jobs.JobScheduler>.Instance.SetForceMode(true);
        app.LocalGameMatching(raid.TimeAndWeatherSettings, false, null);
        if (_host)
        {
            // Started by hand as well, once everyone is there.
            GameObject button = null;
            yield return Until("the host can start the raid", () => (button = GameObject.Find("FikaStartButton")) != null, 240);
            yield return Until("the guest is loading too", () => _other?.Step == "loading", 120);
            yield return Until("the guest is connected", () => Singleton<Fika.Core.Networking.FikaServer>.Instantiated && Singleton<Fika.Core.Networking.FikaServer>.Instance.NetServer.ConnectedPeersCount > 0, 180);
            yield return Wait(10);
            Report.Say("Starting the raid for everyone.");
            button.GetComponent<DefaultUIButton>().OnClick.Invoke();
        }

        yield return Until("the run begins", () => Mod.Phase is "Level" or "Choosing", 300);
        Singleton<Diz.Jobs.JobScheduler>.Instance.SetForceMode(false);
        yield return Wait(2);
var slots = new[] { EFT.InventoryLogic.EquipmentSlot.FirstPrimaryWeapon, EFT.InventoryLogic.EquipmentSlot.SecondPrimaryWeapon, EFT.InventoryLogic.EquipmentSlot.Holster };
        Report.Check("the own guns are not here", slots.All(slot => Body.Me.Equipment.GetSlot(slot)?.ContainedItem == null), $"{Body.Gear(Body.Me).Count} items");
    }

    private static string HostId => Environment.GetEnvironmentVariable("LASTSHIFT_ROBOT_HOST");

    private static IEnumerator FirstGun(int run)
    {
        Step($"first gun of run {run}");
        if (_host && Mod.Phase == "Level")
        {
            yield return Hold(KeyCode.Alpha2, () => Mod.Phase != "Level", "the host picks the level");
        }

        yield return Until($"run {run} begins for both", () => Mod.Run == run && Mod.Phase == "Choosing" && _other?.Run == run, 60);
        yield return Picture("cards");
        yield return Hold(_host ? KeyCode.Alpha1 : KeyCode.Alpha3, () => Mod.Phase != "Choosing", "a first gun is picked");
        yield return Ready();
    }

    /// <summary>After a card: both get to the breather, and both see the same gear on both.</summary>
    private static IEnumerator Ready()
    {
        yield return Until("both are ready", () => Mod.Phase is "Breather" && _other?.Phase is "Breather", 60);
        var same = false;
        var details = "";
        var until = Time.time + 8;
        while (!same && Time.time < until && Mod.Phase == "Breather")
        {
            details = Difference(_other.Gear, Mod.Mates.FirstOrDefault() is { } mate ? Body.Gear(mate) : new());
            same = details.Length == 0;
            yield return null;
        }

        Report.Check("the teammate's gear looks the same here", same, details);
        Report.Check("the level is the same", _other.Level == Mod.Level, $"{Mod.Level} and {_other.Level}");
    }

    private static IEnumerator WaveStarts(int wave)
    {
        yield return Until($"wave {wave} starts for both", () => Mod.Phase == "Fighting" && Mod.Wave == wave && _other?.Phase == "Fighting" && _other.Wave == wave, 60);
        yield return Until("the gun is in the hands", () => Body.Gun?.Item != null, 8, false);
        yield return Until("enemies arrive", () => Mod.Hostile.Count > 0, 40);
    }

    private static IEnumerator WaveEnds()
    {
        var wave = Mod.Wave;
        yield return Until($"wave {wave} ends", () => Mod.Phase != "Fighting", 150);
        yield return Until($"wave {wave} ends for the other one", () => _other?.Phase != "Fighting", 20);
        Report.Say($"Longest frame in wave {wave}: {_longest * 1000:0} ms.");
        Report.Check("nobody lies there after the wave", !Mod.IsLying);
        yield return Wait(1);
        Report.Check("all healed", Body.Health(Body.Me) >= Body.Me.HealthController.GetBodyPartHealth(EBodyPart.Common).Maximum - 1 || !Mod.Phase.StartsWith("Breather"), $"{Body.Health(Body.Me):0}");
    }

    private static IEnumerator Card(int index)
    {
        yield return Until("cards are offered", () => Mod.Phase == "Choosing", 30);
        yield return Wait(1);
        yield return Hold(KeyCode.Alpha1 + Math.Min(index, Mod.Cards - 1), () => Mod.Phase != "Choosing", "a card is picked");
        yield return Ready();
    }

    /// <param name="me">Whether it is this robot who goes down.</param>
    private static IEnumerator Down(bool me, bool helped)
    {
        _mayHelp = helped;
        _mayFight = false;
        Body.Release();
        if (!me && !helped)
        {
            Body.GoAway(8);
        }

        yield return Wait(1);
        if (me)
        {
            yield return AimAndFall();
            if (helped)
            {
                yield return Until("the teammate gets me up", () => !Mod.IsLying, 40);
                yield return OnMyFeet();
            }
        }
        else
        {
            yield return Until("the teammate is down here too", () => _other?.Lying == true && Mod.Mates.Any(mate => (bool)Mod.Call("Team", "IsDown", mate)), 30);
            if (helped)
            {
                yield return Until("the teammate is up again", () => _other?.Lying == false && !Mod.Mates.Any(mate => (bool)Mod.Call("Team", "IsDown", mate)), 40);
                yield return Until("the teammate has a gun in the hands here", () => Body.Hands(Mod.Mates.FirstOrDefault()) != "", 15, false);
            }
        }

        _mayFight = true;
        if (!helped)
        {
            // Long enough for the enemies to do something wrong with whoever lies there.
            yield return Wait(15);
            Report.Check("whoever is down stays down", me ? Mod.IsLying || Mod.Phase != "Fighting" : _other.Lying || Mod.Phase != "Fighting");
        }
    }

    private static IEnumerator AimAndFall()
    {
        // A gun cannot aim into a wall, or while it is reloaded.
        Body.FaceFreeSpace();
        yield return Until("the gun is free", () => Body.Gun?.IsInReloadOperation() != true, 12, false);
        yield return Until("I aim", Body.Aim, 8, false);
        if (!Body.IsAiming)
        {
            var gun = Body.Gun;
            Report.Say($"Gun {Body.Hands(Body.Me)}, doing {gun?.CurrentOperation?.GetIl2CppType().Name}, trigger {gun?.IsTriggerPressed}, inventory {gun?.IsInventoryOpen()}, at a wall {gun?.IsOverlap}, {Body.Me.CurrentStateName}.");
        }

        ToughPatch.IsOff = true;
        Body.Me.ActiveHealthController.ApplyDamage(EBodyPart.Head, 1000, new DamageInfo { DamageType = EDamageType.Bullet });
        ToughPatch.IsOff = false;
        yield return Until("I go down", () => Mod.IsLying, 10);
        yield return Wait(2);
        Report.Check("the hands are empty while down", Body.Hands(Body.Me) == "", Body.Hands(Body.Me));
        Report.Check("down means lying or crouching", Mod.Phase != "Fighting" || Body.Me.IsInPronePose || Body.Me.PoseLevel < 0.2f, $"pose {Body.Me.PoseLevel:0.0}");
        yield return Picture("down");
    }

    private static IEnumerator OnMyFeet()
    {
        yield return Until("the gun is back in the hands", () => Body.Gun?.Item != null, 15, false);
        yield return Wait(1);
        var me = Body.Me;
        Report.Check("I can move and stand", !me.MovementContext.IsAxesIgnored && !me.MovementContext.IsInPronePose);
        Report.Check("no limp", (me.MovementContext.PhysicalCondition & (EPhysicalCondition.LeftLegDamaged | EPhysicalCondition.RightLegDamaged)) == 0, $"{me.MovementContext.PhysicalCondition}");
        if (Body.Gun != null)
        {
            yield return Until("I can aim again", Body.Aim, 8, false);
        }
    }

    private static IEnumerator EveryoneDown()
    {
        _mayHelp = _mayFight = false;
        Body.Release();
        yield return Wait(_host ? 1 : 4);
        yield return AimAndFall();
        yield return Until("the run is over for everyone", () => Mod.Phase == "Down" && _other?.Phase == "Down", 30);
        yield return Wait(2);
        yield return Picture("over");
        _mayHelp = _mayFight = true;
    }

    private static IEnumerator Again()
    {
        if (_host)
        {
            yield return Hold(KeyCode.Alpha1, () => Mod.Phase != "Down", "the host starts again");
        }

        yield return Until("there is a new run", () => Mod.Phase is "Choosing", 30);
        yield return OnMyFeetWithoutGun();
    }

    private static IEnumerator OnMyFeetWithoutGun()
    {
        yield return Wait(1);
        var me = Body.Me;
        Report.Check("I can move and stand after the restart", !me.MovementContext.IsAxesIgnored && !me.MovementContext.IsInPronePose);
        Report.Check("no limp after the restart", (me.MovementContext.PhysicalCondition & (EPhysicalCondition.LeftLegDamaged | EPhysicalCondition.RightLegDamaged)) == 0, $"{me.MovementContext.PhysicalCondition}");
    }

    /// <summary>Skips waves, because nobody wants to wait for all of them.</summary>
    private static IEnumerator Jump(int wave)
    {
        if (_host)
        {
            Mod.Wave = wave - 1;
            Report.Say($"Skipped to wave {wave}.");
        }

        yield return null;
    }

    private static IEnumerator Victory()
    {
        yield return Until("both won", () => Mod.Phase == "Victory" && _other?.Phase == "Victory", 20);
        yield return Wait(2);
        yield return Picture("victory");
        if (_host)
        {
            yield return Hold(KeyCode.Alpha2, () => Mod.Phase != "Victory", "the host goes on to the next shift");
        }
    }

    private static IEnumerator Leave()
    {
        yield return Until("cards are offered after the boss", () => Mod.Phase == "Choosing", 30);
        if (_host)
        {
            yield return Until("the guest chooses too", () => _other?.Phase is "Choosing" or "Picked", 20);
            yield return Wait(2);
            yield return Hold(KeyCode.Alpha0, () => Mod.Phase != "Choosing", "the host leaves with the team");
        }

        yield return Until("the raid is over", () => Mod.Phase is "Over" or "Off", 30);
        yield return Until("back from the raid", () => Body.Me == null || Mod.Phase == "Off", 60);
        Step("back");
        yield return Until("the other one is back too", () => _other?.Step == "back", 60);

        // For the server to save everything.
        yield return Wait(8);
        yield return Picture("after");
    }

    private static IEnumerator Inventory()
    {
        Body.Command(ECommand.ToggleInventory);
        yield return Wait(2);
        yield return Picture("inventory");
        CommonUI.Instance.InventoryScreen.TranslateCommand(ECommand.Escape);
        yield return Until("the inventory closes", () => !CommonUI.Instance.InventoryScreen.isActiveAndEnabled, 5, false);
    }

    private static IEnumerator Picture(string name)
    {
        ScreenCapture.CaptureScreenshot(Report.FileFor($"{Mod.Run}-{Mod.Wave}-{name}.png"));
        yield return Wait(0.3f);
    }

    private static IEnumerator Hold(KeyCode key, Func<bool> done, string what)
    {
        KeyPatch.Held = null;
        yield return Wait(0.3f);
        KeyPatch.Held = key;
        var until = Time.time + 8;
        while (!done() && Time.time < until)
        {
            yield return null;
        }

        KeyPatch.Held = null;
        if (!Report.Check(what, done()))
        {
            throw new GiveUpException($"stuck in {Where}");
        }
    }

    private static IEnumerator Wait(float seconds)
    {
        var until = Time.unscaledTime + seconds;
        while (Time.unscaledTime < until)
        {
            yield return null;
        }
    }

    /// <param name="needed">Whether nothing after it makes sense without it.</param>
    private static IEnumerator Until(string what, Func<bool> done, float seconds, bool needed = true)
    {
        var from = Time.unscaledTime;
        while (!done())
        {
            if (Time.unscaledTime > from + seconds)
            {
                Report.Check(what, false, $"not within {seconds:0} s; here {Where}, there {_other?.Step}, {_other?.Phase} {_other?.Wave}");
                if (needed)
                {
                    throw new GiveUpException($"stuck in {Where}");
                }

                yield break;
            }

            yield return null;
        }

        Report.Check(what, true, $"{Time.unscaledTime - from:0.0} s");
    }

    private static string Difference(List<string> own, List<string> seen)
    {
        // Everyone has only their own dogtag, and every game makes its own round when a gun loads one.
        own = own.Where(item => !Dogtags.Any(item.Contains) && !item.Contains("patron_in_weapon")).ToList();
        seen = seen.Where(item => !Dogtags.Any(item.Contains) && !item.Contains("patron_in_weapon")).ToList();
        var missing = own.Except(seen).ToList();
        var extra = seen.Except(own).ToList();
        return missing.Count + extra.Count == 0 ? "" : $"missing here: {string.Join(", ", missing.Take(4))}; only here: {string.Join(", ", extra.Take(4))}; {missing.Count} and {extra.Count} in all";
    }

    private sealed class GiveUpException(string message) : Exception(message);
}
