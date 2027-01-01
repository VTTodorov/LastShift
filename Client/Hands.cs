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

        if (Run.IsLying || me.HandsController?.Item != null)
        {
            _tries = 0;
            return;
        }

        // The game can still be busy with putting it away, and then ignores this.
        _tries--;
        _checkAt = Time.time + SecondsToTake;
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
