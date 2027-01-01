using System;
using System.Collections.Generic;
using System.IO;

namespace LastShift;

public enum MessageKind : byte
{
    State = 1,
    Status,
    Deaths,
    Hurt,
    Load,
    Loaded,
    Add,
    Change,
    Gone,
    Trash
}

/// <summary>What the host's run is doing. Everyone else follows it.</summary>
public enum TeamPhase : byte
{
    Level = 1,
    Choosing,
    Breather,
    Fighting,
    Victory,
    Down,
    Leaving
}

/// <param name="Run">Counts up with every new run in the same raid.</param>
/// <param name="Seconds">Until the phase ends.</param>
/// <param name="Left">Enemies of this wave.</param>
public sealed record TeamState(int Run, TeamPhase Phase, int Wave, int Level, float Seconds, int Left, bool Survived);

/// <param name="Ready">The last wave after which this player picked a card, or -1.</param>
public sealed record MemberStatus(int Run, int Ready, bool Down, bool Overtime, bool Hunted);

/// <param name="Killer">The profile of the player who did it, or nothing.</param>
public sealed record DeathReport(int Role, string Killer, bool Head, float X, float Y, float Z);

/// <param name="Damage">Nothing means that it dies.</param>
public sealed record HurtRequest(string Enemy, float Damage);

public sealed record LoadRequest(int Number, IReadOnlyList<(string Path, string Rcid)> Models);

/// <param name="To">Whose models these were.</param>
public sealed record LoadAnswer(string To, int Number);

/// <param name="Parent">The item it is in, and which of that item's containers.</param>
public sealed record AddedItem(string Parent, string Container, bool InGrid, int X, int Y, bool Rotated, byte[] Item);

/// <param name="Magazine">All of the magazine with what is in it now, or nothing for other items.</param>
public sealed record ChangedItem(string Id, byte[] Magazine, float Resource, float Durability, float MaxDurability);

/// <summary>The bytes that players send each other. Knows nothing about the game, so that it can be tested without it.</summary>
public static class TeamMessages
{
    /// <summary>Has to change with the messages, or two versions of the mod would misread each other.</summary>
    public const byte Version = 1;

    private const int MostEntries = 4096;
    private const int MostBytes = 1 << 20;

    public static byte[] Write(TeamState state)
    {
        return Write(MessageKind.State, writer =>
        {
            writer.Write(state.Run);
            writer.Write((byte)state.Phase);
            writer.Write(state.Wave);
            writer.Write(state.Level);
            writer.Write(state.Seconds);
            writer.Write(state.Left);
            writer.Write(state.Survived);
        });
    }

    public static TeamState ReadState(BinaryReader reader)
    {
        return new(reader.ReadInt32(), (TeamPhase)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadSingle(), reader.ReadInt32(), reader.ReadBoolean());
    }

    public static byte[] Write(MemberStatus status)
    {
        return Write(MessageKind.Status, writer =>
        {
            writer.Write(status.Run);
            writer.Write(status.Ready);
            writer.Write(status.Down);
            writer.Write(status.Overtime);
            writer.Write(status.Hunted);
        });
    }

