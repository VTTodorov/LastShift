using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using JsonType;
using UnityEngine;
using UnityEngine.AI;

namespace LastShift;

internal sealed record Death(WildSpawnType Role, bool ByPlayer, bool Head, float Metres, Vector3 Place);

/// <summary>Sends in the waves and keeps them coming at the player.</summary>
internal static class Enemies
{
    private const float SecondsBetweenOrders = 0.4f;
    private const float SecondsUntilScavsFetched = 35;
    private const float SecondsUntilOthersFetched = 15;
    private const float SecondsToArrive = 60;

    // They are there within 10 seconds, or not at all.
    private const float SecondsUntilReplaced = 13;
    private const float SecondsToLookAround = 4;
    private const float SecondsBetweenReports = 10;
    private const float FarMetres = 45;
    private const float RerouteMetres = 5;
    private const float SecondsBetweenRoutes = 3;
    private const float SprintMetres = 15;
    private const float CloseMetres = 5;

    // Someone right below the player is not close, but a whole floor away.
    private const float CloseHeight = 2;

    private static readonly RollCall Wave = new();
    private static readonly StuckRules Stuck = new();
    private static readonly Dictionary<string, Player> Alive = new();
    private static readonly HashSet<IntPtr> Ours = new();
    private static readonly HashSet<string> Credited = new();
    private static readonly HashSet<string> BlockedNames = new();
    private static readonly Dictionary<string, float> LastSawPlayer = new();
    private static readonly Dictionary<string, (Vector3 Place, float Time)> Routes = new();
    private static float _nextReport;
    private static float _nextReplacement;
    private static float _started;
    private static float _arriveBy;
    private static float _nextOrder;

    /// <summary>Who of the wave died since the last look.</summary>
    public static List<Death> NewDeaths { get; } = new();

    public static int Left => Coop.Client?.Left ?? (Alive.Count + Wave.Missing().Count);
    internal static void StartRemoteWave() => _started = Time.time;

    public static void Send(IReadOnlyList<(string Role, int Count)> wave)
    {
        Wave.Clear();
        Alive.Clear();
        _started = Time.time;
        _arriveBy = Time.time + SecondsToArrive;
        _nextReplacement = Time.time + SecondsUntilReplaced;
        _nextOrder = 0;
        foreach (var player in Hostile())
        {
            // Whoever is still around from before counts for this wave too.
            Wave.Want(RoleOf(player));
        }

        foreach (var (role, count) in wave)
        {
            for (var i = 0; i < count; i++)
            {
                Wave.Want(role);
                TrySend(role);
            }
        }
    }

    /// <summary>Nobody is left for the next run.</summary>
    public static void Purge()
    {
        if (Coop.Client != null)
        {
            Coop.Client.Purge();
            return;
        }

        foreach (var player in Hostile())
        {
            player.ActiveHealthController?.Kill(EDamageType.Bullet);
        }
    }

    /// <returns>Whether the wave is over.</returns>
    public static bool Tick()
    {
        NewDeaths.Clear();
        if (Coop.Client != null)
            return Coop.Client.ReadWave();
        var now = new Dictionary<string, Player>();
        foreach (var player in Hostile())
        {
            now[player.ProfileId] = player;
            if (!Coop.Hosting) WaveCleanup.Remember(player.ProfileId);
            Wave.See(player.ProfileId, RoleOf(player));
        }

        foreach (var (id, player) in Alive)
        {
            if (!now.ContainsKey(id))
            {
                NewDeaths.Add(Describe(player));
            }
        }

        Alive.Clear();
        foreach (var (id, player) in now)
        {
            Alive[id] = player;
        }

        var age = Time.time - _started;
        var missing = Wave.Missing();
        if (missing.Count > 0 && Time.time > _arriveBy)
        {
            LastShiftPlugin.LogSource.LogWarning($"{missing.Count} of {Wave.Expected} enemies never arrived.");
            if (Coop.Hosting && Wave.Seen == 0)
            {
                // No free wins when a host's bot system was slow to start.
                _arriveBy = Time.time + SecondsToArrive;
                _nextReplacement = Time.time;
            }
            else Wave.StopWaiting();
        }
        else if (missing.Count > 0 && Time.time >= _nextReplacement)
        {
            // The game sometimes makes two of them with the same id, and then the second one does not appear.
            _nextReplacement = Time.time + SecondsUntilReplaced;
            LastShiftPlugin.LogSource.LogInfo($"Replacing {string.Join(", ", missing)}, who did not arrive.");
            missing.ForEach(TrySend);
        }

        if (Time.time >= _nextOrder)
        {
            _nextOrder = Time.time + SecondsBetweenOrders;
            HuntPlayer(age);
        }

        return Left == 0;
    }

