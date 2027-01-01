using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Common.Http;
using UnityEngine;

namespace LastShift;

/// <summary>What the mod needs from Fika. Only LastShift.Fika.dll knows Fika itself, so that everything works without it.</summary>
public interface ITeamLink
{
    /// <summary>Whether the raid that runs or starts now is one of Fika's.</summary>
    bool InRaid { get; }

    bool IsHost { get; }

    /// <summary>The player who hosts, also right before the raid.</summary>
    string HostId { get; }

    /// <summary>The others in this raid who are people.</summary>
    IEnumerable<Player> Others { get; }

    bool IsBot(Player player);

    /// <summary>To everyone else in the raid, in the order of the calls.</summary>
    void Send(byte[] message);

    byte[] Pack(Item item);

    Item Unpack(byte[] item);

    /// <summary>Whether somebody would be thrown out of the raid if the host left now.</summary>
    bool HasConnections { get; }

    void Stop(bool survived);
}

/// <summary>The other players of a run. Without them, or without Fika, nothing here does anything.</summary>
public static class Team
{
    private const float SecondsBetweenReports = 1;
    private const float ReviveMetres = 2;
    private const float SecondsToRevive = 5;

    private static readonly TeamRules Members = new();
    private static readonly List<DeathReport> Deaths = new();
    private static ITeamLink _link;
    private static TeamState _sentState;
    private static MemberStatus _sentStatus;
    private static float _nextState;
    private static float _nextStatus;
    private static float _helped;
    private static bool _versionReported;
    private static float _quietUntil;

    /// <summary>Fika is there, but the part for it did not load.</summary>
    internal static bool IsBroken { get; set; }

    /// <summary>What the host said last. Nothing for the host.</summary>
    internal static TeamState State { get; private set; }

    internal static bool InRaid => _link?.InRaid == true;

    /// <summary>Somebody else decides how the run goes.</summary>
    internal static bool IsGuest => InRaid && !_link.IsHost;

    /// <summary>Somebody else is there.</summary>
    internal static bool IsShared => InRaid && (IsGuest || _link.Others.Any());

    internal static string HostId => _link?.HostId;

    internal static IEnumerable<Player> Others => InRaid ? _link.Others.Where(player => player != null && player.HealthController?.IsAlive == true) : Array.Empty<Player>();

    /// <summary>Those who have the mod and are still connected. A body stays behind when somebody drops out.</summary>
    internal static IEnumerable<Player> Mates => Others.Where(player => Members.IsSpeaking(player.ProfileId, Time.time));

    /// <summary>Also those who did not say anything yet, because they will need the same gear.</summary>
    internal static HashSet<string> Reachable => Others.Select(player => player.ProfileId).Where(id => !Members.IsGone(id, Time.time)).ToHashSet();

    private static IEnumerable<string> OtherIds => Others.Select(player => player.ProfileId);

    public static void Connect(ITeamLink link)
    {
        _link = link;
        LastShiftPlugin.LogSource.LogInfo("Fika is there, so runs can be played together.");
    }

    public static void LogError(string text)
    {
        LastShiftPlugin.LogSource.LogError(text);
    }

    /// <summary>Fika makes its raids in its own way, which the usual hook does not see.</summary>
    public static void RaidCreated(Profile profile, string location)
    {
        Reset();
        Run.Prepare(profile, location);
    }

    public static bool OwnsRaid => Run.OwnsRaid;

    public static bool CatchDeath(Player player, EDamageType type)
    {
        return Run.CatchDeath(player, type);
    }

    internal static void Reset()
    {
        Members.Clear();
        Deaths.Clear();
        State = null;
        _sentState = null;
        _sentStatus = null;
        _nextState = _nextStatus = _helped = 0;
        TeamGear.Reset();
    }

    internal static bool IsBot(Player player)
    {
        return InRaid ? _link.IsBot(player) : player.IsAI;
    }

    internal static bool IsDown(Player player)
    {
        return player.IsYourPlayer ? Run.IsLying : InRaid && Members.IsDown(player.ProfileId);
    }

    /// <summary>Whom enemies can go for. Everyone if nobody is up, because that is over in a moment.</summary>
    internal static List<Player> Targets(Player me)
    {
        var all = Mates.Prepend(me).ToList();
        var up = all.Where(player => !IsDown(player)).ToList();
        return up.Count > 0 ? up : all;
    }

    internal static int Size => 1 + Mates.Count();

    internal static string ReadyText(int run, int wave)
    {
        var (ready, all) = (Members.Ready(OtherIds, run, wave, Time.time), Members.Speakers(OtherIds, Time.time));
        return $"{ready + 1} of {all + 1} ready";
    }

    internal static bool AllReady(int run, int wave)
    {
        return Members.AllReady(OtherIds, run, wave, Time.time);
    }

    internal static bool OthersDown(int run)
    {
        return Members.AllDown(OtherIds, run, Time.time);
    }

    internal static bool OthersHave(int run, Func<MemberStatus, bool> what)
    {
        return Members.Any(OtherIds, run, Time.time, what);
    }

