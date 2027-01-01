using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using LastShift.CoopTest;

// Plays a co-op run with two robots in two hidden games, and tells what went wrong.
// CoopTest.exe [folder of the test game] [most minutes]
const string Address = "https://127.0.0.1:6970";
var root = args.Length > 0 ? args[0] : @"C:\SPT-Test";
var minutes = args.Length > 1 ? double.Parse(args[1]) : 25;
var runtime = Path.Combine(root, "SPT_Runtime");
var config = Path.Combine(root, "BepInEx", "config");
var results = Path.Combine(root, "TestResults", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));

if (Process.GetProcessesByName("EscapeFromTarkov").Length > 0)
{
    Console.WriteLine("Tarkov is running. Close it first, or the test would slow it down.");
    return 2;
}

if (await IsHealthy())
{
    Console.WriteLine("There is a test server already. Close it first.");
    return 2;
}

Directory.CreateDirectory(results);
var before = Directory.CreateDirectory(Path.Combine(results, "before")).FullName;
var profiles = Directory.GetFiles(Path.Combine(runtime, "user", "profiles"), "*.json");
var progress = Directory.GetFiles(config, "LastShift.*.json");
var saved = profiles.Concat(progress).ToList();
saved.ForEach(file => File.Copy(file, Path.Combine(before, Path.GetFileName(file))));
var ids = profiles.ToDictionary(file => JsonNode.Parse(File.ReadAllText(file))["info"]["username"].ToString(), file => Path.GetFileNameWithoutExtension(file));
var clock = Stopwatch.StartNew();
var players = new List<(string Role, Process Game)>();
string stopped = null;

using (var desktop = new HiddenDesktop())
{
    Console.WriteLine($"Results: {results}");
    var server = desktop.Start(Path.Combine(runtime, "SPT.Server.exe"), "", runtime, true);
    while (!await IsHealthy())
    {
        if (server.HasExited || clock.Elapsed.TotalSeconds > 90)
        {
            Console.WriteLine("The test server did not start.");
            return 2;
        }

        await Task.Delay(1000);
    }

    Environment.SetEnvironmentVariable("LASTSHIFT_ROBOT_FOLDER", results);
    Environment.SetEnvironmentVariable("LASTSHIFT_ROBOT_HOST", ids["CoopHost"]);
    foreach (var (role, name) in new[] { ("host", "CoopHost"), ("guest", "CoopGuest") })
    {
        Environment.SetEnvironmentVariable("LASTSHIFT_ROBOT", role);
        var arguments = "-force-gfx-jobs native -screen-fullscreen 0 -screen-width 1280 -screen-height 720 "
            + $"-token={ids[name]} -config={{'BackendUrl':'{Address}','Version':'live','MatchingVersion':'live'}}";
        players.Add((role, desktop.Start(Path.Combine(root, "EscapeFromTarkov.exe"), arguments, root)));
        Console.WriteLine($"{clock.Elapsed:mm\\:ss}  The {role} starts.");

        // They share their settings files, and would lock each other out while they start.
        while (role == "host" && players[0].Game.HasExited == false && clock.Elapsed.TotalSeconds < 120 && !HasReached("host", "starting the raid"))
        {
            await Task.Delay(500);
        }
    }

    while (stopped == null && players.Any(player => !IsDone(player.Role)))
    {
        await Task.Delay(1000);
        stopped = players.Where(player => player.Game.HasExited && !IsDone(player.Role)).Select(player => $"The {player.Role}'s game closed by itself.").FirstOrDefault()
            ?? players.Where(player => IsSilent(player.Role)).Select(player => $"The {player.Role}'s game hangs.").FirstOrDefault()
            ?? (clock.Elapsed.TotalMinutes > minutes ? "It took too long." : null)
            ?? (players.Any(player => IsDone(player.Role)) && players.Any(player => !IsDone(player.Role) && IsLeftAlone()) ? "One gave up, so the other one cannot go on." : null);
    }

    // They close by themselves. Whoever does not is ended with this block.
    foreach (var (_, game) in players)
    {
        game.WaitForExit(stopped == null ? 30000 : 3000);
    }

    await Task.Delay(3000);
}

