using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using CommonAssets.Scripts.Game;
using Diz.Jobs;
using EFT.InventoryLogic;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Components;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace LastShift.Fika;

/// <summary>The only part that knows Fika. The plugin loads it when Fika is there.</summary>
public sealed class Link : ITeamLink
{
    public static void Start()
    {
        new DownPatch().Enable();
        new LoadPatch().Enable();
        new LoadPoolsPatch().Enable();
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(created => Listen(created.Manager));
        FikaEventDispatcher.SubscribeEvent<FikaGameCreatedEvent>(created => Prepare(created.Game));
        Team.Connect(new Link());
    }

    public bool InRaid => FikaGlobals.NetworkManager != null && (FikaBackendUtils.IsServer || FikaBackendUtils.IsClient);

    public bool IsHost => FikaBackendUtils.IsServer;

    public string HostId => FikaBackendUtils.GroupId;

    public IEnumerable<Player> Others => CoopHandler.TryGetCoopHandler(out var handler)
        ? handler.HumanPlayers.Where(player => player != null && !player.IsYourPlayer).ToList()
        : Enumerable.Empty<Player>();

    public bool HasConnections => Singleton<FikaServer>.Instantiated && Singleton<FikaServer>.Instance.NetServer.ConnectedPeersCount > 0;

    public bool IsBot(Player player)
    {
        return player.IsAI || player.TryCast<FikaPlayer>()?.IsObservedAI == true;
    }

    public void Send(byte[] message)
    {
        var packet = new LastShiftPacket { Sender = Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId ?? "", Message = message };
        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
    }

    public byte[] Pack(Item item)
    {
        var writer = new NetDataWriter();
        writer.PutItem(item);
        return writer.CopyData();
    }

    public Item Unpack(byte[] item)
    {
        return new NetDataReader(item).GetItem();
    }

    public void Stop(bool survived)
    {
        if (FikaGlobals.FikaGame is not CoopGame game)
        {
            Team.LogError("There is no Fika raid to leave.");
            return;
        }

        string exit = null;
        foreach (var point in ExfiltrationController.Instance.EligiblePoints(game.Profile))
        {
            exit = point.Settings.Name;
            break;
        }

        game.Stop(Singleton<GameWorld>.Instance.MainPlayer.ProfileId, survived ? ExitStatus.Survived : ExitStatus.Killed, exit);
    }

    private static void Listen(IFikaNetworkManager manager)
    {
        // The host is told who sent it, and expects to be asked for that.
        if (FikaBackendUtils.IsServer)
        {
            manager.RegisterPacket<LastShiftPacket, NetPeer>((packet, _) => Team.Received(packet.Sender, packet.Message));
        }
        else
        {
            manager.RegisterPacket<LastShiftPacket>(packet => Team.Received(packet.Sender, packet.Message));
        }
    }

    private static void Prepare(IFikaGame created)
    {
        try
        {
            // Before the character goes to the host, so that nobody ever sees the player's own gear in a run.
            var game = (CoopGame)created;
            Team.RaidCreated(game.Profile, game.Location?.Id);
        }
        catch (Exception exception)
        {
            Team.LogError($"Could not prepare the run with Fika. {exception}");
        }
    }
}

public struct LastShiftPacket : INetSerializable
{
    public string Sender;
    public byte[] Message;

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(Sender);

        // Fika's own way for byte arrays ends at 64 KB.
        writer.Put(Message.Length);
        writer.Put(Message);
    }

    public void Deserialize(NetDataReader reader)
    {
        Sender = reader.GetString();
        Message = new byte[Math.Clamp(reader.GetInt(), 0, reader.AvailableBytes)];
        reader.GetBytes(Message, Message.Length);
    }
}

/// <summary>Fika can let players be revived in its own way, and then the game's own hook never hears of it.</summary>
public class DownPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ClientHealthController), nameof(ClientHealthController.Kill));
    }

    [PatchPrefix]
    public static bool PatchPrefix(ClientHealthController __instance, EDamageType damageType)
    {
        try
        {
            return !Team.CatchDeath(__instance.Player, damageType);
        }
        catch (Exception exception)
        {
            Team.LogError($"Could not catch a death. {exception}");
            return true;
        }
    }
}

/// <summary>
/// The host lets an enemy in once everyone has loaded it, and everyone loads at a low priority. That is fine for a few enemies
/// now and then, but the players would wait half a minute for a whole wave.
/// </summary>
public class LoadPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return Loading(typeof(ObjectsFactory.PoolsCategory));
    }

    [PatchPrefix]
    public static void PatchPrefix(ref YieldDelegate yield)
    {
        Hurry(ref yield);
    }

    internal static MethodBase Loading(Type first)
    {
        return typeof(ObjectsFactory).GetMethods().Single(method => method.Name == nameof(ObjectsFactory.LoadBundlesAndCreatePools) && method.GetParameters()[0].ParameterType == first && method.GetParameters()[3].ParameterType == typeof(YieldDelegate));
    }

    internal static void Hurry(ref YieldDelegate yield)
    {
        if (Team.OwnsRaid)
        {
            yield = JobYieldPriority.Immediate;
        }
    }
}

/// <summary>The other way to ask for the same.</summary>
public class LoadPoolsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return LoadPatch.Loading(typeof(ObjectsFactory.Pools));
    }

    [PatchPrefix]
    public static void PatchPrefix(ref YieldDelegate yield)
    {
        LoadPatch.Hurry(ref yield);
    }
}
