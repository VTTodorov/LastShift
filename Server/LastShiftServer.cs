using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Bot;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Services.InRaid;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Utils;

namespace LastShiftServer;

public sealed class LastShiftMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.vttodorov.lastshift";
    public string Name { get; init; } = "LastShift";
    public string Author { get; init; } = "VTTodorov";
    public List<string> Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("1.3.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.1");
    public List<string> Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range> ModDependencies { get; init; }
    public string Url { get; init; } = "https://github.com/VTTodorov/LastShift";
    public string License { get; init; } = "MIT";
    public bool HasPrepatcher { get; init; }
}

[Injectable]
public sealed class LastShiftPreload(IEnumerable<IRuntimePatch> patches, LocaleTable locales) : IOnLoad
{
    // The client puts this map next to Factory.
    private const string MapId = "6b34f1a05c0a5e0000000001";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        foreach (var patch in patches)
        {
            if (patch.GetType().Assembly == typeof(LastShiftPreload).Assembly)
            {
                patch.Enable();
            }
        }

        foreach (var locale in locales.Global.Values)
        {
            locale.AddTransformer(entries =>
            {
                if (entries != null)
                {
                    entries[MapId + " Name"] = "Last Shift";
                    entries[MapId + " Description"] = "Wave after wave at the plant. Your own gear stays safe.";
                }

                return entries;
            });
        }

        return Task.CompletedTask;
    }
}

/// <summary>Who wants the next Factory raid to be a run, and whose current raid is one.</summary>
internal static class Runs
{
    // Whether the map has to be emptied for it too, and not only the character protected.
    public static readonly ConcurrentDictionary<string, bool> Wanted = new();

    // On disk, because a server that restarts during a run must still know not to save its result.
    private static readonly string Folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Runs).Assembly.Location) ?? ".", "runs");

    public static bool IsActive(string session)
    {
        return File.Exists(FileOf(session));
    }

    public static void SetWaves(string session, int waves)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FileOf(session), waves.ToString());
    }

    /// <returns>Whether there was a run, and how many waves were survived in it.</returns>
    public static bool Finish(string session, out int waves)
    {
        waves = 0;
        if (!IsActive(session))
        {
            return false;
        }

        // A file that was cut short only costs the pay.
        _ = int.TryParse(File.ReadAllText(FileOf(session)), out waves);
        File.Delete(FileOf(session));
        return true;
    }

    private static string FileOf(string session)
    {
        return System.IO.Path.Combine(Folder, session + ".txt");
    }

    public static bool IsFactory(string location)
    {
        return location != null && location.StartsWith("factory4", StringComparison.OrdinalIgnoreCase);
    }
}

public record WaveRequest : IRequestData
{
    public int Wave { get; set; }
}

public record JoinRequest : IRequestData
{
    public string Host { get; set; } = "";
    public bool Chosen { get; set; }
}

public record ScoreRequest : IRequestData
{
    public int Points { get; set; }
    public int Waves { get; set; }
    public int Kills { get; set; }
    public bool Survived { get; set; }
}

/// <summary>The foreman pays for every run, however it ended. No trader does it, so that the pay stays apart from the rewards of quests.</summary>
[Injectable]
public sealed class Paymaster(MailSendService mail, SaveServer saves, ISptLogger<Paymaster> logger)
{
    private const int RoublesPerPointSurvived = 10;
    private const int RoublesPerPointFailed = 5;
    private const int MostPoints = 10_000_000;
    private const int LargestStack = 500_000;
    private const long SecondsToCollect = 30 * 24 * 60 * 60;

    private static readonly MongoId Roubles = new("5449016a4bdc2d6f028b456f");
    private static readonly MongoId ForemanId = new("6b34f1a05c0a5e0000000002");

    private static readonly string[] Praise =
    [
        "You walked out of there on your own feet. Good work. Here is your full pay.",
        "The plant is quiet and you are alive. That is worth full pay.",
        "Not many come back from that shift. You did. Full pay, as agreed."
    ];

    private static readonly string[] Comfort =
    [
        "They carried you out, but you made them pay for it. Here is half, for your trouble.",
        "Not your best shift. Half pay, and try to stay on your feet next time.",
        "You went down fighting. Half pay is what I give for that."
    ];

