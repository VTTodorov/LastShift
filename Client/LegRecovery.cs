using EFT;

namespace LastShift;

/// <summary>Movement can keep a damaged leg after the health controller has healed it.</summary>
internal static class LegRecovery
{
    private static int _throughFrame = -1;

    public static void AfterFullHeal(Player player, int frame)
    {
        Reset();
        if (!player.IsYourPlayer || player.ActiveHealthController?.IsAlive != true) return;

        // RemoveNegativeEffects can leave a fracture in its residual phase. Only
        // finish effects that are already present at the instant of a full heal.
        var effects = player.ActiveHealthController.Effects;
        for (int i = effects.Count - 1; i >= 0; i--)
        {
            var effect = effects[i];
            if (effect != null && (effect.BodyPart is EBodyPart.LeftLeg or EBodyPart.RightLeg)
                && effect.Residual && !effect.ForceRemoved
                && effect.TryCast<EFT.HealthSystem.ActiveHealthController.Fracture>() != null)
            {
                effect.ForceRemove();
            }
        }

        // Effect removal and the last hit of a downed run can finish on later frames.
        _throughFrame = frame + 4;
        Tick(player, frame);
    }

    public static void Reset() => _throughFrame = -1;

    public static void Tick(Player player, int frame)
    {
        if (frame > _throughFrame || !player.IsYourPlayer || player.ActiveHealthController?.IsAlive != true)
        {
            return;
        }

        var movement = player.MovementContext;
        if (movement == null) return;

        Check(EBodyPart.LeftLeg, EPhysicalCondition.LeftLegDamaged);
        Check(EBodyPart.RightLeg, EPhysicalCondition.RightLegDamaged);

        void Check(EBodyPart part, EPhysicalCondition condition)
        {
            if (!movement.PhysicalConditionIs(condition)) return;
            var health = player.ActiveHealthController;
            if (health.IsBodyPartDestroyed(part) || health.IsBodyPartBroken(part)) return;
            var hp = health.GetBodyPartHealth(part);
            if (hp.Maximum > 0 && hp.Current >= hp.Maximum)
            {
                // Keep the normal movement notifications and every unrelated restriction.
                movement.SetPhysicalCondition(condition, false);
            }
        }
    }
}
