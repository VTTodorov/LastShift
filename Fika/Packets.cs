using EFT;
using Fika.Core.Networking.LiteNetLib.Utils;
using LastShift;
using UnityEngine;

namespace LastShift.FikaSupport;

// The host builds the wave from Last Shift's own rules. A client never sends
// spawn positions, enemy counts, arbitrary bot names or a target to kill.
[Flags]
internal enum Bonuses : byte { Overtime = 1, Hunted = 2, Executioner = 4, Shockwave = 8 }

internal struct WaveOrder : INetSerializable
{
    internal int Serial, Number, Level;
    internal Bonuses Flags;
    internal readonly bool Has(Bonuses bit) => (Flags & bit) != 0;
    public readonly void Serialize(NetDataWriter w)
    {
        w.Put(Serial);
        w.Put(Number);
        w.Put(Level);
        w.Put((byte)Flags);
    }
    public void Deserialize(NetDataReader r)
    {
        Serial = r.GetInt();
        Number = r.GetInt();
        Level = r.GetInt();
        Flags = (Bonuses)r.GetByte();
    }
}

internal struct WaveReport : INetSerializable
{
    internal int Serial, Left;
    internal Death[] Deaths;
    public readonly void Serialize(NetDataWriter w)
    {
        w.Put(Serial);
        w.Put(Left);
        w.Put(checked((byte)Deaths.Length));
        foreach (var death in Deaths)
        {
            w.Put((int)death.Role);
            w.Put(death.ByPlayer);
            w.Put(death.Head);
            w.Put(death.Metres);
            w.Put(death.Place.x);
            w.Put(death.Place.y);
            w.Put(death.Place.z);
        }
    }
    public void Deserialize(NetDataReader r)
    {
        Serial = r.GetInt();
        Left = r.GetInt();
        Deaths = new Death[r.GetByte()];
        for (int i = 0; i < Deaths.Length; i++)
            Deaths[i] = new Death((WildSpawnType)r.GetInt(), r.GetBool(), r.GetBool(), r.GetFloat(),
                new Vector3(r.GetFloat(), r.GetFloat(), r.GetFloat()));
    }
}

// Replicate a loose reward before picking it up with a normal Fika transaction.
// Only the active solo host decodes the EFT descriptor, never a regular raid.
internal struct RewardDrop : INetSerializable
{
    internal int Serial;
    internal byte[] Data;
    public readonly void Serialize(NetDataWriter w) { w.Put(Serial); w.PutBytesWithLength(Data); }
    public void Deserialize(NetDataReader r) { Serial = r.GetInt(); Data = r.GetBytesWithLength(); }
}

internal struct DropReady : INetSerializable
{
    internal int Serial;
    public readonly void Serialize(NetDataWriter w) => w.Put(Serial);
    public void Deserialize(NetDataReader r) => Serial = r.GetInt();
}
