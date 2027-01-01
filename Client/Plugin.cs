using System;
using System.IO;
using EFT.Animations.NewRecoil;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using EFT.Animations;
using EFT.Ballistics;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;
using JsonType;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace LastShift;

/// <summary>A run on Factory: waves of enemies, and one of three cards to pick between them.</summary>
[BepInPlugin("com.vttodorov.lastshift", "VTTodorov-LastShift", "2.0.0")]
[BepInDependency("com.sptushonka.core", "~5.0.0")]
[BepInDependency(FikaId, BepInDependency.DependencyFlags.SoftDependency)]
public class LastShiftPlugin : BasePlugin
{
    private const string FikaId = "com.fika.core";

    private static ConfigEntry<bool> _detailed;

    internal static ManualLogSource LogSource { get; private set; }

    /// <summary>For finding out what went wrong. Too much for everyone's log.</summary>
    internal static void Detail(string text)
    {
        if (_detailed.Value)
        {
            LogSource.LogInfo(text);
        }
    }

    public override void Load()
    {
        LogSource = Log;
        _detailed = Config.Bind("Log", "Detailed", false, "Write everything that happens in a run to the log. Turn it on before you report a problem.");
        new FramePatch().Enable();
        new MapListPatch().Enable();
        new MapTimePatch().Enable();
        new MapButtonPatch().Enable();
        new MapInfoPatch().Enable();
        new RaidStartsPatch().Enable();
        new RaidCreatedPatch().Enable();
        new WavePatch().Enable();
        new BossWavePatch().Enable();
        new LooseSpawnPatch().Enable();
        new BrainPatch().Enable();
        new ShotMadePatch().Enable();
        new ShotFiredPatch().Enable();
        new RecoilPatch().Enable();
        new LootMenuPatch().Enable();
        new DeadGunPatch().Enable();
        new DeathPatch().Enable();
        new LoadMagazinePatch().Enable();
        new LoadWaitPatch().Enable();
        new UnloadMagazinePatch().Enable();
        new UnloadWaitPatch().Enable();
        new QuickKeyPatch().Enable();
        ModulePatch.Summarise("Last Shift");
        ConnectToFika();
    }

    /// <summary>In a file of its own, because without Fika it could not even be loaded.</summary>
    private static void ConnectToFika()
    {
        if (!IL2CPPChainloader.Instance.Plugins.ContainsKey(FikaId))
        {
            return;
        }

        try
        {
            var file = Path.Combine(Path.GetDirectoryName(typeof(LastShiftPlugin).Assembly.Location) ?? ".", "LastShift.Fika.dll");
            Assembly.LoadFrom(file).GetType("LastShift.Fika.Link", true).GetMethod("Start").Invoke(null, null);
        }
        catch (Exception exception)
        {
            Team.IsBroken = true;
            LogSource.LogError($"Last Shift cannot work together with Fika, so there are no runs. {exception}");
        }
    }
}

/// <summary>Runs once per frame, in the menus as well.</summary>
public class FramePatch : ModulePatch
{
    private static int _lastFrame = -1;
    private static float _quietUntil;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Canvas), nameof(Canvas.SendWillRenderCanvases));
    }

    [PatchPrefix]
    public static void PatchPrefix()
    {
        if (_lastFrame == Time.frameCount)
        {
            return;
        }

        _lastFrame = Time.frameCount;
        try
        {
            Menu.Tick();
            Run.Tick();
            PerkPanel.Tick(Run.IsOn);
            if (PerkPanel.IsOpen)
            {
                // It would be in the way there.
                Hud.HideScore();
            }
        }
        catch (Exception exception)
        {
            if (Time.unscaledTime >= _quietUntil)
            {
                _quietUntil = Time.unscaledTime + 10;
                LastShiftPlugin.LogSource.LogError($"The run stumbled. {exception}");
            }
        }
    }
}