    private static Death Describe(Player player)
    {
        try
        {
            // The body is still there, and remembers what hit it last.
            var me = Coop.Hosting ? Coop.Target : Singleton<GameWorld>.Instance.MainPlayer;
            var credited = Credited.Remove(player.ProfileId);
            return new(player.Profile.Info.Settings.Role, credited || player.LastAggressor?.ProfileId == me.ProfileId, !credited && player.LastBodyPart == EBodyPart.Head, Vector3.Distance(player.Position, me.Position), player.Position);
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogWarning($"Could not tell how an enemy died. {exception.Message.Split('\n')[0]}");
            return new(WildSpawnType.assault, false, false, 0, Vector3.zero);
        }
    }

    private static string RoleOf(Player player)
    {
        return player.Profile.Info.Settings.Role.ToString();
    }

    public static IEnumerable<Player> Hostile()
    {
        var found = new List<Player>();
        foreach (var player in Singleton<GameWorld>.Instance.AllAlivePlayersList)
        {
            if (player != null && !player.IsYourPlayer && Coop.IsBot(player) && player.HealthController?.IsAlive == true)
            {
                found.Add(player);
            }
        }

        return found;
    }

    private static void TrySend(string role)
    {
        try { Send(role); }
        catch (Exception ex) when (Coop.Hosting)
        {
            // Keep the missing bot in the normal replacement queue. Do not
            // replay the whole wave after a partially successful request.
            LastShiftPlugin.LogSource.LogWarning($"Headless could not spawn {role}: {ex.Message}");
        }
    }

    private static void Send(string role)
    {
        var controller = Singleton<IBotGame>.Instance.BotsController;
        BotZone zone = null;
        foreach (var candidate in controller.BotSpawner._allBotZones)
        {
            if (candidate != null && !candidate.SnipeZone && candidate.SpawnPoints != null && candidate.SpawnPoints.Length > 0)
            {
                zone = candidate;
                break;
            }
        }

        var wave = new BossLocationSpawn
        {
            BossName = role,
            BossChance = 100,
            BossZone = zone?.NameZone ?? "",
            BossPlayer = false,
            BossDifficult = "normal",
            BossEscortType = role,
            BossEscortDifficult = "normal",
            BossEscortAmount = "0",
            Time = -1,
            Delay = 0,
            TriggerId = "",
            TriggerName = "",
            IgnoreMaxBots = true,
            ForceSpawn = true
        };
        wave.Init();
        Ours.Add(wave.Pointer);
        controller.ActivateBotsByWave(wave);
    }

    public static float Age => Time.time - _started;

    /// <summary>For an enemy that a perk kills or hurts, which the game does not know about.</summary>
    public static void Credit(Player enemy)
    {
        Credited.Add(enemy.ProfileId);
    }

    public static bool IsOurs(BossLocationSpawn wave)
    {
        return wave != null && Ours.Contains(wave.Pointer);
    }

    public static void Blocked(string what)
    {
        if (BlockedNames.Add(what ?? "someone"))
        {
            LastShiftPlugin.Detail($"Kept the game's own {what} out.");
        }
    }

    public static void Reset()
    {
        Wave.Clear();
        Alive.Clear();
        Ours.Clear();
        Credited.Clear();
        BlockedNames.Clear();
        LastSawPlayer.Clear();
        Routes.Clear();
        Stuck.Clear();
    }

    /// <summary>Bots would otherwise stay where they are until they see or hear something.</summary>
    private static void HuntPlayer(float age)
    {
        var me = Coop.Hosting ? Coop.Target : Singleton<GameWorld>.Instance.MainPlayer;
        var report = new List<string>();
        foreach (var player in Hostile())
        {
            var bot = player.AIData?.BotOwner;
            if (bot == null || bot.IsDead || bot.BotState != EBotState.Active)
            {
                report.Add("not ready");
                if (StuckStepOf(player, false) == StuckStep.Replace)
                {
                    Replace(player);
                }

                continue;
            }

            try
            {
                report.Add(Hunt(player, bot, me, age));
            }
            catch (Exception exception)
            {
                report.Add($"failed: {exception.Message.Split('\n')[0]}");
            }
        }

        if (Time.time >= _nextReport)
        {
            _nextReport = Time.time + SecondsBetweenReports;
            LastShiftPlugin.Detail($"Enemies: {string.Join("; ", report)}.");
        }
    }

