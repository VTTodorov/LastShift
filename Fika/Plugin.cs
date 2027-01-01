using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.Models.Headless;
using HarmonyLib;
using LastShift;
using SPTushonka.Common.Http;
using UnityEngine;
using Location = JsonType.LocationSettings.Location;
using Maps = Il2CppSystem.Collections.Generic.Dictionary<string, JsonType.LocationSettings.Location>;

namespace LastShift.FikaSupport;

[BepInPlugin(Id, "Last Shift - Fika", "1.2.0")]
[BepInDependency("com.fika.core", "3.0.0")]
[BepInDependency("com.fika.headless", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("com.vttodorov.lastshift", "1.2.0")]
public sealed class Plugin : BasePlugin
{
    private const string Id = "com.vttodorov.lastshift.fika";
    private readonly Harmony harmony = new(Id);
    internal static ManualLogSource Logger;
    private static bool headless;
    private static bool requestOutstanding;
    private static IFikaNetworkManager network;
    private static Host host;
    private static ShiftClient client;

    public override void Load()
    {
        Logger = Log;
        if (!Config.Bind("Last Shift", "Enabled", true,
            "Solo Last Shift on Fika Headless. Set on both machines and restart both clients. / " +
            "Одиночный Last Shift через Fika Headless. Измените на обоих ПК и перезапустите игру и Headless.").Value)
        {
            Log.LogInfo("Last Shift bridge disabled.");
            return;
        }
        if (typeof(LastShiftPlugin).Assembly.GetType("LastShift.Coop") == null)
        {
            Log.LogWarning("Install the matching Last Shift client to use this bridge.");
            return;
        }
        try
        {
            Install();
        }
        catch (Exception ex)
        {
            Log.LogError($"Cannot install Last Shift bridge. Check the Last Shift and Fika versions. {ex}");
            Unload();
        }
    }

    private void Install()
    {
        headless = IL2CPPChainloader.Instance.Plugins.ContainsKey("com.fika.headless");
        if (headless)
        {
            var plugin = AccessTools.TypeByName("Fika.Headless.FikaHeadlessPlugin");
            harmony.Patch(AccessTools.Method(plugin, "OnFikaStartRaid", new[] { typeof(StartHeadlessRequest) }),
                prefix: Hook(nameof(BeforeRequest)), finalizer: Hook(nameof(AfterRequest)));
            var game = AccessTools.TypeByName("Fika.Headless.Classes.GameMode.HeadlessGame");
            harmony.Patch(AccessTools.DeclaredMethod(game, "Create"), prefix: Hook(nameof(CreateHost)));
        }
        else
        {
            var game = AccessTools.TypeByName("Fika.Core.Main.GameMode.CoopGame");
            harmony.Patch(AccessTools.DeclaredMethod(game, "Create"), prefix: Hook(nameof(CreateClient)));
        }
        var creator = AccessTools.TypeByName(headless
            ? "Fika.Headless.Patches.GameMode.Headless_LocalGameCreator_Patch"
            : "Fika.Core.Main.Patches.LocalGame.TarkovApplication_LocalGameCreator_Patch");
        harmony.Patch(AccessTools.DeclaredMethod(creator, "CreateFikaGame"), prefix: Hook(nameof(SelectRun)));
        Coop.Headless = headless;
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnNetwork);
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(OnDestroyed);
        FikaEventDispatcher.SubscribeEvent<FikaGameEndedEvent>(OnEnded);
        AddComponent<ShiftUpdate>();
        Log.LogInfo($"Last Shift bridge ready ({(headless ? "Headless" : "player")}, solo PMC).");
    }

    private static HarmonyMethod Hook(string name) => new(typeof(Plugin), name);

    // OnFikaStartRaid checks the dictionary key, then BeginFikaStartRaid selects by
    // Location._Id before its first await. Both lookups must see the same clone.
    private sealed record TemporaryMap(Maps Maps, Location Entry);
    private static void BeforeRequest(StartHeadlessRequest __0, out TemporaryMap __state)
    {
        __state = null;
        if (__0.LocationId != MapEntry.EntryId || __0.Side != ESideType.Pmc) return;
        try
        {
            if (!TarkovApplication.Exist(out var app)) return;
            var maps = app.Session?.LocationSettings?.locations;
            if (maps == null || maps.ContainsKey(MapEntry.EntryId)) return;
            if (!maps.TryGetValue(MapEntry.FactoryId, out var factory) || factory == null)
                throw new InvalidOperationException("Factory day is missing from this session.");
            var entry = MapEntry.Create(factory);
            entry.EscapeTimeLimit = 240;
            maps.Add(MapEntry.EntryId, entry);
            __state = new(maps, entry);
            Logger.LogInfo($"Resolved Last Shift {entry._Id} on {entry.Id}.");
        }
        catch (Exception ex) { Logger.LogError($"Could not resolve Last Shift: {ex}"); }
    }

    private static void AfterRequest(TemporaryMap __state)
    {
        if (__state == null) return;
        if (__state.Maps.TryGetValue(MapEntry.EntryId, out var current) && current?.Pointer == __state.Entry.Pointer)
            __state.Maps.Remove(MapEntry.EntryId);
    }

    // Capture the exact selection before Fika replaces it with the backend's
    // Factory object. Do not depend on the IL2CPP interface call hitting the
    // stock Last Shift prefix, or on a rendered frame in the map menu.
    private static void SelectRun(RaidSettings __2)
    {
        Coop.Requested = false;
        if (__2 == null || __2.Side != ESideType.Pmc || FikaBackendUtils.IsReconnect
            || FikaBackendUtils.IsTransit || FikaBackendUtils.IsSpectator
            || (!headless && !FikaBackendUtils.IsHeadlessRequester)) return;
        if (!MapEntry.IsEntry(__2.SelectedLocation))
        {
            // A cancelled request can leave a one-shot /on queued on the server.
            // Fika may bypass the stock prefix which sends /off for ordinary Factory.
            if (requestOutstanding && IsFactory(__2.SelectedLocation?.Id))
            {
                MapEntry.TakeChoice();
                RequestHandler.GetJson("/lastshift/off");
                requestOutstanding = false;
            }
            return;
        }
        if (!RequestHandler.GetJson("/lastshift/on").Contains("yes"))
            throw new InvalidOperationException("Last Shift: SPT did not accept the request.");
        MapEntry.TakeChoice();
        requestOutstanding = Coop.Requested = true;
        Logger.LogInfo("Requested Last Shift for this session.");
    }

    private static bool ConsumeSelection(Location location, LocalRaidSettings raid)
    {
        if (!Coop.Requested) return false;
        requestOutstanding = Coop.Requested = false;
        if (network == null || !IsFactory(location?.Id) || !IsFactory(raid?.serverId))
            throw new InvalidOperationException("Last Shift: missing Fika network or unexpected Factory raid ID.");
        return true;
    }

    private static bool IsFactory(string id) => id?.StartsWith("factory4", StringComparison.OrdinalIgnoreCase) == true;

    private static void CreateHost(Location __2, ref TimeSpan __10, LocalRaidSettings __11)
    {
        if (!ConsumeSelection(__2, __11)) return;
        if (network is not FikaServer server || !RequestHandler.GetJson("/lastshift/active").Contains("yes"))
            throw new InvalidOperationException("Last Shift: SPT did not confirm the Headless run.");
        __10 = TimeSpan.FromMinutes(240);
        host = new Host(server);
        Coop.Hosting = true;
        Logger.LogInfo("Last Shift host active. Waiting for one player.");
    }

    private static void CreateClient(Profile __1, Location __6, ref TimeSpan __14, LocalRaidSettings __17)
    {
        if (!ConsumeSelection(__6, __17)) return;
        if (!FikaBackendUtils.IsClient || !FikaBackendUtils.IsHeadlessGame || !FikaBackendUtils.IsHeadlessRequester)
            throw new InvalidOperationException("Last Shift requires a Headless requester.");
        // Run.Prepare checks /lastshift/active before touching the raid profile.
        Run.Prepare(__1, __6.Id);
        if (!Run.OwnsRaid) throw new InvalidOperationException("Last Shift: SPT did not confirm the player run.");
        __14 = TimeSpan.FromMinutes(240);
        Coop.Client = client = new ShiftClient(network);
        Logger.LogInfo("Last Shift player active. Cards enabled.");
    }

    private static void OnNetwork(FikaNetworkManagerCreatedEvent e)
    {
        network = e.Manager;
        // Register both directions on every manager. No packets outside this mode.
        var manager = e.Manager;
        manager.RegisterPacket<WaveOrder, NetPeer>((order, peer) =>
        {
            if (network == manager) host?.Order(order, peer);
        });
        manager.RegisterPacket<WaveReport>(report =>
        {
            if (network == manager) client?.Report(report);
        });
        manager.RegisterPacket<RewardDrop, NetPeer>((drop, peer) =>
        {
            if (network == manager) host?.Drop(drop, peer);
        });
        manager.RegisterPacket<DropReady>(ready =>
        {
            if (network == manager) client?.Ready(ready);
        });
    }

    internal static void Tick()
    {
        host?.Tick();
        if (client != null) FramePatch.PatchPrefix(); // original once-per-frame guard
    }

    private static void OnEnded(FikaGameEndedEvent e) => Reset();
    private static void OnDestroyed(FikaNetworkManagerDestroyedEvent e)
    {
        if (network != e.Manager) return;
        network = null;
        Reset();
    }

    private static void Reset()
    {
        Coop.Requested = false;
        if (host != null)
        {
            host = null;
            Coop.Hosting = false;
            Coop.Target = null;
            Enemies.Reset();
            Yards.Open();
        }
        if (client != null)
        {
            client = null;
            Coop.Client = null;
            Run.End();
        }
    }

    public override bool Unload()
    {
        harmony.UnpatchSelf();
        FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerCreatedEvent>(OnNetwork);
        FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerDestroyedEvent>(OnDestroyed);
        FikaEventDispatcher.UnsubscribeEvent<FikaGameEndedEvent>(OnEnded);
        Coop.Headless = false;
        network = null;
        Reset();
        return true;
    }
}

public sealed class ShiftUpdate(IntPtr pointer) : MonoBehaviour(pointer)
{
    private float nextWarning;
    public void Update()
    {
        try { Plugin.Tick(); }
        catch (Exception ex)
        {
            if (Time.unscaledTime < nextWarning) return;
            nextWarning = Time.unscaledTime + 10;
            Plugin.Logger.LogError($"Last Shift update failed: {ex}");
        }
    }
}
