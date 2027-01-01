using System;
using EFT;
using UnityEngine;

namespace LastShift;

/// <summary>Takes the gun out of the player's hands while they are down, and gives it back.</summary>
internal static class Hands
{
    private const float SecondsToTake = 2;
    private const int MostTries = 5;

    private static float _checkAt;
    private static int _tries;

    public static void Reset()
    {
        _tries = 0;
    }

    /// <summary>Empty hands hold a nameless item too, so asking for the item does not tell.</summary>
    public static bool AreEmpty(Player me)
    {
        var hands = me.HandsController;
        return hands == null || hands.TryCast<Player.EmptyHandsController>() != null;
    }

    public static void Empty(Player me)
    {
        _tries = 0;
        var gun = me.HandsController?.TryCast<Player.FirearmController>();
        if (gun?.IsAiming == true)
        {
            gun.SetAim(false);
        }

        me.SetEmptyHands(null);
    }

    public static void TakeLast(Player me)
    {
        me.TrySetLastEquippedWeapon();
        _tries = MostTries;
        _checkAt = Time.time + SecondsToTake;
    }

    public static void Tick(Player me)
    {
        StopAimingAtNothing(me);
        if (_tries == 0 || Time.time < _checkAt)
        {
            return;
        }

        if (Run.IsLying)
        {
            _tries = 0;
            return;
        }

        // The game can still be busy with putting the gun away. It then ignores this, or empties the hands again after it.
        _tries--;
        _checkAt = Time.time + SecondsToTake;
        if (!AreEmpty(me))
        {
            return;
        }

        LastShiftPlugin.LogSource.LogWarning("The hands are still empty, taking the gun again.");
        me.TrySetLastEquippedWeapon();
    }

    /// <summary>
    /// A gun that goes away while the player aims with it can leave them aiming without one. The game then looks for its
    /// sights and fails in every frame, for everyone in the raid.
    /// </summary>
    private static void StopAimingAtNothing(Player me)
    {
        var view = me.ProceduralWeaponAnimation;
        if (view == null || !view._isAiming || view.ScopeAimTransforms is not { Count: 0 })
        {
            return;
        }

        try
        {
            view.IsAiming = false;
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogWarning($"Could not stop aiming the usual way. {exception.Message.Split('\n')[0]}");
        }

        view._isAiming = false;
        LastShiftPlugin.Detail("Stopped aiming with empty hands.");
    }
}