    private static string Hunt(Player player, BotOwner bot, Player me, float age)
    {
        var role = player.Profile.Info.Settings.Role;
        var distance = Vector3.Distance(player.Position, me.Position);
        var target = me.Cast<IPlayer>();
        var known = bot.EnemiesController.EnemyInfos.TryGetValue(target, out var enemy) && enemy != null;
        var stuck = StuckStepOf(player, known && enemy.IsVisible);
        if (stuck == StuckStep.Replace)
        {
            Replace(player);
            return $"{role} {distance:0} m, stuck and replaced";
        }

        if (stuck == StuckStep.Move && FindPlace(me, out var free))
        {
            LastShiftPlugin.LogSource.LogInfo($"{role} was stuck at {player.Position}, {distance:0} m from the player at {me.Position}. Moved to {free}.");
            bot.StopMove();
            bot.Mover.AllowTeleport();
            bot.Mover.Teleport(free);
            Routes.Remove(player.ProfileId);
            return $"{role} {distance:0} m, stuck and moved";
        }

        if (!known)
        {
            bot.BotsGroup.ReportAboutEnemy(target, EEnemyPartVisibleType.Sence, bot);
            return $"{role} {distance:0} m, did not know the player";
        }

        if (Yards.IsClosed(player.Position))
        {
            bot.StopMove();
            bot.Mover.AllowTeleport();
            bot.Mover.Teleport(FindPlace(me, out var inside) ? inside : Yards.Inside);
            return $"{role} {distance:0} m, brought inside";
        }

        if (enemy.IsVisible)
        {
            // From here on the game's own fighting is better.
            LastSawPlayer[player.ProfileId] = Time.time;
            return $"{role} {distance:0} m, sees the player";
        }

        if (Time.time - LastSawPlayer.GetValueOrDefault(player.ProfileId, -SecondsToLookAround) < SecondsToLookAround)
        {
            return $"{role} {distance:0} m, just lost sight";
        }

        bot.StandBy.Activate();
        bot.BotsGroup.SetEnemyPos(target, me.Position, EEnemyPartVisibleType.Sence);
        enemy.PersonalLastPos = me.Position;
        if (bot.Memory.GoalEnemy == null)
        {
            bot.Memory.GoalEnemy = enemy;
        }

        // Scavs run all the way by themselves. The others are slower, however often they are told.
        var fetch = age > (role == WildSpawnType.cursedAssault ? SecondsUntilScavsFetched : SecondsUntilOthersFetched);
        if (fetch && distance > FarMetres && FindPlace(me, out var place))
        {
            bot.StopMove();
            bot.Mover.AllowTeleport();
            bot.Mover.Teleport(place);
            return $"{role} {distance:0} m, fetched";
        }

        if (distance <= CloseMetres && Math.Abs(player.Position.y - me.Position.y) < CloseHeight)
        {
            return $"{role} {distance:0} m, close";
        }

        bot.SetPose(1);
        bot.SetTargetMoveSpeed(1);

        // Only when needed, because they stop for a moment each time. The game's own plans keep sending them elsewhere.
        var route = Routes.GetValueOrDefault(player.ProfileId, (Place: Vector3.zero, Time: -SecondsBetweenRoutes));
        var routeAge = Time.time - route.Time;
        var rerouted = routeAge >= SecondsBetweenRoutes || (routeAge >= 1 && Vector3.Distance(route.Place, me.Position) > RerouteMetres);
        if (rerouted)
        {
            Routes[player.ProfileId] = (me.Position, Time.time);
            bot.GoToPoint(me.Position, false);
        }

        bot.Sprint(distance > SprintMetres, false);
        return $"{role} {distance:0} m, on the way at {player.Velocity.magnitude:0.0} m/s ({bot.Brain.ActiveLayerName()}{(rerouted ? ", rerouted" : "")})";
    }

    private static StuckStep StuckStepOf(Player player, bool busy)
    {
        var place = player.Position;
        return Stuck.Next(player.ProfileId, place.x, place.y, place.z, Time.time, busy);
    }

    /// <summary>For someone who cannot be moved. Another one of the same kind comes, so that the wave stays as big as it was.</summary>
    private static void Replace(Player player)
    {
        var role = RoleOf(player);
        LastShiftPlugin.LogSource.LogInfo($"{role} was stuck at {player.Position} and could not be moved. Sending another one.");
        Stuck.Forget(player.ProfileId);
        player.ActiveHealthController?.Kill(EDamageType.Bullet);
        TrySend(role);
        Wave.Want(role);
        _nextReplacement = Time.time + SecondsUntilReplaced;
        _arriveBy = Time.time + SecondsToArrive;
    }

    /// <summary>Somewhere near that the player cannot see.</summary>
    private static bool FindPlace(Player me, out Vector3 place)
    {
        // The player may stand on something that the enemies cannot walk on, and then no way would lead there.
        var goal = NavMesh.SamplePosition(me.Position, out var floor, 3, NavMesh.AllAreas) ? floor.position : me.Position;
        var path = new NavMeshPath();
        for (var i = 0; i < 15; i++)
        {
            var angle = UnityEngine.Random.Range(0f, 2 * Mathf.PI);
            var spot = me.Position + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * UnityEngine.Random.Range(25f, 40f);
            if (NavMesh.SamplePosition(spot, out var ground, 6, NavMesh.AllAreas)
                && Vector3.Distance(ground.position, me.Position) > 20
                && !Yards.IsClosed(ground.position)
                && Physics.Linecast(me.Position + Vector3.up * 1.6f, ground.position + Vector3.up * 1.5f, LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain"))
                && NavMesh.CalculatePath(ground.position, goal, NavMesh.AllAreas, path)
                && path.status == NavMeshPathStatus.PathComplete)
            {
                place = ground.position;
                return true;
            }
        }

        place = default;
        return false;
    }
}