    /// <returns>The roubles that were sent.</returns>
    public async Task<int> Pay(MongoId session, ScoreRequest run, CancellationToken cancellationToken)
    {
        var points = Math.Clamp(run.Points, 0, MostPoints);
        var pay = points * (run.Survived ? RoublesPerPointSurvived : RoublesPerPointFailed);
        if (pay == 0)
        {
            return 0;
        }

        var money = new List<Item>();
        for (var left = pay; left > 0; left -= LargestStack)
        {
            money.Add(new Item { Id = new MongoId(), Template = Roubles, Upd = new Upd { StackObjectsCount = Math.Min(left, LargestStack) } });
        }

        var words = run.Survived ? Praise : Comfort;
        var text = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{words[Random.Shared.Next(words.Length)]}\n\nLast Shift: {points:N0} points, {run.Waves} wave{(run.Waves == 1 ? "" : "s")} cleared, {run.Kills} kill{(run.Kills == 1 ? "" : "s")}. {pay:N0} roubles.");
        var foreman = Foreman();
        Introduce(session, foreman);
        mail.SendUserMessageToPlayer(session, foreman, text, money, SecondsToCollect);
        await saves.SaveProfileAsync(session, cancellationToken);
        logger.Info($"Last Shift: paid {pay} roubles for {points} points, {(run.Survived ? "survived" : "failed")}.");
        return pay;
    }

    private static UserDialogInfo Foreman()
    {
        return new()
        {
            Id = ForemanId,
            Aid = 0,
            Info = new() { Nickname = "Shift Foreman", Side = "Bear", Level = 1, MemberCategory = MemberCategory.Default, SelectedMemberCategory = MemberCategory.Default }
        };
    }

    /// <summary>The server does not write down who a conversation is with, and then it has no name in the game.</summary>
    private void Introduce(MongoId session, UserDialogInfo sender)
    {
        var conversations = saves.GetProfile(session).DialogueRecords ??= new();
        if (!conversations.TryGetValue(sender.Id, out var conversation))
        {
            conversation = new() { Id = sender.Id, Type = MessageType.UserMessage, Messages = new(), Pinned = false, New = 0, AttachmentsNew = 0 };
            conversations[sender.Id] = conversation;
        }

        conversation.Users ??= new();
        if (!conversation.Users.Exists(user => user.Id == sender.Id))
        {
            conversation.Users.Add(sender);
        }
    }
}

[Injectable]
public class LastShiftRouter(JsonUtil jsonUtil, Paymaster paymaster) : StaticRouter(jsonUtil,
[
    new RouteAction<ScoreRequest>("/lastshift/score", async (_, request, session, _, cancellationToken) =>
        $"paid {await paymaster.Pay(session, request, cancellationToken)}"),
    new RouteAction<EmptyRequestData>("/lastshift/on", (_, _, session, _, _) =>
    {
        Runs.Wanted[session.ToString()] = true;
        return ValueTask.FromResult("yes");
    }),
    new RouteAction<EmptyRequestData>("/lastshift/off", (_, _, session, _, _) =>
    {
        Runs.Wanted.TryRemove(session.ToString(), out _);
        return ValueTask.FromResult("yes");
    }),
    new RouteAction<EmptyRequestData>("/lastshift/active", (_, _, session, _, _) =>
        ValueTask.FromResult(Runs.IsActive(session.ToString()) ? "yes" : "no")),
    // With Fika, somebody is about to join another player's raid, which is a run already if it ever becomes one.
    new RouteAction<JoinRequest>("/lastshift/join", (_, request, session, _, _) =>
    {
        // The host's id becomes part of a path.
        var joins = MongoId.IsValidMongoId(request.Host) && Runs.IsActive(request.Host);
        if (joins || request.Chosen)
        {
            // Everyone has the same map, so a guest who is wrong here must not empty it.
            Runs.Wanted[session.ToString()] = joins;
        }
        else
        {
            Runs.Wanted.TryRemove(session.ToString(), out _);
        }

        return ValueTask.FromResult(joins || request.Chosen ? "yes" : "no");
    }),
    new RouteAction<WaveRequest>("/lastshift/wave", (_, request, session, _, _) =>
    {
        if (Runs.IsActive(session.ToString()))
        {
            Runs.SetWaves(session.ToString(), request.Wave);
        }

        return ValueTask.FromResult("yes");
    })
]);

/// <summary>Empties Factory for a run: the game's own enemies, exits to other maps and loot would get in the way.</summary>
[Injectable]
public sealed class RaidStartPatch : AbstractPatch
{
    private const int Minutes = 240;

    private static ISptLogger<RaidStartPatch> _logger;

    public RaidStartPatch(ISptLogger<RaidStartPatch> logger) : base("com.vttodorov.lastshift")
    {
        _logger = logger;
    }

