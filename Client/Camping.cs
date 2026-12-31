using System;
using System.Linq;
using EFT;
using EFT.Ballistics;
using UnityEngine;

namespace LastShift;

/// <summary>Makes sitting in one spot during a wave a bad idea.</summary>
internal static class Camping
{
    private const float SecondsBetweenHits = 1;

    private static readonly CampingRules Rules = new();
    private static readonly EBodyPart[] Parts =
    {
        EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg
    };

    private static float _nextHit;
    private static int _stacks;
    private static bool _tracking;

    public static void Reset()
    {
        _tracking = false;
        Rules.Reset();
        _stacks = 0;
        Hud.ShowWarning("");
    }

    public static void Tick(Player me)
    {
        if (!LastShiftPlugin.AntiCamping)
        {
            if (_tracking)
            {
                Reset();
            }
            return;
        }

        _tracking = true;
        var place = me.Position;
        Rules.Tick(place.x, place.y, place.z, Time.deltaTime);
        if (Rules.Stacks != _stacks)
        {
            LastShiftPlugin.Detail(Rules.Stacks == 0 ? "Camping is over." : $"Camping, {Rules.Stacks} stacked.");
            if (_stacks == 0)
            {
                _nextHit = Time.time;
            }

            _stacks = Rules.Stacks;
        }

        Hud.ShowWarning(Text());
        if (_stacks > 0 && Time.time >= _nextHit)
        {
            _nextHit = Time.time + SecondsBetweenHits;
            Hurt(me, Rules.DamagePerSecond * SecondsBetweenHits);
        }
    }

    private static string Text()
    {
        if (!Rules.Warns)
        {
            return "";
        }

        var way = Strings.Format("Get {0:0} m away from this spot", Math.Ceiling(Rules.ToGo));
        return _stacks > 0 ? Strings.Format("<color=#FF5050><b>CAMPING  x{0}</b></color>\nYou are losing health. {1}", _stacks, way)
            : Strings.Format("<color=#FFC040><b>KEEP MOVING</b></color>\n{0}, or it starts to hurt in {1}", way, Rules.SecondsLeft);
    }

    /// <summary>Spread over the whole body, in the way hunger does it, which breaks no bones and draws no blood.</summary>
    private static void Hurt(Player me, float amount)
    {
        var health = me.ActiveHealthController;
        var alive = Parts.Where(part => health.GetBodyPartHealth(part).Current > 0).ToList();
        foreach (var part in alive)
        {
            health.ApplyDamage(part, amount / alive.Count, new DamageInfo { DamageType = EDamageType.Existence });
            if (!Run.IsOn)
            {
                // That was the last of it.
                return;
            }
        }
    }
}
