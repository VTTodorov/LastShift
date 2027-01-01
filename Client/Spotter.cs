using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using UnityEngine;

namespace LastShift;

/// <summary>Marks the enemies through the walls once the player has not seen any for a while, so that nobody has to search for the last one.</summary>
internal static class Spotter
{
    private const float SecondsUntilMarked = 60;
    private const float SecondsBetweenLooks = 0.25f;

    private static float _lastSeen;
    private static float _nextLook;
    private static bool _on;

    public static void Reset()
    {
        _lastSeen = Time.time;
        _nextLook = 0;
        _on = false;
    }

    public static void Tick()
    {
        if (Time.time < _nextLook)
        {
            return;
        }

        _nextLook = Time.time + SecondsBetweenLooks;
        if (SeesAnyone())
        {
            _lastSeen = Time.time;
        }

        var on = Time.time - _lastSeen >= SecondsUntilMarked;
        if (on == _on)
        {
            return;
        }

        _on = on;
        LastShiftPlugin.Detail(on ? "Nobody seen for a while, marking the enemies." : "Seen someone, the marks are off.");
        if (on)
        {
            Scoring.Say(Strings.Get("Enemies marked"));
        }
    }

    public static IEnumerable<(Vector3 Place, string Text)> Marks(Player me)
    {
        return _on
            ? Enemies.Hostile().Select(enemy => (enemy.Position + Vector3.up * 1.2f, Strings.Format("[ {0:0} m ]", Vector3.Distance(enemy.Position, me.Position))))
            : Array.Empty<(Vector3, string)>();
    }

    /// <summary>On the screen, with nothing solid in between.</summary>
    private static bool SeesAnyone()
    {
        var camera = Camera.main;
        if (camera == null)
        {
            return false;
        }

        var eye = camera.transform.position;
        var solid = LayerMask.GetMask("HighPolyCollider", "Terrain");
        foreach (var enemy in Enemies.Hostile())
        {
            foreach (var height in new[] { 1.55f, 1.1f })
            {
                var spot = enemy.Position + Vector3.up * height;
                var place = camera.WorldToViewportPoint(spot);
                if (place.z > 0 && place.x is > 0 and < 1 && place.y is > 0 and < 1 && !Physics.Linecast(eye, spot, solid))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
