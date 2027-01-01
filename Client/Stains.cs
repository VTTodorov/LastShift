using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using DeferredDecals;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSystems.Effects;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;

namespace LastShift;

/// <summary>Blood and bullet holes of the last wave. A mod that draws its own blood is asked to clear that too.</summary>
internal static class Stains
{
    // Atsuko's Dynamic Brutal Blood & Gore. It has these for other mods.
    private const string GoreType = "Atsuko.Gore.GoreApi";
    private static readonly string[] GoreCalls = { "ClearBlood", "ClearPieces" };

    private static MethodInfo[] _gore;

    public static void Clear()
    {
        Try("the blood and bullet holes", ClearOwn);
        Try("what the gore mod left", ClearGore);
    }

    private static void Try(string what, Action clear)
    {
        try
        {
            clear();
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogWarning($"Could not clear {what}. {exception}");
        }
    }

    private static void ClearOwn()
    {
        var decals = Singleton<Effects>.Instance?.DeferredDecals;
        if (decals == null)
        {
            return;
        }

        // By the game's own materials, because other mods keep theirs in the same list and count them.
        var kinds = new List<DeferredDecalRenderer.SingleDecal> { decals._environmentBlood, decals._bleedingDecal, decals._grenadeDecal, decals._genericDecal };
        kinds.AddRange(decals._decals);
        var cleared = new HashSet<IntPtr>();
        foreach (var material in kinds.Where(kind => kind?.DecalMaterial != null).Select(kind => kind.DecalMaterial))
        {
            if (decals._meshesDict.TryGetValue(material, out var mesh) && mesh?.Vertices != null && cleared.Add(mesh.Pointer))
            {
                // All corners in one place are not drawn. The game writes the next ones over them.
                mesh.Vertices = new Il2CppStructArray<Vector3>(mesh.Vertices.Length);
                mesh.UpdateInnerMesh();
            }
        }

        // These hang on things that can move, such as doors.
        var home = decals._dynamicDecalsParent;
        var moving = 0;
        foreach (var decal in decals._dynamicDecals.ToManagedList())
        {
            if (decal != null && decal.TransformHelper != null && decal.TransformHelper.parent != home)
            {
                decal.enabled = false;
                decal.TransformHelper.SetParent(home, true);
                moving++;
            }
        }

        if (moving > 0)
        {
            decals.MakeDynamicBufferDirty();
        }

        LastShiftPlugin.Detail($"Cleared {cleared.Count} kinds of stains and {moving} on things that move.");
    }

    private static void ClearGore()
    {
        _gore ??= FindGore();
        foreach (var call in _gore)
        {
            LastShiftPlugin.Detail($"The gore mod's {call.Name}: {call.Invoke(null, null)} cleared.");
        }
    }

    private static MethodInfo[] FindGore()
    {
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(GoreType)).FirstOrDefault(found => found != null);
        return GoreCalls.Select(name => type?.GetMethod(name, BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)).Where(call => call != null).ToArray();
    }
}
