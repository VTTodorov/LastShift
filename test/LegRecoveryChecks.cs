using System;
using EFT;
using LastShift;
using static EFT.EPhysicalCondition;

internal static class LegRecoveryChecks
{
    public static void Run(Action<string, object, object> check)
    {
        var me = new Player();
        var movement = me.MovementContext;
        var health = me.ActiveHealthController;
        const EPhysicalCondition legs = LeftLegDamaged | RightLegDamaged;
        movement.Flags = legs | SprintDisabled | LeftArmDamaged;
        LegRecovery.Tick(me, 1);
        check("outside a heal", movement.Flags, legs | SprintDisabled | LeftArmDamaged);

        health.Broken = EBodyPart.RightLeg;
        var oldFracture = new EFT.HealthSystem.ActiveHealthController.Fracture { BodyPart = EBodyPart.LeftLeg, Residual = true };
        var freshFracture = new EFT.HealthSystem.ActiveHealthController.Fracture { BodyPart = EBodyPart.RightLeg };
        var other = new Effect { BodyPart = EBodyPart.LeftLeg, Residual = true };
        health.Effects.AddRange([oldFracture, freshFracture, other]);
        LegRecovery.AfterFullHeal(me, 2);
        check("only residual leg fractures", (oldFracture.ForceRemoved, freshFracture.ForceRemoved, other.ForceRemoved), (true, false, false));
        check("only the restored leg", movement.Flags, RightLegDamaged | SprintDisabled | LeftArmDamaged);
        health.Broken = null;
        LegRecovery.Tick(me, 3);
        check("late fracture removal", movement.Flags, SprintDisabled | LeftArmDamaged);
        movement.Flags = legs;
        LegRecovery.Tick(me, 4);
        check("late movement update", movement.Flags, None);

        movement.Flags = legs;
        health.Destroyed = EBodyPart.LeftLeg;
        health.RightHp = 40;
        LegRecovery.Tick(me, 5);
        check("fresh injuries", movement.Flags, legs);
        health.Destroyed = null;
        health.RightHp = 65;
        LegRecovery.Tick(me, 7);
        check("bounded follow-up", movement.Flags, legs);
        LegRecovery.AfterFullHeal(me, 8);
        check("restart heals both legs", movement.Flags, None);
        LegRecovery.Reset();
        movement.Flags = legs;
        LegRecovery.Tick(me, 9);
        check("run ended", movement.Flags, legs);
        me.IsYourPlayer = false;
        LegRecovery.AfterFullHeal(me, 10);
        check("other players", movement.Flags, legs);
        me.IsYourPlayer = true;
        health.IsAlive = false;
        LegRecovery.Tick(me, 11);
        check("dead player", movement.Flags, legs);
        LegRecovery.Reset();
    }
}

// Exercise the same code as the client without starting Unity.
namespace EFT
{
    internal enum EBodyPart { LeftLeg, RightLeg }
    [Flags] internal enum EPhysicalCondition
    {
        None = 0, LeftLegDamaged = 1, RightLegDamaged = 2, SprintDisabled = 4, LeftArmDamaged = 8
    }

    internal class Player
    {
        public bool IsYourPlayer = true;
        public readonly Movement MovementContext = new();
        public readonly Health ActiveHealthController = new();
    }

    internal class Movement
    {
        public EPhysicalCondition Flags;
        public bool PhysicalConditionIs(EPhysicalCondition flag) => Flags.HasFlag(flag);
        public void SetPhysicalCondition(EPhysicalCondition flag, bool on) =>
            Flags = on ? Flags | flag : Flags & ~flag;
    }

    internal class Health
    {
        public readonly System.Collections.Generic.List<Effect> Effects = new();
        public bool IsAlive = true;
        public EBodyPart? Broken, Destroyed;
        public int RightHp = 65;
        public bool IsBodyPartBroken(EBodyPart part) => part == Broken;
        public bool IsBodyPartDestroyed(EBodyPart part) => part == Destroyed;
        public (int Current, int Maximum) GetBodyPartHealth(EBodyPart part) =>
            (part == EBodyPart.RightLeg ? RightHp : 65, 65);
    }

    internal class Effect
    {
        public EBodyPart BodyPart;
        public bool Residual, ForceRemoved;
        public T TryCast<T>() where T : class => this as T;
        public void ForceRemove() => ForceRemoved = true;
    }
}

namespace EFT.HealthSystem
{
    internal class ActiveHealthController
    {
        internal class Fracture : Effect { }
    }
}