await Task.Delay(1500);
return Summary();

async Task<bool> IsHealthy()
{
    try
    {
        using var client = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { Timeout = TimeSpan.FromSeconds(2) };
        return (await client.GetAsync($"{Address}/health")).IsSuccessStatusCode;
    }
    catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
    {
        return false;
    }
}

bool IsDone(string role) => File.Exists(Path.Combine(results, $"{role}-done.txt"));

bool HasReached(string role, string step)
{
    var events = Path.Combine(results, $"{role}-events.txt");
    return File.Exists(events) && File.ReadAllText(events).Contains(step);
}

// Loading a map can take a while without a single frame.
bool IsSilent(string role)
{
    var state = new FileInfo(Path.Combine(results, $"{role}-state.json"));
    return !IsDone(role) && (state.Exists ? DateTime.Now - state.LastWriteTime : clock.Elapsed) > TimeSpan.FromSeconds(150);
}

bool IsLeftAlone() => players.Where(player => IsDone(player.Role)).Any(player => DateTime.Now - File.GetLastWriteTime(Path.Combine(results, $"{player.Role}-done.txt")) > TimeSpan.FromSeconds(70));

int Summary()
{
    var failed = 0;
    Console.WriteLine($"\nTook {clock.Elapsed:mm\\:ss}.");
    if (stopped != null)
    {
        failed++;
        Console.WriteLine($"FAIL  {stopped}");
    }

    foreach (var role in new[] { "host", "guest" })
    {
        var events = Path.Combine(results, $"{role}-events.txt");
        var lines = File.Exists(events) ? File.ReadAllLines(events) : [];
        var bad = lines.Where(line => line.Contains("  FAIL  ")).ToList();
        failed += bad.Count;
        Console.WriteLine($"\n{role}: {lines.Count(line => line.Contains("  PASS  "))} checks passed, {bad.Count} failed");
        bad.ForEach(line => Console.WriteLine("  " + line));
        var errors = Path.Combine(results, $"{role}-errors.json");
        foreach (var error in (File.Exists(errors) ? JsonNode.Parse(File.ReadAllText(errors)).AsArray() : []).Take(15))
        {
            Console.WriteLine($"  {error["Count"],6} x  {error["When"]}: {error["First"].ToString().Split('\n')[0]}");
        }
    }

    foreach (var log in Directory.GetFiles(Path.Combine(root, "BepInEx"), "LogOutput*.log"))
    {
        // Two games write two logs, in no fixed order.
        var text = File.ReadAllText(log);
        var role = text.Contains("The robot plays the host") ? "host" : text.Contains("The robot plays the guest") ? "guest" : null;
        if (role != null && File.GetLastWriteTime(log) > DateTime.Now - clock.Elapsed)
        {
            File.WriteAllText(Path.Combine(results, $"{role}.log"), text);
        }
    }

    Console.WriteLine();
    foreach (var (name, id) in ids)
    {
        var (was, now) = (Belongings(Path.Combine(before, id + ".json")), Belongings(Path.Combine(runtime, "user", "profiles", id + ".json")));
        var same = was.SetEquals(now);
        failed += same ? 0 : 1;
        Console.WriteLine($"{(same ? "PASS" : "FAIL")}  {name}'s own belongings are the same ({was.Count} things{(same ? "" : $", {was.Except(now).Count()} gone, {now.Except(was).Count()} new")})");
    }

    // So that every test starts the same way.
    Directory.CreateDirectory(Path.Combine(results, "after"));
    foreach (var file in saved)
    {
        File.Copy(file, Path.Combine(results, "after", Path.GetFileName(file)), true);
        File.Copy(Path.Combine(before, Path.GetFileName(file)), file, true);
    }

    Console.WriteLine(failed == 0 ? "\nALL GOOD" : $"\n{failed} PROBLEMS");
    return failed == 0 ? 0 : 1;
}

static HashSet<string> Belongings(string file)
{
    return JsonNode.Parse(File.ReadAllText(file))["characters"]["pmc"]["Inventory"]["items"].AsArray().Select(item => $"{item["_id"]} {item["_tpl"]}").ToHashSet();
}