/// <summary>The last moment before the game builds the player from the character's gear.</summary>
public class RaidCreatedPatch : ModulePatch
{
    // Factory's own 20 minutes are too short for ten waves, and there can be several runs in one raid.
    public const int Minutes = 240;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(LocalGame), nameof(LocalGame.Create));
    }

    [PatchPrefix]
    public static void PatchPrefix(Profile profile, LocationSettings.Location location, ref Il2CppSystem.TimeSpan sessionTime)
    {
        try
        {
            Run.Prepare(profile, location?.Id);
            if (Run.OwnsRaid)
            {
                sessionTime = Il2CppSystem.TimeSpan.FromMinutes(Minutes);
            }
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"Could not prepare the run. {exception}");
        }
    }
}

// The game plans its own enemies before the run starts, whatever the server says about the map. All of them come through these three.

public class WavePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(BotsController), nameof(BotsController.ActivateBotsByWave), new[] { typeof(SpawnWave) });
    }

    [PatchPrefix]
    public static bool PatchPrefix(ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        if (!Run.OwnsRaid)
        {
            return true;
        }

        Enemies.Blocked("a wave");
        __result = Il2CppSystem.Threading.Tasks.Task.CompletedTask;
        return false;
    }
}

public class BossWavePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(BotsController), nameof(BotsController.ActivateBotsByWave), new[] { typeof(BossLocationSpawn) });
    }

    [PatchPrefix]
    public static bool PatchPrefix(BossLocationSpawn wave)
    {
        if (!Run.OwnsRaid || Enemies.IsOurs(wave))
        {
            return true;
        }

        Enemies.Blocked(wave?.BossName);
        return false;
    }
}

public class LooseSpawnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(BotsController), nameof(BotsController.ActivateBotsWithoutWave));
    }

    [PatchPrefix]
    public static bool PatchPrefix()
    {
        if (!Run.OwnsRaid)
        {
            return true;
        }

        Enemies.Blocked("loose enemies");
        return false;
    }
}

/// <summary>
/// The game picks a bot's behaviour by its role when it wakes up. PMCs and raiders get the one of the "tagged and
/// cursed" scavs, who rush the player, and are themselves again right after. Their gear and aim are not affected.
/// </summary>
public class BrainPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(StandartBotBrain), nameof(StandartBotBrain.Activate));
    }

    [PatchPrefix]
    public static void PatchPrefix(StandartBotBrain __instance, out WildSpawnType? __state)
    {
        __state = null;
        var settings = Run.OwnsRaid ? __instance._owner?.Profile?.Info?.Settings : null;
        if (settings != null && settings.Role is WildSpawnType.pmcBEAR or WildSpawnType.pmcUSEC or WildSpawnType.pmcBot)
        {
            __state = settings.Role;
            settings.Role = WildSpawnType.cursedAssault;
        }
    }

    [PatchPostfix]
    public static void PatchPostfix(StandartBotBrain __instance, WildSpawnType? __state)
    {
        if (__state != null)
        {
            __instance._owner.Profile.Info.Settings.Role = __state.Value;
            LastShiftPlugin.Detail($"{__state} thinks like {__instance.BaseBrain?.ShortName()}.");
        }
    }
}

public class ShotMadePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(BallisticsCalculator), nameof(BallisticsCalculator.CreateShot));
    }

    [PatchPostfix]
    public static void PatchPostfix(int playerRaidId, Shot __result)
    {
        if (Run.IsOn && __result != null && playerRaidId == Singleton<GameWorld>.Instance?.MainPlayer?.RaidId)
        {
            __result.Damage *= Perks.ShotFactor;
            __result.PenetrationPower *= Perks.Penetration;
        }
    }
}

