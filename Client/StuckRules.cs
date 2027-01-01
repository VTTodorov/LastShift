using System;
using System.Collections.Generic;

namespace LastShift;

public enum StuckStep
{
    Fine,
    Move,
    Replace
}

/// <summary>Which enemies have stood around the same spot for too long. Knows nothing about the game, so that it can be tested without it.</summary>
public sealed class StuckRules
{
    public const float SecondsStill = 30;

    /// <summary>In meters. Running against a wall or turning around on the spot is not moving.</summary>
    public const float Radius = 3;

    /// <summary>After that many tries to move someone it is not going to work.</summary>
    public const int MostTries = 25;

    private sealed record Spot(float X, float Y, float Z, float Since)
    {
        public int Tries { get; set; }
    }

    private readonly Dictionary<string, Spot> _spots = new();

    public void Clear()
    {
        _spots.Clear();
    }

    public void Forget(string id)
    {
        _spots.Remove(id);
    }

    /// <param name="busy">Whether they are fighting, so that standing still is their own choice. The time still counts.</param>
    public StuckStep Next(string id, float x, float y, float z, float now, bool busy)
    {
        if (!_spots.TryGetValue(id, out var spot) || MathF.Sqrt((x - spot.X) * (x - spot.X) + (y - spot.Y) * (y - spot.Y) + (z - spot.Z) * (z - spot.Z)) >= Radius)
        {
            _spots[id] = new(x, y, z, now);
            return StuckStep.Fine;
        }

        if (busy || now - spot.Since < SecondsStill)
        {
            return StuckStep.Fine;
        }

        spot.Tries++;
        return spot.Tries > MostTries ? StuckStep.Replace : StuckStep.Move;
    }
}
