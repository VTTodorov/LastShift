using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Fika.Core.Main.Players;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using LastShift;
using UnityEngine;

namespace LastShift.FikaSupport;

internal sealed class Host(FikaServer server)
{
    private readonly WaveState waves = new();
    private readonly HashSet<string> rewards = new(StringComparer.Ordinal);
    private NetPeer owner;
    private int lastLeft, lastDrop;
    private float nextUpdate;
    private bool closed, pendingWave;
    private Item loading;
    private Il2CppSystem.Threading.Tasks.Task load;

    private FikaPlayer SoloPlayer()
    {
        if (server.NetServer?.ConnectedPeersCount != 1 || server.CoopHandler?.HumanPlayers == null) return null;
        FikaPlayer human = null;
        foreach (var player in server.CoopHandler.HumanPlayers)
        {
            if (player == null || player.IsObservedAI || player.NetId == server.NetId) continue;
            if (human != null) return null;
            human = player;
        }
        return human;
    }

    private bool Accept(NetPeer peer)
    {
        if (peer == null || server.NetServer?.ConnectedPeersCount != 1 || server.NetServer.FirstPeer != peer) return false;
        owner ??= peer;
        return owner == peer;
    }

    internal void Order(WaveOrder order, NetPeer peer)
    {
        if (!Accept(peer)) return;
        if (!waves.Accept(order))
        {
            Plugin.Logger.LogWarning($"Rejected out-of-order Last Shift wave {order.Number}.");
            return;
        }
        // Poll after Fika adds the peer's observed player to the game world.
        pendingWave = waves.Fighting;
        if (!pendingWave)
        {
            Enemies.Reset();
            loading = null;
            load = null;
        }
    }

    internal void Drop(RewardDrop drop, NetPeer peer)
    {
        // The client submits one grant at a time. A newer serial supersedes a
        // timed-out load so it cannot block the rest of the queue.
        if (!Accept(peer) || drop.Serial <= lastDrop || drop.Data is not { Length: > 0 }) return;
        try
        {
            var item = new NetDataReader(drop.Data).GetItem();
            if (item == null || !rewards.Add(item.Id)) return;
            load = Gear.Load(new() { new Grant(item, null) });
            loading = item;
            lastDrop = drop.Serial;
        }
        catch (Exception ex) { Plugin.Logger.LogError($"Invalid Last Shift reward: {ex}"); }
    }

    internal void Tick()
    {
        if (owner == null || Time.time < nextUpdate || !Accept(owner)) return;
        nextUpdate = Time.time + 0.1f;
        var player = SoloPlayer();
        if (player == null || player.HealthController?.IsAlive != true ||
            (owner.Player != null && owner.Player.NetId != player.NetId)) return;
        Coop.Target = player;
        if (!closed)
        {
            closed = true;
            Yards.Close();
        }
        if (loading != null && load.IsCompleted)
        {
            var item = loading;
            loading = null;
            if (!load.IsFaulted && !load.IsCanceled && ShiftClient.PlaceReward(player, item))
            {
                var ready = new DropReady { Serial = lastDrop };
                server.SendDataToPeer(ref ready, DeliveryMethod.ReliableOrdered, owner);
            }
            else Plugin.Logger.LogError($"Could not create Last Shift drop {lastDrop}.");
            load = null;
        }
        if (!waves.Fighting)
        {
            if (waves.Current.Number == 0) Enemies.Purge();
            return;
        }
        var order = waves.Current;
        if (pendingWave)
        {
            var pmc = player.Side == EPlayerSide.Usec ? "pmcBEAR" : "pmcUSEC";
            var plan = WavePlan.Build(order.Number, pmc, order.Level, order.Has(Bonuses.Overtime), order.Has(Bonuses.Hunted));
            // Wait for bot systems before spawning, so a slow start cannot lose the order.
            if (Singleton<IBotGame>.Instance?.BotsController?.BotSpawner?._allBotZones == null) return;
            lastLeft = -1;
            Enemies.Send(plan);
            pendingWave = false;
            Plugin.Logger.LogInfo($"Last Shift wave {order.Number} on Headless: {string.Join(", ", plan)}.");
        }
        if (order.Has(Bonuses.Executioner)) Perks.LookAtEnemies(player, true);
        var over = Enemies.Tick();
        if (order.Has(Bonuses.Shockwave))
            foreach (var death in Enemies.NewDeaths) Perks.Shockwave(death.Place);
        int left = Enemies.Left;
        if (left == lastLeft && Enemies.NewDeaths.Count == 0) return;
        var report = new WaveReport { Serial = order.Serial, Left = left, Deaths = Enemies.NewDeaths.ToArray() };
        server.SendDataToPeer(ref report, DeliveryMethod.ReliableOrdered, owner);
        lastLeft = left;
        if (over) waves.Finished();
    }
}