public class ShotFiredPatch : ModulePatch
{
    private static float _quietUntil;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player.FirearmController), nameof(Player.FirearmController.InitiateShot));
    }

    [PatchPrefix]
    public static void PatchPrefix(Player.FirearmController __instance, ref Ammo ammo)
    {
        var shooter = Run.IsOn ? __instance?._player : null;
        if (shooter == null)
        {
            return;
        }

        try
        {
            Killer.Fired(shooter, __instance.Item, ammo);
            if (!shooter.IsYourPlayer)
            {
                return;
            }

            Perks.ShotFired(__instance._player, ref ammo);
        }
        catch (Exception exception) when (Time.time >= _quietUntil)
        {
            _quietUntil = Time.time + 10;
            LastShiftPlugin.LogSource.LogError($"The perks missed a shot. {exception}");
        }
        catch (Exception)
        {
            // Reported a moment ago. The shot itself must go on.
        }
    }
}

public class RecoilPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(NewRecoilShotEffect), nameof(NewRecoilShotEffect.AddRecoilForce));
    }

    [PatchPrefix]
    public static void PatchPrefix(NewRecoilShotEffect __instance, ref float incomingForce)
    {
        if (Run.IsOn && Perks.Recoil != 1 && __instance._firearmController?._player?.IsYourPlayer == true)
        {
            incomingForce *= Perks.Recoil;
        }
    }
}

/// <summary>Takes the "Search" and "Take" away from bodies, crates and what lies around.</summary>
public class LootMenuPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(InteractionContextHelper), nameof(InteractionContextHelper.GetAvailableActions), new[] { typeof(GamePlayerOwner), typeof(IInteractive) });
    }

    [PatchPrefix]
    public static bool PatchPrefix(IInteractive interactive, ref EFT.UI.AvailableInteractionState __result)
    {
        if (!Run.OwnsRaid || !Loot.Forbids(interactive))
        {
            return true;
        }

        __result = null;
        return false;
    }
}

/// <summary>Rounds dragged onto a magazine go in at once during a run, as in old versions of the game.</summary>
public class LoadMagazinePatch : ModulePatch
{
    // Seconds per round. Not 0, because the game may divide by it to draw the progress.
    internal const float Speed = 0.0001f;

    // The game waits this long before a round, in whole milliseconds. It has to be a real wait once, so that the game is done
    // with the drag before the magazine is full.
    internal const float FirstWait = 0.001f;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player.PlayerInventoryController.LoadMagazineProcess), nameof(Player.PlayerInventoryController.LoadMagazineProcess.Start));
    }

    [PatchPrefix]
    public static void PatchPrefix(Player.PlayerInventoryController.LoadMagazineProcess __instance)
    {
        if (IsQuick(__instance._inventoryController))
        {
            LastShiftPlugin.Detail($"Loading {__instance._count} rounds at once instead of {__instance._cooldown:0.00} s each.");
            __instance._loadOneAmmoSpeed = Speed;
            __instance._cooldown = FirstWait;
        }
    }

    internal static bool IsQuick(InventoryController inventory)
    {
        return Run.IsOn && inventory != null && inventory.Pointer == Singleton<GameWorld>.Instance?.MainPlayer?.InventoryController?.Pointer;
    }
}

/// <summary>After the first wait there are no more.</summary>
public class LoadWaitPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player.PlayerInventoryController.LoadMagazineProcess), nameof(Player.PlayerInventoryController.LoadMagazineProcess.Method_Private_Task_0));
    }

    [PatchPostfix]
    public static void PatchPostfix(Player.PlayerInventoryController.LoadMagazineProcess __instance)
    {
        if (LoadMagazinePatch.IsQuick(__instance._inventoryController))
        {
            __instance._cooldown = 0;
        }
    }
}

/// <summary>The same for taking rounds out.</summary>
public class UnloadMagazinePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player.PlayerInventoryController.UnloadMagazineProcess), nameof(Player.PlayerInventoryController.UnloadMagazineProcess.Start));
    }

    [PatchPrefix]
    public static void PatchPrefix(Player.PlayerInventoryController.UnloadMagazineProcess __instance)
    {
        if (LoadMagazinePatch.IsQuick(__instance._inventoryController))
        {
            LastShiftPlugin.Detail($"Unloading {__instance._count} rounds at once instead of {__instance._cooldown:0.00} s each.");
            __instance._loadOneAmmoSpeed = LoadMagazinePatch.Speed;
            __instance._cooldown = LoadMagazinePatch.FirstWait;
        }
    }
}