    /// <summary>At every change, and once a second for whoever missed something or came late.</summary>
    internal static void Tell(TeamState state)
    {
        if (!InRaid || !_link.IsHost)
        {
            return;
        }

        var changed = _sentState == null || _sentState with { Seconds = 0, Left = 0 } != state with { Seconds = 0, Left = 0 };
        if (changed || Time.time >= _nextState)
        {
            _nextState = Time.time + SecondsBetweenReports;
            _sentState = state;
            Send(TeamMessages.Write(state));
        }
    }

    internal static void Tell(MemberStatus status)
    {
        if (InRaid && (status != _sentStatus || Time.time >= _nextStatus))
        {
            _nextStatus = Time.time + SecondsBetweenReports;
            _sentStatus = status;
            Send(TeamMessages.Write(status));
        }
    }

    internal static void Tell(List<DeathReport> deaths)
    {
        if (InRaid && _link.IsHost && deaths.Count > 0)
        {
            Send(TeamMessages.Write(deaths));
        }
    }

    /// <summary>The enemies are on the host's side, so only the host can hurt them for a perk.</summary>
    internal static void Hurt(Player enemy, float damage)
    {
        Send(TeamMessages.Write(new HurtRequest(enemy.ProfileId, damage)));
    }

    /// <returns>Who died since the last look, as the host says.</returns>
    internal static List<DeathReport> TakeDeaths()
    {
        var deaths = new List<DeathReport>(Deaths);
        Deaths.Clear();
        return deaths;
    }

    /// <summary>For a player who just went down. What is left from the last time would get them up at once.</summary>
    internal static void ForgetHelp()
    {
        _helped = 0;
    }

    /// <summary>For a player who is down.</summary>
    /// <returns>How far a teammate is with getting them up, from 0 to 1.</returns>
    internal static float Help(Player me)
    {
        var helper = Others.Any(other => !IsDown(other) && Vector3.Distance(other.Position, me.Position) <= ReviveMetres);
        _helped = helper ? _helped + Time.deltaTime : 0;
        return _helped / SecondsToRevive;
    }

    internal static IEnumerable<(Vector3 Place, string Text)> Marks(Player me)
    {
        return Mates.Where(IsDown).Select(other =>
            (other.Position + Vector3.up * 0.8f, $"<color=#FF5050><b>{other.Profile.Nickname} IS DOWN</b></color>\n<color=#FFFFFF>stand next to them, {Vector3.Distance(other.Position, me.Position):0} m</color>"));
    }

    internal static bool HasConnections => InRaid && _link.HasConnections;

    internal static void Stop(bool survived)
    {
        _link.Stop(survived);
    }

    internal static byte[] Pack(Item item)
    {
        return _link.Pack(item);
    }

    internal static Item Unpack(byte[] item)
    {
        return _link.Unpack(item);
    }

    internal static void Send(byte[] message)
    {
        if (InRaid)
        {
            _link.Send(message);
        }
    }

    /// <summary>Called for every message from another player.</summary>
    public static void Received(string sender, byte[] message)
    {
        if (!Run.OwnsRaid || sender == null)
        {
            return;
        }

        try
        {
            using var reader = TeamMessages.Open(message, out var kind);
            if (reader == null)
            {
                if (!_versionReported)
                {
                    _versionReported = true;
                    LastShiftPlugin.LogSource.LogError("A teammate has another version of Last Shift. Everyone needs the same one.");
                }

                return;
            }

            Handle(sender, kind, reader);
        }
        catch (Exception exception)
        {
            if (Time.unscaledTime >= _quietUntil)
            {
                _quietUntil = Time.unscaledTime + 10;
                LastShiftPlugin.LogSource.LogError($"Could not use a teammate's message. {exception}");
            }
        }
    }

    private static void Handle(string sender, MessageKind kind, BinaryReader reader)
    {
        switch (kind)
        {
            case MessageKind.State when IsGuest && sender == HostId:
                State = TeamMessages.ReadState(reader);
                break;
            case MessageKind.Deaths when IsGuest && sender == HostId:
                Deaths.AddRange(TeamMessages.ReadDeaths(reader));
                break;
            case MessageKind.Status:
                Members.Heard(sender, TeamMessages.ReadStatus(reader), Time.time);
                break;
            case MessageKind.Hurt when !IsGuest:
                Enemies.HurtFor(sender, TeamMessages.ReadHurt(reader));
                break;
            case MessageKind.Load:
                TeamGear.Load(sender, TeamMessages.ReadLoad(reader));
                break;
            case MessageKind.Loaded:
                TeamGear.Loaded(sender, TeamMessages.ReadLoaded(reader));
                break;
            case MessageKind.Add:
                TeamGear.Queue(sender, TeamMessages.ReadAdded(reader));
                break;
            case MessageKind.Change:
                TeamGear.Queue(sender, TeamMessages.ReadChanged(reader));
                break;
            case MessageKind.Gone:
                TeamGear.QueueGone(sender, reader.ReadString());
                break;
            case MessageKind.Trash:
                Loot.Trash(reader.ReadString());
                break;
        }
    }

    /// <summary>Whether a guest's raid is a run too. Asked before the raid starts, so that the server protects their gear in time.</summary>
    /// <param name="chosen">Whether they chose Last Shift themselves. Then they are protected in any case.</param>
    internal static bool JoinsRun(bool chosen)
    {
        return RequestHandler.PostJson("/lastshift/join", $"{{\"Host\":\"{HostId}\",\"Chosen\":{(chosen ? "true" : "false")}}}").Contains("yes");
    }
}