    protected override MethodBase GetTargetMethod()
    {
        return typeof(LocationLifecycleService).GetMethod(nameof(LocationLifecycleService.StartLocalRaidAsync))
            ?? throw new InvalidOperationException("Could not find StartLocalRaidAsync.");
    }

    // First, because Fika's own hook replaces the method.
    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    public static void Prefix(MongoId sessionId)
    {
        // Left over if the game closed during a run.
        Runs.Finish(sessionId.ToString(), out _);
    }

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, StartLocalRaidRequestData request, ref Task<StartLocalRaidResponseData> __result)
    {
        var isPmc = !string.Equals(request.PlayerSide, "savage", StringComparison.OrdinalIgnoreCase);
        if (isPmc && Runs.IsFactory(request.Location) && Runs.Wanted.TryRemove(sessionId.ToString(), out var emptiesMap))
        {
            __result = Prepare(sessionId, __result, emptiesMap);
        }
    }

    private static async Task<StartLocalRaidResponseData> Prepare(MongoId sessionId, Task<StartLocalRaidResponseData> original, bool emptiesMap)
    {
        var response = await original;
        if (emptiesMap)
        {
            Empty(response.LocationLoot);
        }

        Runs.SetWaves(sessionId.ToString(), 0);
        _logger.Info("Last Shift: this raid is a run. Nothing that happens in it changes the character.");
        return response;
    }

    /// <param name="map">A copy made for this raid, so the map itself stays as it is. With Fika everyone in the raid gets the same one.</param>
    private static void Empty(LocationBase map)
    {
        map.Waves = [];
        map.BossLocationSpawn = [];
        map.Transits = [];

        // Nobody starts in the areas that the client closes.
        map.SpawnPointParams = map.SpawnPointParams.Where(point => !LastShift.ClosedAreas.Contain((float)point.Position.X, (float)point.Position.Y, (float)point.Position.Z)).ToList();

        // Only the crates themselves stay, without what is in them. The game wants to know about those.
        map.Loot = map.Loot.Where(spot => spot.IsContainer).Select(spot => spot with { Items = spot.Items.Take(1).ToList() }).ToList();
        map.OldSpawn = false;
        map.NewSpawn = false;
        map.OfflineOldSpawn = false;
        map.OfflineNewSpawn = false;
        map.NonWaveGroupScenario.IsEnabled = false;
        map.EscapeTimeLimit = Minutes;
        map.EscapeTimeLimitPVE = Minutes;
        map.EscapeTimeLimitCoop = Minutes;
    }
}

/// <summary>Leaves the character as it was before a run. The raid's result is thrown away, whatever it is.</summary>
[Injectable]
public sealed class RaidEndPatch : AbstractPatch
{
    private static BotLootCacheService _botLoot;
    private static ProfileActivityService _activity;
    private static RagfairConfig _ragfair;
    private static HideoutConfig _hideout;
    private static ISptLogger<RaidEndPatch> _logger;

    public RaidEndPatch(BotLootCacheService botLoot, ProfileActivityService activity, RagfairConfig ragfair, HideoutConfig hideout,
        ISptLogger<RaidEndPatch> logger) : base("com.vttodorov.lastshift")
    {
        _botLoot = botLoot;
        _activity = activity;
        _ragfair = ragfair;
        _hideout = hideout;
        _logger = logger;
    }

    protected override MethodBase GetTargetMethod()
    {
        return typeof(LocationLifecycleService).GetMethod(nameof(LocationLifecycleService.EndLocalRaidAsync))
            ?? throw new InvalidOperationException("Could not find EndLocalRaidAsync.");
    }

    [PatchPrefix]
    public static bool Prefix(MongoId sessionId, EndLocalRaidRequestData request, ref Task __result)
    {
        if (!Runs.IsFactory(request.ServerId) || !Runs.Finish(sessionId.ToString(), out var waves))
        {
            return true;
        }

        __result = End(sessionId, waves, request);
        return false;
    }

    private static Task End(MongoId sessionId, int waves, EndLocalRaidRequestData request)
    {
        _botLoot.ClearCache();
        _activity.SetInRaid(sessionId, false);
        _ragfair.RunIntervalSeconds = _ragfair.RunIntervalValues.OutOfRaid;
        _hideout.RunIntervalSeconds = _hideout.RunIntervalValues.OutOfRaid;

        var survived = request.Results.IsPlayerSurvived();
        _logger.Info($"Last Shift: run over after {waves} wave(s), {(survived ? "survived" : "not survived")}. The character was left as it was.");
        return Task.CompletedTask;
    }
}