public class UnloadWaitPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player.PlayerInventoryController.UnloadMagazineProcess), nameof(Player.PlayerInventoryController.UnloadMagazineProcess.Method_Private_Task_0));
    }

    [PatchPostfix]
    public static void PatchPostfix(Player.PlayerInventoryController.UnloadMagazineProcess __instance)
    {
        if (LoadMagazinePatch.IsQuick(__instance._inventoryController))
        {
            __instance._cooldown = 0;
        }
    }
}

public class DeadGunPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(EFT.Interactive.CorpseRagdoll), nameof(EFT.Interactive.CorpseRagdoll.AttachWeapon));
    }

    [PatchPostfix]
    public static void PatchPostfix(Rigidbody weaponRigidbody)
    {
        Loot.LetGo(weaponRigidbody);
    }
}

/// <summary>Puts Last Shift on the map select screen.</summary>
public class MapListPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MatchMakerSelectionLocationScreen), nameof(MatchMakerSelectionLocationScreen.RebuildLocationViews));
    }

    [PatchPrefix]
    public static void PatchPrefix(MatchMakerSelectionLocationScreen __instance, LocationSettings locations)
    {
        MapEntry.Add(__instance, locations);
    }

    [PatchPostfix]
    public static void PatchPostfix(LocationSettings locations)
    {
        MapEntry.Remove(locations);
    }
}

/// <summary>Factory is one map by day and another by night. The screen looks them up, and would find the real Factory.</summary>
public class MapTimePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MatchMakerSelectionLocationScreen), nameof(MatchMakerSelectionLocationScreen.GetLocationByTime));
    }

    [PatchPrefix]
    public static bool PatchPrefix(LocationSettings.Location location, ref LocationSettings.Location __result)
    {
        if (!MapEntry.IsEntry(location))
        {
            return true;
        }

        __result = location;
        return false;
    }
}

public class MapButtonPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MatchMakerSelectionLocationScreen), nameof(MatchMakerSelectionLocationScreen.ShowLocationButton));
    }

    [PatchPostfix]
    public static void PatchPostfix(LocationSettings.Location location, LocationButton locationButton)
    {
        if (MapEntry.IsEntry(location) && locationButton != null)
        {
            MapEntry.Paint(locationButton);
        }
    }
}

public class MapInfoPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(LocationInfoPanel), nameof(LocationInfoPanel.Set));
    }

    [PatchPostfix]
    public static void PatchPostfix(LocationInfoPanel __instance, LocationSettings.Location location)
    {
        if (MapEntry.IsEntry(location))
        {
            MapEntry.Describe(__instance);
        }
    }
}

public class RaidStartsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(EftClientBackendSession), nameof(EftClientBackendSession.LocalRaidStarted));
    }

    [PatchPrefix]
    public static void PatchPrefix()
    {
        try
        {
            Menu.RaidStarts();
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"Could not tell the server about this raid. {exception.Message}");
        }
    }
}

/// <summary>Every way to die ends here.</summary>
public class DeathPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(EFT.HealthSystem.ActiveHealthController), nameof(EFT.HealthSystem.ActiveHealthController.Kill));
    }

    [PatchPrefix]
    public static bool PatchPrefix(EFT.HealthSystem.ActiveHealthController __instance, EDamageType damageType)
    {
        try
        {
            return !Run.CatchDeath(__instance.Player, damageType);
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogError($"Could not catch a death. {exception}");
            return true;
        }
    }
}

/// <summary>The game only takes what is in the rig or the pockets for the quick keys, and magazines often fill those.</summary>
public class QuickKeyPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(InventoryController), nameof(InventoryController.IsAtBindablePlace));
    }

    [PatchPostfix]
    public static void PatchPostfix(Item item, ref bool __result)
    {
        __result |= Run.OwnsRaid && Heals.IsCarriedHeal(item);
    }
}
