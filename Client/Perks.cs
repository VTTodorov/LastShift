using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;

namespace LastShift;

/// <summary>What the picked cards do for the rest of the run.</summary>
internal static class Perks
{
    // The 40x46 mm M406.
    private const string Grenade = "5ede4739e0350d05467f73e8";
    private const string HandGrenade = "5710c24ad2720bc3458b45a3";
    private const string FullAutoSource = "5447a9cd4bdc2dbd208b4567";
    private const float BlastMetres = 0.1f;
    private const float BlastStrength = 20;

    // The hit itself. A normal grenade does 199, and stops at any armor.
    private const int ExplosiveDamage = 90;
    private const int ExplosivePenetration = 35;
    private const int ExplosiveEvery = 5;
    private const float RoundsPerSecond = 4;
    private const float VampireHealth = 60;
    private const int ScavengerRounds = 10;
    private const float HeadhunterHealth = 30;
    private const float ShockwaveMetres = 8;
    private const float ShockwaveDamage = 60;
    private const float ExecutionerHealth = 0.25f;
    private const float GuardianBelow = 0.35f;
    private const float RegenerationPerSecond = 4;
    private const float SecondsUntilRegeneration = 5;
    private const float SecondsBetweenClots = 8;
    private const float HardenedPerKill = 0.02f;
    private const float MostHardened = 0.4f;
    private const float SecondsBetweenLooks = 0.25f;
    private const int SlowestFullAuto = 400;
    private const float ReapedPerKill = 0.02f;
    private const float MostReaped = 0.5f;
    private const float SecondsSafe = 3;

    private static readonly EBodyPart[] Parts =
    {
        EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg
    };

    private static readonly HashSet<Perk> Owned = new();

    public static float Damage { get; set; } = 1;
    public static float Penetration { get; set; } = 1;
    public static float Recoil { get; set; } = 1;
    public static float ShotFactor { get; private set; } = 1;

    private static float _taken = 1;
    private static float _hardened;
    private static float _reaped;
    private static bool _secondLifeUsed;
    private static float _safeUntil;
    private static int _shots;
    private static float _rounds;
    private static float _lastShot;
    private static float _lastKill;
    private static int _streak;
    private static int _wavesCleared;
    private static float _nearest = float.MaxValue;
    private static float _nextLook;
    private static float _nextClot;
    private static float _health;
    private static float _lastHurt;
    private static bool _guardianReady;
    private static IntPtr _fullAutoChecked;
    private static Action _restoreGrenade;

    public static bool Has(Perk perk)
    {
        return Owned.Contains(perk);
    }

    /// <summary>For the ones that grow or run out.</summary>
    public static string State(Perk perk)
    {
        return perk switch
        {
            Perk.SecondLife => _secondLifeUsed ? "used" : "ready",
            Perk.Guardian => _guardianReady ? "ready" : "used in this wave",
            Perk.Hardened => $"{_hardened * 100:0}% now",
            Perk.Reaper => $"{_reaped * 100:0}% now",
            Perk.Snowball => $"{_wavesCleared * 8}% now",
            _ => ""
        };
    }

    public static void Reset()
    {
        Owned.Clear();
        Damage = Penetration = Recoil = ShotFactor = _taken = 1;
        _hardened = _rounds = _reaped = _safeUntil = 0;
        _secondLifeUsed = false;
        _shots = _streak = _wavesCleared = 0;
        _lastShot = _lastKill = _lastHurt = float.NegativeInfinity;
        _nextLook = _nextClot = 0;
        _nearest = _health = float.MaxValue;
        _guardianReady = true;
        _fullAutoChecked = IntPtr.Zero;

        // Shared with every other grenade of its kind.
        _restoreGrenade?.Invoke();
        _restoreGrenade = null;
    }

    public static void Add(Perk perk)
    {
        Owned.Add(perk);
        if (perk == Perk.Explosive)
        {
            StartExplosive();
        }
    }

