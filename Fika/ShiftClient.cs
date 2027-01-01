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

internal sealed class ShiftClient(IFikaNetworkManager network) : IShiftClient
{
    private readonly List<Death> pending = new();
    private int serial, dropSerial;
    private bool purging;
    private float nextCapture;
    private Item reward;
    private bool placed, warned;
    private Il2CppSystem.Threading.Tasks.Task<IResult> transaction;
    public int Left { get; private set; }

    public bool IsRemoteBot(Player player) => player.TryCast<FikaPlayer>()?.IsObservedAI == true;

    public void StartWave(int wave, int level, bool overtime, bool hunted, bool executioner, bool shockwave)
    {
        purging = false;
        pending.Clear();
        Enemies.StartRemoteWave();
        Left = WavePlan.Build(wave, "pmcBEAR", level, overtime, hunted).Sum(group => group.Count);
        var order = new WaveOrder
        {
            Serial = ++serial, Number = wave, Level = level,
            Flags = (overtime ? Bonuses.Overtime : 0) | (hunted ? Bonuses.Hunted : 0) |
                    (executioner ? Bonuses.Executioner : 0) | (shockwave ? Bonuses.Shockwave : 0)
        };
        network.SendData(ref order, DeliveryMethod.ReliableOrdered, false);
    }

    public void Purge()
    {
        if (purging) return;
        purging = true;
        pending.Clear();
        var order = new WaveOrder { Serial = ++serial };
        network.SendData(ref order, DeliveryMethod.ReliableOrdered, false);
    }

    internal void Report(WaveReport report)
    {
        if (purging || report.Serial != serial || report.Left < 0) return;
        Left = report.Left;
        pending.AddRange(report.Deaths);
    }

    public bool ReadWave()
    {
        if (Time.time >= nextCapture)
        {
            nextCapture = Time.time + 0.4f;
            foreach (var bot in Enemies.Hostile())
            {
                WaveCleanup.Remember(bot.ProfileId);
                WaveCleanup.Capture(bot);
            }
        }
        Enemies.NewDeaths.AddRange(pending);
        pending.Clear();
        return Left == 0;
    }

    public void Leave(string profileId, string exit) =>
        network.CoopHandler.LocalGameInstance.Stop(profileId, ExitStatus.Survived, exit, 0);

    internal static bool PlaceReward(Player player, Item item) =>
        Singleton<GameWorld>.Instance.SetupItem(item, player, player.Position + Vector3.up * 0.5f, Quaternion.identity) != null;

    internal void Ready(DropReady ready)
    {
        if (ready.Serial != dropSerial || placed || reward == null) return;
        try { placed = PlaceReward(Singleton<GameWorld>.Instance.MainPlayer, reward); }
        catch (Exception ex) { Plugin.Logger.LogError($"Could not place Last Shift drop: {ex}"); }
    }

    public bool PickingUp(Item item) => reward?.Id == item.Id && transaction is { IsCompleted: false };

    // Last Shift polls one grant at a time. The host must see the same loose item
    // (including all attachments and their IDs) before the usual network pickup.
    public bool Give(Player player, Item item, ItemAddress address)
    {
        if (reward?.Id != item.Id)
        {
            reward = item;
            transaction = null;
            placed = warned = false;
            var writer = new NetDataWriter();
            writer.PutItem(item);
            if (writer.Length > ushort.MaxValue) throw new InvalidOperationException("Reward descriptor too large.");
            var drop = new RewardDrop { Serial = ++dropSerial, Data = writer.CopyData() };
            network.SendData(ref drop, DeliveryMethod.ReliableOrdered, false);
            return false;
        }
        if (!placed) return false;
        if (transaction != null)
        {
            if (!transaction.IsCompleted) return false;
            if (!transaction.IsFaulted && !transaction.IsCanceled && transaction.Result.Succeed) return true;
            transaction = null;
            if (!warned) Plugin.Logger.LogWarning($"Last Shift pickup failed for {item.StringTemplateId}. Retrying.");
            warned = true;
        }
        var move = ItemManipulator.Move(item, address, player.InventoryController, simulate: true);
        if (!move.Failed) transaction = player.InventoryController.TryRunNetworkTransaction(move, null);
        return false;
    }
}
