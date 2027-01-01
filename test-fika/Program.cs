using System.Runtime.Loader;
using Fika.Core.Networking.LiteNetLib.Utils;
using LastShift;
using LastShift.FikaSupport;
using UnityEngine;
using EFT;

AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    foreach (string part in new[] { "interop", "core", "plugins/sptushonka" })
    {
        string path = Path.Combine(args[0], "BepInEx", part, name.Name + ".dll");
        if (File.Exists(path)) return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    }
    return null;
};
Test();

static void Test()
{
    int checks = 0;
    void Check(bool value, string what)
    {
        if (!value) throw new Exception(what);
        checks++;
    }
    var state = new WaveState();
    WaveOrder order = new() { Serial = 1, Number = 1, Flags = Bonuses.Shockwave | Bonuses.Executioner };
    Check(state.Accept(order), "start");
    Check(!state.Accept(order), "duplicate");
    Check(!state.Accept(new() { Serial = 2, Number = 2 }), "while fighting");
    state.Finished();
    Check(!state.Accept(new() { Serial = 2, Number = 3 }), "skipped");
    Check(!state.Accept(new() { Serial = 2, Number = 2, Level = 1 }), "level change");
    Check(state.Accept(new() { Serial = 2, Number = 2 }), "next");
    Check(state.Accept(new() { Serial = 3 }), "purge");
    Check(!state.Accept(order), "old run");
    Check(!state.Accept(new() { Serial = 4, Number = 1, Level = 9 }), "level cap");
    Check(!state.Accept(new() { Serial = 4, Number = 1, Flags = (Bonuses)128 }), "unknown perk");
    for (int level = 0, serial = 4; level <= Levels.Highest; level++)
    {
        for (int wave = 1; wave <= 15; wave++)
        {
            Check(state.Accept(new() { Serial = serial++, Number = wave, Level = level }), "wave sequence");
            Check(WavePlan.Build(wave, "pmcUSEC", level, true, true).Sum(x => x.Count) is > 0 and <= 18, "wave size");
            state.Finished();
        }
        Check(state.Accept(new() { Serial = serial++ }), "restart");
    }
    var packets = new NetPacketProcessor();
    var writer = new NetDataWriter();
    int seen = 0;
    packets.SubscribeNetSerializable<WaveOrder, string>((o, peer) =>
    {
        Check(peer == "solo" && o.Serial == 1 && o.Number == 1 && o.Level == 0 && o.Flags == order.Flags, "order");
        seen++;
    });
    packets.SubscribeNetSerializable<WaveReport>(r =>
    {
        Check(r.Left == 0 && r.Serial == 5 && r.Deaths.Length == 1 && r.Deaths[0].Place.z == -4 &&
              r.Deaths[0].ByPlayer && !r.Deaths[0].Head && r.Deaths[0].Metres == 3.5f, "death");
        seen++;
    });
    packets.SubscribeNetSerializable<RewardDrop, string>((r, peer) =>
    {
        Check(r.Serial == 10 && peer == "solo" && r.Data.SequenceEqual(new byte[] { 1, 5, 8 }), "reward");
        seen++;
    });
    packets.SubscribeNetSerializable<DropReady>(r => { Check(r.Serial == 10, "ack"); seen++; });
    var report = new WaveReport { Serial = 5, Left = 0, Deaths =
        [new Death(WildSpawnType.assault, true, false, 3.5f, new Vector3(2, 1, -4))] };
    var drop = new RewardDrop { Serial = 10, Data = [1, 5, 8] };
    var ack = new DropReady { Serial = 10 };
    packets.WriteNetSerializable(writer, ref order);
    packets.WriteNetSerializable(writer, ref report);
    packets.WriteNetSerializable(writer, ref drop);
    packets.WriteNetSerializable(writer, ref ack);
    packets.ReadAllPackets(new NetDataReader(writer), "solo");
    Check(seen == 4, "four distinct packet types");
    Console.WriteLine($"PASS {checks} checks including Fika packet round trips");
}

namespace LastShift
{
    internal sealed record Death(WildSpawnType Role, bool ByPlayer, bool Head, float Metres, Vector3 Place);
}

// Unity's vector constructor requires a running IL2CPP domain.
namespace UnityEngine
{
    internal readonly record struct Vector3(float x, float y, float z);
}
