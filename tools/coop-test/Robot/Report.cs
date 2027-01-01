using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LastShift.Robot;

/// <summary>What one robot knows, for the other one and for the runner.</summary>
public sealed class Snapshot
{
    public string Step { get; set; } = "";
    public string Phase { get; set; } = "";
    public int Run { get; set; }
    public int Wave { get; set; }
    public int Level { get; set; }
    public int Left { get; set; }
    public int EnemiesSeen { get; set; }
    public bool Lying { get; set; }
    public string Id { get; set; } = "";
    public string Hands { get; set; } = "";
    public float Health { get; set; }
    public float Fps { get; set; }
    public long At { get; set; }
    public float[] Place { get; set; } = new float[3];
    public float[] MatePlace { get; set; } = new float[3];
    public List<string> Gear { get; set; } = new();
    public List<string> MateGear { get; set; } = new();
}

internal static class Report
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private static readonly Dictionary<string, (int Count, string First, string When)> Errors = new();
    private static readonly object Lock = new();
    private static string _role;
    private static string _folder;

    public static void Start(string role, string folder)
    {
        (_role, _folder) = (role, folder);
    }

    public static string FileFor(string name)
    {
        return Path.Combine(_folder, $"{_role}-{name}");
    }

    public static void Say(string text)
    {
        RobotPlugin.LogSource.LogInfo(text);
        File.AppendAllText(FileFor("events.txt"), $"{DateTime.Now:HH:mm:ss}  {text}\n");
    }

    public static bool Check(string what, bool good, string details = "")
    {
        Say($"{(good ? "PASS" : "FAIL")}  {what}{(details.Length == 0 ? "" : $"  ({details})")}");
        return good;
    }

    public static void Error(string text)
    {
        var line = text.Split('\n')[0];
        var key = Regex.Replace(line.Length > 160 ? line[..160] : line, "[0-9]+", "#");
        lock (Lock)
        {
            var old = Errors.GetValueOrDefault(key, (0, text.Length > 1500 ? text[..1500] : text, $"{DateTime.Now:HH:mm:ss} {Director.Where}"));
            Errors[key] = (old.Item1 + 1, old.Item2, old.Item3);
        }
    }

    public static void SaveErrors()
    {
        lock (Lock)
        {
            var list = Errors.Values.OrderByDescending(error => error.Count).Select(error => new { error.Count, error.When, error.First });
            File.WriteAllText(FileFor("errors.json"), JsonSerializer.Serialize(list, Pretty));
        }
    }

    public static void Save(Snapshot snapshot)
    {
        var path = FileFor("state.json");
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(snapshot));
        try
        {
            File.Move(path + ".new", path, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The other one is reading it. There is a new one in a moment.
        }
    }

    public static Snapshot Other()
    {
        try
        {
            using var file = new FileStream(Path.Combine(_folder, $"{(_role == "host" ? "guest" : "host")}-state.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<Snapshot>(file);
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Done()
    {
        SaveErrors();
        File.WriteAllText(FileFor("done.txt"), "");
    }
}