    public static MemberStatus ReadStatus(BinaryReader reader)
    {
        return new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean(), reader.ReadBoolean(), reader.ReadBoolean());
    }

    public static byte[] Write(IReadOnlyList<DeathReport> deaths)
    {
        return Write(MessageKind.Deaths, writer =>
        {
            writer.Write(deaths.Count);
            foreach (var death in deaths)
            {
                writer.Write(death.Role);
                writer.Write(death.Killer ?? "");
                writer.Write(death.Head);
                writer.Write(death.X);
                writer.Write(death.Y);
                writer.Write(death.Z);
            }
        });
    }

    public static List<DeathReport> ReadDeaths(BinaryReader reader)
    {
        return ReadList(reader, () => new DeathReport(reader.ReadInt32(), reader.ReadString(), reader.ReadBoolean(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));
    }

    public static byte[] Write(HurtRequest hurt)
    {
        return Write(MessageKind.Hurt, writer =>
        {
            writer.Write(hurt.Enemy);
            writer.Write(hurt.Damage);
        });
    }

    public static HurtRequest ReadHurt(BinaryReader reader)
    {
        return new(reader.ReadString(), reader.ReadSingle());
    }

    public static byte[] Write(LoadRequest load)
    {
        return Write(MessageKind.Load, writer =>
        {
            writer.Write(load.Number);
            writer.Write(load.Models.Count);
            foreach (var (path, rcid) in load.Models)
            {
                writer.Write(path);
                writer.Write(rcid ?? "");
            }
        });
    }

    public static LoadRequest ReadLoad(BinaryReader reader)
    {
        return new(reader.ReadInt32(), ReadList(reader, () => (reader.ReadString(), reader.ReadString())));
    }

    public static byte[] Write(LoadAnswer answer)
    {
        return Write(MessageKind.Loaded, writer =>
        {
            writer.Write(answer.To);
            writer.Write(answer.Number);
        });
    }

    public static LoadAnswer ReadLoaded(BinaryReader reader)
    {
        return new(reader.ReadString(), reader.ReadInt32());
    }

    public static byte[] Write(AddedItem added)
    {
        return Write(MessageKind.Add, writer =>
        {
            writer.Write(added.Parent);
            writer.Write(added.Container);
            writer.Write(added.InGrid);
            writer.Write(added.X);
            writer.Write(added.Y);
            writer.Write(added.Rotated);
            WriteBytes(writer, added.Item);
        });
    }

    public static AddedItem ReadAdded(BinaryReader reader)
    {
        return new(reader.ReadString(), reader.ReadString(), reader.ReadBoolean(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean(), ReadBytes(reader));
    }

    public static byte[] Write(ChangedItem changed)
    {
        return Write(MessageKind.Change, writer =>
        {
            writer.Write(changed.Id);
            WriteBytes(writer, changed.Magazine ?? Array.Empty<byte>());
            writer.Write(changed.Resource);
            writer.Write(changed.Durability);
            writer.Write(changed.MaxDurability);
        });
    }

    public static ChangedItem ReadChanged(BinaryReader reader)
    {
        var id = reader.ReadString();
        var magazine = ReadBytes(reader);
        return new(id, magazine.Length == 0 ? null : magazine, reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }

    /// <summary>For an item that is gone, or one that nobody wants to see on the floor.</summary>
    public static byte[] Write(MessageKind kind, string id)
    {
        return Write(kind, writer => writer.Write(id));
    }

    /// <returns>What to read the rest from, or nothing if it comes from another version of the mod.</returns>
    public static BinaryReader Open(byte[] message, out MessageKind kind)
    {
        kind = default;
        if (message == null || message.Length < 2 || message[0] != Version)
        {
            return null;
        }

        kind = (MessageKind)message[1];
        return new(new MemoryStream(message, 2, message.Length - 2));
    }

    private static byte[] Write(MessageKind kind, Action<BinaryWriter> content)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Version);
        writer.Write((byte)kind);
        content(writer);
        writer.Flush();
        return stream.ToArray();
    }

    private static List<T> ReadList<T>(BinaryReader reader, Func<T> read)
    {
        var count = reader.ReadInt32();
        if (count is < 0 or > MostEntries)
        {
            throw new InvalidDataException($"{count} entries in one message.");
        }

        var list = new List<T>(count);
        for (var i = 0; i < count; i++)
        {
            list.Add(read());
        }

        return list;
    }

    private static void WriteBytes(BinaryWriter writer, byte[] bytes)
    {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static byte[] ReadBytes(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        if (count is < 0 or > MostBytes)
        {
            throw new InvalidDataException($"{count} bytes in one item.");
        }

        var bytes = reader.ReadBytes(count);
        return bytes.Length == count ? bytes : throw new EndOfStreamException();
    }
}