    public static void Heal()
    {
        var me = Singleton<GameWorld>.Instance.MainPlayer;
        var health = me.ActiveHealthController;
        foreach (var part in Parts)
        {
            if (health.IsBodyPartDestroyed(part))
            {
                health.FullRestoreBodyPart(part);
            }
        }

        StopEffects(health);
        health.RestoreFullHealth();

        // Nobody tells the legs that they are fine again, and the player would limp on.
        foreach (var part in Parts)
        {
            me.UpdateConditionsAfterBodyPartStateChanged(part);
        }
    }

    /// <summary>Nothing hurts between two runs.</summary>
    public static void Protect()
    {
        Heal();
        Singleton<GameWorld>.Instance.MainPlayer.ActiveHealthController.SetDamageCoeff(0);
    }

    public static void Unprotect()
    {
        Heal();
        ApplyToughness();
    }

    /// <returns>Whether there was one left.</returns>
    public static bool UseSecondLife()
    {
        if (!Has(Perk.SecondLife) || _secondLifeUsed)
        {
            return false;
        }

        _secondLifeUsed = true;
        return true;
    }

    /// <summary>Back at full health, with a moment to get away.</summary>
    public static void Revive()
    {
        _safeUntil = Time.time + SecondsSafe;
        Protect();
    }

    public static void Toughen(float factor)
    {
        _taken *= factor;
        ApplyToughness();
    }

    /// <summary>Whether the gun in use would gain from it. The others are too slow for it, or have to be racked by hand.</summary>
    public static bool AutoSearFits()
    {
        var gun = GunInHands(Singleton<GameWorld>.Instance.MainPlayer);
        return gun != null && !gun.BoltAction && gun.ReloadMode == Weapon.EReloadMode.ExternalMagazine && gun.FireRate >= SlowestFullAuto && !HasFullAuto(gun);
    }

    /// <summary>Once per pull of the trigger, before the game makes the bullet or the pellets.</summary>
    public static void ShotFired(Player me, ref Ammo ammo)
    {
        var gun = GunInHands(me);
        var health = me.HealthController.GetBodyPartHealth(EBodyPart.Common);
        ShotFactor = Damage * (1 + _reaped) * PerkRules.ShotFactor(Owned, new Moment(
            health.Current / Math.Max(1, health.Maximum),
            gun?.GetCurrentMagazine()?.Count ?? 0,
            Time.time - _lastShot,
            Time.time - _lastKill,
            _streak,
            me.PoseLevel < 0.6f || me.IsInPronePose,
            me.Velocity.magnitude,
            gun?.SelectedFireMode is not (Weapon.EFireMode.fullauto or Weapon.EFireMode.burst),
            Enemies.Age,
            Enemies.Left,
            _nearest,
            _wavesCleared,
            UnityEngine.Random.value));
        _lastShot = Time.time;
        if (Has(Perk.Explosive) && ++_shots % ExplosiveEvery == 0)
        {
            ammo = Gear.Create(Grenade).Cast<Ammo>();
        }
    }

    public static void Killed(Player me, IReadOnlyList<Death> deaths)
    {
        foreach (var death in deaths)
        {
            if (Has(Perk.Shockwave))
            {
                Shockwave(death.Place);
            }

            if (!death.ByPlayer)
            {
                continue;
            }

            _streak = Time.time - _lastKill <= PerkRules.AdrenalineSeconds ? _streak + 1 : 1;
            _lastKill = Time.time;
            if (Has(Perk.Vampire))
            {
                HealBy(me, VampireHealth);
            }

            if (Has(Perk.Scavenger))
            {
                Gear.AddRounds(GunInHands(me)?.GetCurrentMagazine(), ScavengerRounds);
            }

            if (Has(Perk.Headhunter) && death.Head)
            {
                HealBy(me, HeadhunterHealth);
                Gear.AddRounds(GunInHands(me)?.GetCurrentMagazine(), int.MaxValue);
            }

            if (Has(Perk.Reaper))
            {
                _reaped = Math.Min(_reaped + ReapedPerKill, MostReaped);
            }

            if (Has(Perk.Hardened) && _hardened < MostHardened)
            {
                _hardened += HardenedPerKill;
                ApplyToughness();
            }
        }
    }

