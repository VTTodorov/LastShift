using System;
using System.Collections.Generic;
using System.Collections;
using System.Linq;
using System.Reflection;
using EFT;

namespace LastShift.Robot;

/// <summary>Looks into Last Shift, which keeps everything to itself.</summary>
internal static class Mod
{
    private const BindingFlags All = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Dictionary<string, MemberInfo> Known = new();

    public static string Phase => Get("Run", "_phase").ToString();

    public static int Wave
    {
        get => (int)Get("Run", "_wave");
        set => ((FieldInfo)Member("Run", "_wave")).SetValue(null, value);
    }

    public static int Run => (int)Get("Run", "_run");

    public static bool IsLying => (bool)Get("Run", "IsLying");

    public static int Level => (int)Get("Career", "Level");

    public static int Left => (int)Get("Enemies", "Left");

    public static int Cards => ((ICollection)Get("Run", "_cards")).Count;

    public static List<Player> Mates => ((IEnumerable<Player>)Get("Team", "Others")).ToList();

    public static List<Player> Hostile => ((IEnumerable<Player>)Call("Enemies", "Hostile")).ToList();

    public static object Get(string type, string name)
    {
        return Member(type, name) switch
        {
            FieldInfo field => field.GetValue(null),
            PropertyInfo property => property.GetValue(null),
            _ => throw new MissingMemberException(type, name)
        };
    }

    public static void Set(string type, string name, object value)
    {
        ((FieldInfo)Member(type, name)).SetValue(null, value);
    }

    public static object Call(string type, string name, params object[] arguments)
    {
        return Type(type).GetMethod(name, All).Invoke(null, arguments);
    }

    private static MemberInfo Member(string type, string name)
    {
        if (!Known.TryGetValue(type + name, out var member))
        {
            member = Type(type).GetMember(name, All).FirstOrDefault() ?? throw new MissingMemberException(type, name);
            Known[type + name] = member;
        }

        return member;
    }

    private static Type Type(string name)
    {
        return typeof(LastShiftPlugin).Assembly.GetType("LastShift." + name, true);
    }
}