    public static void WaveCleared(Player me)
    {
        _wavesCleared++;
        _guardianReady = true;
        if (Has(Perk.Grenadier))
        {
            Gear.Give(new() { Gear.Stored(HandGrenade), Gear.Stored(HandGrenade) });
        }

        if (Has(Perk.Armorer))
        {
            RepairArmor(me);
        }
    }

    public static void Tick(Player me)
    {
        if (_safeUntil > 0 && Time.time >= _safeUntil)
        {
            _safeUntil = 0;
            ApplyToughness();
        }

        WatchHealth(me);
        if (Has(Perk.SecondWind))
        {
            Fill(me.Physical.Stamina, me.Physical.StaminaCapacity);
            Fill(me.Physical.HandsStamina, me.Physical.HandsCapacity);
        }

        if (Has(Perk.GrowingMagazine))
        {
            _rounds += RoundsPerSecond * Time.deltaTime;
            if (_rounds >= 1)
            {
                _rounds--;
                Gear.AddRounds(GunInHands(me)?.GetCurrentMagazine(), 1);
            }
        }

        if (Has(Perk.IronBlood) && Time.time >= _nextClot)
        {
            _nextClot = Time.time + SecondsBetweenClots;
            StopEffects(me.ActiveHealthController);
        }

        if (Has(Perk.AutoSear))
        {
            MakeFullAuto(GunInHands(me));
        }

        if (Time.time >= _nextLook)
        {
            _nextLook = Time.time + SecondsBetweenLooks;
            LookAtEnemies(me);
        }
    }

    private static Weapon GunInHands(Player me)
    {
        return me.HandsController?.TryCast<Player.FirearmController>()?.Item;
    }

    private static void ApplyToughness()
    {
        Singleton<GameWorld>.Instance.MainPlayer.ActiveHealthController.SetDamageCoeff(_safeUntil > 0 ? 0 : _taken * (1 - _hardened));
    }

    private static void WatchHealth(Player me)
    {
        var health = me.HealthController.GetBodyPartHealth(EBodyPart.Common);
        if (health.Current < _health - 1)
        {
            _lastHurt = Time.time;
        }

        _health = health.Current;
        if (Has(Perk.Guardian) && _guardianReady && health.Current < health.Maximum * GuardianBelow)
        {
            _guardianReady = false;
            StopEffects(me.ActiveHealthController);
            HealBy(me, health.Maximum / 2);
            Scoring.Say("Guardian angel");
        }
        else if (Has(Perk.Regeneration) && Time.time - _lastHurt >= SecondsUntilRegeneration && health.Current < health.Maximum)
        {
            HealBy(me, RegenerationPerSecond * Time.deltaTime);
        }
    }

    private static void LookAtEnemies(Player me)
    {
        _nearest = float.MaxValue;
        foreach (var enemy in Enemies.Hostile())
        {
            _nearest = Math.Min(_nearest, Vector3.Distance(enemy.Position, me.Position));
            if (!Has(Perk.Executioner))
            {
                continue;
            }

            var health = enemy.HealthController.GetBodyPartHealth(EBodyPart.Common);
            if (health.Current < health.Maximum * ExecutionerHealth)
            {
                Enemies.Credit(enemy);
                enemy.ActiveHealthController.Kill(EDamageType.Bullet);
            }
        }
    }

    private static void Shockwave(Vector3 place)
    {
        foreach (var enemy in Enemies.Hostile())
        {
            if (Vector3.Distance(enemy.Position, place) <= ShockwaveMetres)
            {
                enemy.ActiveHealthController.ApplyDamage(EBodyPart.Chest, ShockwaveDamage, new DamageInfo());
                if (!enemy.HealthController.IsAlive)
                {
                    Enemies.Credit(enemy);
                }
            }
        }
    }

    private static void StopEffects(EFT.HealthSystem.ActiveHealthController health)
    {
        foreach (var part in Parts)
        {
            health.RemoveNegativeEffects(part);
        }
    }

    /// <summary>Spread over what is hurt and still works, so that none of it is lost.</summary>
    private static void HealBy(Player me, float amount)
    {
        var hurt = Parts.Where(part =>
        {
            var health = me.HealthController.GetBodyPartHealth(part);
            return health.Current > 0 && health.Current < health.Maximum;
        }).ToList();
        foreach (var part in hurt)
        {
            me.ActiveHealthController.ChangeHealth(part, amount / hurt.Count, new DamageInfo());
        }
    }

    private static void RepairArmor(Player me)
    {
        foreach (var item in me.Equipment.GetAllItems().ToManagedList())
        {
            foreach (var component in item.Components.ToManagedList())
            {
                var repairable = component.TryCast<RepairableComponent>();
                if (repairable != null && item.TryCast<Weapon>() == null && repairable.Durability < repairable.TemplateDurability)
                {
                    repairable.MaxDurability = repairable.TemplateDurability;
                    repairable.Durability = repairable.TemplateDurability;
                }
            }
        }
    }

    private static bool HasFullAuto(Weapon gun)
    {
        return Array.IndexOf((Weapon.EFireMode[])gun.FireMode.AvailableEFireModes, Weapon.EFireMode.fullauto) >= 0;
    }

    private static void MakeFullAuto(Weapon gun)
    {
        if (gun == null || gun.Pointer == _fullAutoChecked)
        {
            return;
        }

        _fullAutoChecked = gun.Pointer;
        if (AutoSearFits())
        {
            // The gun looks up its fire modes in a template, and only those. Changes this gun alone.
            gun.FireMode._template = Gear.Create(FullAutoSource).Cast<Weapon>().FireMode._template;
        }
    }

    /// <summary>A grenade that is as fast as a bullet, and hurts nobody but the one it hits.</summary>
    private static void StartExplosive()
    {
        var grenade = Gear.Create(Grenade).Cast<Ammo>().AmmoTemplate;
        var (fuze, speed, least, most, strength) = (grenade.FuzeArmTimeSec, grenade.InitialSpeed, grenade.MinExplosionDistance, grenade.MaxExplosionDistance, grenade.ExplosionStrength);
        var (damage, penetration, fragments) = (grenade.Damage, grenade.PenetrationPower, grenade.FragmentsCount);
        var (contusion, armor) = (grenade.Contusion, grenade.ArmorDistanceDistanceDamage);
        _restoreGrenade = () =>
        {
            (grenade.FuzeArmTimeSec, grenade.InitialSpeed, grenade.MinExplosionDistance, grenade.MaxExplosionDistance, grenade.ExplosionStrength) = (fuze, speed, least, most, strength);
            (grenade.Damage, grenade.PenetrationPower, grenade.FragmentsCount) = (damage, penetration, fragments);
            (grenade.Contusion, grenade.ArmorDistanceDistanceDamage) = (contusion, armor);
        };

        grenade.FuzeArmTimeSec = 0.01f;
        grenade.InitialSpeed = 300;
        grenade.MinExplosionDistance = BlastMetres / 2;
        grenade.MaxExplosionDistance = BlastMetres;
        grenade.ExplosionStrength = BlastStrength;
        grenade.Damage = ExplosiveDamage;
        grenade.PenetrationPower = ExplosivePenetration;
        grenade.FragmentsCount = 0;
        grenade.Contusion = Vector3.zero;
        grenade.ArmorDistanceDistanceDamage = Vector3.zero;
    }

    private static void Fill(Stamina stamina, float capacity)
    {
        if (stamina.Current < capacity)
        {
            stamina.UpdateStamina(capacity);
            if (stamina.Current < capacity)
            {
                stamina.Current = capacity;
                stamina.InvokeChangedAction();
            }
        }
    }
}
