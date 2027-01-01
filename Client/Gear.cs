using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;

namespace LastShift;

/// <param name="Slots">Where it is worn, or nothing for something that is carried.</param>
/// <param name="Then">What happens once the player has it.</param>
/// <param name="Gun">If it is one.</param>
internal sealed record Grant(Item Item, EquipmentSlot[] Slots, Action Then = null, Gun Gun = null);

/// <summary>Takes the player's gear away and hands out new gear.</summary>
internal static class Gear
{
    private const float SecondsBetween = 0.25f;
    private const float GiveUpAfter = 20;
    private const float GiveUpOnGunAfter = 90;
    private const float GiveUpStoringAfter = 3;
    private const int MostTries = 15;
    private const int MostSpareRounds = 120;
    private const float SecondsBeforeHands = 0.5f;

    /// <summary>How long it waits for hands that are busy changing.</summary>
    private const float MostSecondsForHands = 5;

    // The knife stays, so that the hands are never empty. The rest of what stays cannot help.
    private static readonly EquipmentSlot[] Taken =
    {
        EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster, EquipmentSlot.Backpack,
        EquipmentSlot.TacticalVest, EquipmentSlot.ArmorVest, EquipmentSlot.Headwear, EquipmentSlot.Earpiece, EquipmentSlot.Eyewear,
        EquipmentSlot.FaceCover, EquipmentSlot.SecuredContainer
    };

    // The usual place first. The others are for when the player moved a gun there.
    private static readonly EquipmentSlot[] PrimarySlots = { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon };
    private static readonly EquipmentSlot[] SecondarySlots = { EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.FirstPrimaryWeapon };
    private static readonly EquipmentSlot[] PistolSlots = { EquipmentSlot.Holster, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.FirstPrimaryWeapon };

    private static readonly EquipmentSlot[] Changeable =
    {
        EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster,
        EquipmentSlot.ArmorVest, EquipmentSlot.Headwear, EquipmentSlot.TacticalVest, EquipmentSlot.Backpack
    };

    private static readonly EquipmentSlot[] Storage = { EquipmentSlot.TacticalVest, EquipmentSlot.Pockets, EquipmentSlot.Backpack };

    // The game's own places for what is on the quick keys.
    private static readonly EquipmentSlot[] HealStorage = { EquipmentSlot.Pockets, EquipmentSlot.TacticalVest, EquipmentSlot.Backpack };

    /// <param name="Magazine">The kind it takes, or nothing for loose rounds only.</param>
    private sealed record Owned(Gun Gun, Weapon Weapon, string Magazine);

    // At most one primary and one secondary.
    private static readonly Dictionary<bool, Owned> Guns = new();
    private static readonly Queue<Grant> Waiting = new();
    private static readonly List<Il2CppSystem.Threading.Tasks.Task> Loading = new();
    private static readonly Dictionary<string, string> AmmoOf = new();
    private static readonly Dictionary<string, Item> Builds = new();
    private static readonly Dictionary<string, (Magazine Magazine, int Most)> AfterReload = new();
    private static float _next;
    private static float _since;
    private static float _quietUntil;
    private static readonly Queue<(Item Item, int Tries)> Useless = new();
    private static Grant _wearing;
    private static Item _old;
    private static bool _takesInHands;
    private static readonly HandOver HandOver = new();
    private static Weapon _toHands;
    private static float _toHandsAt;
    private static float _nextTidy;

    public static void Reset()
    {
        Guns.Clear();
        ForgetWork();
    }

    private static void ForgetWork()
    {
        Waiting.Clear();
        Loading.Clear();
        AmmoOf.Clear();
        Builds.Clear();
        AfterReload.Clear();
        Useless.Clear();
        _wearing = null;
        _old = null;
        _takesInHands = false;
        _toHands = null;
    }

    /// <summary>For another run in the same raid. What is worn and the guns go when their replacements come, with all that is in them.</summary>
    public static void StartOver(Player me)
    {
        ForgetWork();
        var pockets = me.Equipment.GetSlot(EquipmentSlot.Pockets)?.ContainedItem?.TryCast<CompoundItem>();
        if (pockets != null)
        {
            foreach (var item in pockets.GetAllItems().ToManagedList())
            {
                if (item.Id != pockets.Id && item.CurrentAddress?.Container?.ParentItem?.Id == pockets.Id)
                {
                    Discard(item);
                }
            }
        }
    }

    public static void Strip(Profile profile)
    {
        var equipment = profile.Inventory.Equipment;
        var count = 0;
        foreach (var name in Taken)
        {
            var slot = equipment.GetSlot(name);
            if (slot?.ContainedItem != null)
            {
                slot.RemoveItemWithoutRestrictions();
                count++;
            }
        }

        var pockets = equipment.GetSlot(EquipmentSlot.Pockets)?.ContainedItem?.TryCast<CompoundItem>();
        if (pockets != null)
        {
            foreach (var grid in pockets.Grids)
            {
                grid.RemoveAll();
            }

            foreach (var slot in pockets.Slots)
            {
                if (slot.ContainedItem != null)
                {
                    slot.RemoveItemWithoutRestrictions();
                }
            }
        }

        LastShiftPlugin.Detail($"Put {count} worn items and the pockets' contents aside for this raid.");
    }

    public static Item Create(string templateId)
    {
        var item = Singleton<ItemFactory>.Instance.GetPresetItem(templateId) ?? throw new InvalidOperationException($"The game has no item {templateId}.");
        return MarkAsNew(item);
    }

    private static Item MarkAsNew(Item item)
    {
        foreach (var part in item.GetAllItems().ToManagedList())
        {
            part.SpawnedInSession = true;
        }

        return item;
    }

    public static Grant Worn(string templateId, EquipmentSlot slot)
    {
        return new(Create(templateId), new[] { slot });
    }

    public static Grant Stored(string templateId)
    {
        return new(Create(templateId), null);
    }

    /// <summary>The gun first, loaded, then what feeds it.</summary>
    public static List<Grant> Armed(Gun gun, SightOption sight)
    {
        var item = CreateBuild(gun);
        Sights.Put(item, sight);
        var weapon = item.Cast<Weapon>();
        if (gun.Magazine != null && weapon.GetCurrentMagazine() == null)
        {
            weapon.GetMagazineSlot().Add(Create(gun.Magazine));
        }

        var slots = gun.Pistol ? PistolSlots : GunRoles.IsSecondary(gun) ? SecondarySlots : PrimarySlots;
        var grants = new List<Grant> { new(item, slots, null, gun) };
        var magazine = weapon.GetCurrentMagazine();
        var cylinder = magazine?.TryCast<CylinderMagazine>();
        if (cylinder != null)
        {
            LoadSlots(cylinder.Camoras, gun.Ammo);
        }
        else if (magazine != null)
        {
            Refill(magazine, gun.Ammo);
        }
        else
        {
            LoadSlots(weapon.Chambers, gun.Ammo);
        }

        for (var i = 0; i < Spares(gun) && magazine != null; i++)
        {
            var spare = Create(magazine.StringTemplateId);
            Refill(spare.Cast<Magazine>(), gun.Ammo);
            grants.Add(new(spare, null));
        }

        grants.AddRange(Loose(gun, LooseRounds(gun)));
        return grants;
    }

    public static string Describe(Weapon weapon, Gun gun)
    {
        var modes = (Weapon.EFireMode[])weapon.FireMode.AvailableEFireModes;
        var speed = Array.IndexOf(modes, Weapon.EFireMode.fullauto) >= 0 ? "Full auto" : Array.IndexOf(modes, Weapon.EFireMode.burst) >= 0 ? "Bursts" : weapon.BoltAction ? "Bolt action" : "Single shots";
        var rounds = weapon.GetCurrentMagazine()?.MaxCount ?? weapon.Chambers.Length;
        var ammo = Create(gun.Ammo).Cast<Ammo>();
        var stats = ammo.AmmoTemplate;
        return $"{speed}, {rounds} round{(rounds == 1 ? "" : "s")}\n{(gun.Spares == 0 ? "" : $"{Spares(gun)} spare magazines, ")}{LooseRounds(gun)} loose rounds\n"
            + AmmoText.Describe(ammo.Name.Localized(), stats.Damage, stats.PenetrationPower, stats.ProjectileCount);
    }

    /// <summary>To drag onto an empty magazine, or for guns without one.</summary>
    private static int LooseRounds(Gun gun)
    {
        return (gun.Spares == 0 ? 40 : 60) * (Perks.Has(Perk.Bandolier) ? 2 : 1);
    }

    private static int Spares(Gun gun)
    {
        return gun.Spares == 0 ? 0 : gun.Spares + (Perks.Has(Perk.Bandolier) ? 2 : 0);
    }

    /// <summary>The build the list names, or the plain gun if the game does not know it.</summary>
    private static Item CreateBuild(Gun gun)
    {
        if (Builds.Count == 0)
        {
            foreach (var preset in (JsonType.ItemPreset[])Singleton<ItemFactory>.Instance.SavedPresets)
            {
                Builds[preset.Id] = preset.Item;
            }
        }

        if (!Builds.TryGetValue(gun.Preset, out var build) || build == null)
        {
            LastShiftPlugin.LogSource.LogWarning($"No build {gun.Preset} for {gun.Name}, using the plain gun.");
            return Create(gun.Item);
        }

        return MarkAsNew(build.CloneItem());
    }

    private static IEnumerable<Grant> Loose(Gun gun, int rounds)
    {
        while (rounds > 0)
        {
            var ammo = Create(gun.Ammo);
            ammo.StackObjectsCount = Math.Min(Math.Max(ammo.StackMaxSize, 1), rounds);
            rounds -= ammo.StackObjectsCount;
            yield return new(ammo, null);
        }
    }

    private static void LoadSlots(Slot[] slots, string ammoId)
    {
        foreach (var slot in slots)
        {
            if (slot.ContainedItem == null)
            {
                var ammo = Create(ammoId);
                ammo.StackObjectsCount = 1;
                slot.AddWithoutRestrictions(ammo);
            }
        }
    }

    /// <summary>The game only has the models in memory that were in the raid from the start.</summary>
    /// <returns>What to wait for, or nothing.</returns>
    public static Il2CppSystem.Threading.Tasks.Task Load(List<Grant> grants)
    {
        if (grants.Count == 0)
        {
            return null;
        }

        var models = new Il2CppSystem.Collections.Generic.List<ResourceKey>();
        foreach (var grant in grants)
        {
            foreach (var part in grant.Item.GetAllItems().ToManagedList())
            {
                // Without the second one, using a medkit jams the hands.
                foreach (var model in new[] { part.Prefab, part.UsePrefab })
                {
                    if (model != null && !string.IsNullOrEmpty(model.path))
                    {
                        models.Add(model);
                    }
                }
            }
        }

        return Singleton<GameWorld>.Instance.ObjectsFactory.LoadBundlesAndCreatePools(
            ObjectsFactory.PoolsCategory.Raid,
            ObjectsFactory.AssemblyType.Local,
            models.Cast<Il2CppSystem.Collections.Generic.ICollection<ResourceKey>>(),
            JobYieldPriority.Immediate);
    }

    public static void Give(List<Grant> grants)
    {
        // Only for these. Those of the cards that were not picked can take longer.
        var loading = Load(grants);
        if (loading != null)
        {
            Loading.Add(loading);
        }

        foreach (var grant in grants)
        {
            Waiting.Enqueue(grant);
        }

        _since = Time.time;
    }

    /// <summary>Whether something is still on its way to the player.</summary>
    public static bool IsBusy => Waiting.Count > 0 || _toHands != null;

    public static bool IsWaiting(Item item)
    {
        foreach (var grant in Waiting)
        {
            if (grant.Item.Id == item.Id)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Takes it out of the bags as soon as the game allows it.</summary>
    public static void Discard(Item item)
    {
        Useless.Enqueue((item, 0));
    }

    /// <summary>One item at a time, because the game needs a moment for each.</summary>
    public static void Tick(Player me)
    {
        if (Time.time < _next)
        {
            return;
        }

        _next = Time.time + SecondsBetween;
        try
        {
            OpenWornBags(me);
        }
        catch (Exception exception) when (Time.time >= _quietUntil)
        {
            _quietUntil = Time.time + 10;
            LastShiftPlugin.LogSource.LogError($"Could not open the worn bags. {exception}");
        }
        catch (Exception)
        {
            // Reported a moment ago. The gear still has to be handed out.
        }

        Tidy(me);
        FillAfterReload(me);
        if (Waiting.Count == 0)
        {
            return;
        }

        var late = Time.time - _since > GiveUpAfter;
        if (Loading.Exists(task => !task.IsCompleted))
        {
            if (!late)
            {
                return;
            }

            if (Waiting.Peek().Gun is { } gun)
            {
                // A gun without its model breaks the hands for good, so the player rather keeps the old one.
                if (Time.time - _since > GiveUpOnGunAfter)
                {
                    LastShiftPlugin.LogSource.LogWarning($"The models of {gun.Name} did not load.");
                    Waiting.Dequeue();
                    _since = Time.time;
                }

                return;
            }
        }

        foreach (var task in Loading)
        {
            if (task.IsFaulted)
            {
                LastShiftPlugin.LogSource.LogWarning($"Some models did not load. {task.Exception?.Message}");
            }
        }

        Loading.RemoveAll(task => task.IsCompleted);
        var grant = Waiting.Peek();
        if (grant.Slots == null ? Store(me, grant.Item) : Wear(me, grant))
        {
            Waiting.Dequeue();
            if (Loading.Count == 0)
            {
                _since = Time.time;
            }

            grant.Then?.Invoke();
        }
        else if (late || (grant.Slots == null && Time.time - _since > GiveUpStoringAfter))
        {
            LastShiftPlugin.LogSource.LogWarning($"Gave up on handing out {grant.Item.StringTemplateId}.");
            Waiting.Dequeue();
            _since = Time.time;
        }
    }

    /// <summary>Fills every magazine of both guns, and replaces the ones that were left behind.</summary>
    public static void Restock()
    {
        var me = Singleton<GameWorld>.Instance.MainPlayer;
        AddAmmo(int.MaxValue);
        var grants = new List<Grant>();

        // Two guns can share their rounds or even their magazines, and then need enough for both.
        foreach (var same in Guns.Values.GroupBy(owned => owned.Gun.Ammo))
        {
            grants.AddRange(Loose(same.First().Gun, Math.Max(0, same.Sum(owned => LooseRounds(owned.Gun)) - CountLoose(me, same.Key))));
        }

        foreach (var same in Guns.Values.Where(owned => owned.Gun.Spares > 0 && owned.Magazine != null).GroupBy(owned => owned.Magazine))
        {
            for (var i = Magazines(me).FindAll(magazine => magazine.StringTemplateId == same.Key).Count; i < same.Sum(owned => Spares(owned.Gun) + 1); i++)
            {
                var spare = Create(same.Key);
                Refill(spare.Cast<Magazine>(), same.First().Gun.Ammo);
                grants.Add(new(spare, null));
            }
        }

        Give(grants);
    }

    /// <summary>An ammo pack: two magazines' worth, or some loose rounds. What does not fit in the magazines goes in the bags.</summary>
    /// <param name="gun">The one it was dropped for. If it was replaced since, the new one gets it.</param>
    public static void OpenPack(Gun gun)
    {
        if (!Guns.TryGetValue(GunRoles.IsSecondary(gun), out var owned))
        {
            return;
        }

        gun = owned.Gun;
        if (gun.Spares == 0 || owned.Magazine == null)
        {
            Give(new(Loose(gun, LooseRounds(gun) / 2)));
            return;
        }

        var me = Singleton<GameWorld>.Instance.MainPlayer;
        var left = AddAmmo(2 * (Magazines(me).Find(magazine => magazine.StringTemplateId == owned.Magazine)?.MaxCount ?? 0), owned.Magazine);
        Give(new(Loose(gun, Math.Clamp(MostSpareRounds - CountLoose(me, gun.Ammo), 0, left))));
    }

    /// <summary>The gun in the hands, or else the one that was there last, or any.</summary>
    public static Gun GunInUse(Player me)
    {
        foreach (var item in new[] { me.HandsController?.Item, me.LastEquippedWeaponOrKnifeItem })
        {
            var owned = item == null ? null : Guns.Values.FirstOrDefault(owned => owned.Weapon.Id == item.Id);
            if (owned != null)
            {
                return owned.Gun;
            }
        }

        return Guns.Values.FirstOrDefault()?.Gun;
    }

    /// <returns>How many it takes, maybe only after the reload that is going on.</returns>
    public static int AddRounds(Magazine magazine, int most)
    {
        // Rounds in a revolver sit in slots of their own, which the hands are busy with.
        if (magazine == null || magazine.TryCast<CylinderMagazine>() != null || magazine.Count >= magazine.MaxCount)
        {
            return 0;
        }

        var ammo = magazine.FirstRealAmmo()?.StringTemplateId ?? AmmoOf.GetValueOrDefault(magazine.StringTemplateId);
        if (ammo == null)
        {
            return 0;
        }

        var missing = Math.Min(magazine.MaxCount - magazine.Count, most);
        if (IsReloading(Singleton<GameWorld>.Instance.MainPlayer))
        {
            // The reload puts in as many as were missing when it began. Together it would be too much.
            AfterReload[magazine.Id] = (magazine, Math.Max(most, AfterReload.GetValueOrDefault(magazine.Id).Most));
            return missing;
        }

        Refill(magazine, ammo, missing);
        return missing;
    }

    private static void FillAfterReload(Player me)
    {
        if (AfterReload.Count == 0 || IsReloading(me))
        {
            return;
        }

        var late = new List<(Magazine Magazine, int Most)>(AfterReload.Values);
        AfterReload.Clear();
        foreach (var (magazine, most) in late)
        {
            AddRounds(magazine, most);
        }
    }

    /// <param name="kind">Only for magazines of this kind, or for all.</param>
    /// <returns>How many did not fit.</returns>
    private static int AddAmmo(int rounds, string kind = null)
    {
        foreach (var magazine in Magazines(Singleton<GameWorld>.Instance.MainPlayer))
        {
            if (rounds > 0 && AmmoOf.ContainsKey(magazine.StringTemplateId) && (kind == null || magazine.StringTemplateId == kind))
            {
                rounds -= AddRounds(magazine, rounds);
            }
        }

        return rounds;
    }

    private static List<Magazine> Magazines(Player me)
    {
        var found = new List<Magazine>();
        foreach (var item in me.Equipment.GetAllItems().ToManagedList())
        {
            var magazine = item.TryCast<Magazine>();
            if (magazine != null)
            {
                found.Add(magazine);
            }
        }

        return found;
    }

    private static int CountLoose(Player me, string ammoId)
    {
        var count = 0;
        foreach (var item in me.Equipment.GetAllItems().ToManagedList())
        {
            count += IsLoose(item, ammoId) ? item.StackObjectsCount : 0;
        }

        return count;
    }

    private static bool IsLoose(Item item, string ammoId)
    {
        var holder = item.StringTemplateId == ammoId ? item.CurrentAddress?.Container?.ParentItem : null;
        return holder != null && holder.TryCast<Magazine>() == null && holder.TryCast<Weapon>() == null;
    }

    private static void Refill(Magazine magazine, string ammoId, int most = int.MaxValue)
    {
        var missing = Math.Min(magazine.MaxCount - magazine.Count, most);
        var stacks = magazine.Cartridges._items;
        if (missing > 0 && stacks != null && stacks.Count > 0)
        {
            var top = stacks[stacks.Count - 1];
            if (top.StringTemplateId == ammoId)
            {
                var added = Math.Min(Math.Max(top.StackMaxSize - top.StackObjectsCount, 0), missing);
                top.StackObjectsCount += added;
                missing -= added;
            }
        }

        while (missing > 0)
        {
            var ammo = Create(ammoId);
            ammo.StackObjectsCount = Math.Min(Math.Max(ammo.StackMaxSize, 1), missing);
            missing -= ammo.StackObjectsCount;
            if (magazine.Cartridges.Add(ammo, false).Failed)
            {
                LastShiftPlugin.LogSource.LogWarning($"{magazine.ShortName} did not take {ammo.ShortName}.");
                return;
            }
        }
    }

    /// <summary>A new primary takes the place of the old primary, a new secondary that of the old secondary, and anything else of what is worn there.</summary>
    /// <returns>Whether it is done. The game needs a moment to take the old one away.</returns>
    private static bool Wear(Player me, Grant grant)
    {
        if (_wearing != grant)
        {
            _wearing = grant;
            var old = grant.Gun == null ? me.Equipment.GetSlot(grant.Slots[0]).ContainedItem : Guns.GetValueOrDefault(GunRoles.IsSecondary(grant.Gun))?.Weapon;
            var hands = me.HandsController?.Item;
            _takesInHands = grant.Gun != null && (!GunRoles.IsSecondary(grant.Gun) || hands?.TryCast<Weapon>() == null || hands.Id == old?.Id);
            SetOld(old);
        }

        if (_old != null && SlotOf(me, _old) != null)
        {
            TakeAway(me, _old);
            return false;
        }

        var refused = false;
        foreach (var name in grant.Slots)
        {
            var slot = me.Equipment.GetSlot(name);
            if (slot.ContainedItem != null)
            {
                continue;
            }

            me.InventoryController.AddAndRaiseEvents(grant.Item, slot.CreateItemAddress());
            LastShiftPlugin.Detail($"{grant.Item.StringTemplateId} is in {name}: {slot.ContainedItem != null}, examined: {me.Profile.Examined(grant.Item)}.");
            if (slot.ContainedItem == null)
            {
                refused = true;
                continue;
            }

            var gun = grant.Item.TryCast<Weapon>();
            if (gun != null)
            {
                TakeOver(me, new(grant.Gun, gun, gun.GetCurrentMagazine()?.StringTemplateId));
                if (_takesInHands)
                {
                    _toHands = gun;
                    _toHandsAt = Time.time + SecondsBeforeHands;
                }
            }

            return true;
        }

        if (refused)
        {
            LastShiftPlugin.LogSource.LogWarning($"Nowhere to wear {grant.Item.StringTemplateId}, so it goes in the bags.");
            return Store(me, grant.Item);
        }

        SetOld(me.Equipment.GetSlot(grant.Slots[0]).ContainedItem);
        return false;
    }

    private static void SetOld(Item item)
    {
        _old = item;
        HandOver.Start(Time.time);
    }

    private static Slot SlotOf(Player me, Item item)
    {
        foreach (var name in Changeable)
        {
            var slot = me.Equipment.GetSlot(name);
            if (slot.ContainedItem != null && slot.ContainedItem.Pointer == item.Pointer)
            {
                return slot;
            }
        }

        return null;
    }

    /// <summary>Asks nicely first. The game refuses while it is busy with the item, and says so only in the answer.</summary>
    private static void TakeAway(Player me, Item item)
    {
        var reloading = IsReloading(me);
        if (HandOver.IsPatient(Time.time, reloading))
        {
            // Not the game's fault, so the new item is not given up on.
            _since = Time.time;
        }

        switch (HandOver.Next(Time.time, reloading))
        {
            case HandOverStep.Drop:
                Loot.Trash(item);
                me.InventoryController.ThrowItem(item, false, Answer($"Dropping {item.StringTemplateId}"));
                break;
            case HandOverStep.Remove:
                me.InventoryController.RemoveItem(item, Answer($"Removing {item.StringTemplateId}"));
                break;
            case HandOverStep.Force:
                LastShiftPlugin.LogSource.LogWarning($"The game did not let go of {item.StringTemplateId}, taking it by force.");
                if (LetGo(me, item, reloading))
                {
                    SlotOf(me, item)?.RemoveItemWithoutRestrictions();
                }

                break;
        }
    }

    private static bool IsReloading(Player me)
    {
        return me.HandsController?.TryCast<Player.FirearmController>()?.IsInReloadOperation() == true;
    }

    /// <summary>
    /// Has the hands put the gun away for good, while it is still worn. Without that they hold on to a gun that no longer
    /// exists and refuse every other item for the rest of the raid.
    /// </summary>
    /// <returns>Whether the item can be taken.</returns>
    private static bool LetGo(Player me, Item item, bool reloading)
    {
        if (!reloading && me.HandsController?.Item?.Pointer != item.Pointer)
        {
            return true;
        }

        try
        {
            me.DestroyController();
            ForgetOldHands(me);
            me._ScheduledProcess_k__BackingField = null;
            me._processStatus = Player.EProcessStatus.None;
            var knife = me.Equipment.GetSlot(EquipmentSlot.Scabbard)?.ContainedItem;
            if (knife == null)
            {
                me.SetEmptyHands(null);
            }
            else
            {
                me.LastEquippedWeaponOrKnifeItem = knife;
                me.TrySetLastEquippedWeapon();
            }

            LastShiftPlugin.Detail($"The hands let go of {item.StringTemplateId}.");
            return true;
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogWarning($"The hands did not let go of {item.StringTemplateId}. {exception.Message.Split('\n')[0]}");
            return false;
        }
    }

    /// <summary>
    /// Hands put away this way still hear about every step the player takes, and trip over it. Whoever is told after
    /// them, such as the next gun, then hears nothing and gets stuck in its next reload.
    /// </summary>
    private static void ForgetOldHands(Player me)
    {
        var movement = me.MovementContext;
        movement.OnStateChangedField = WithoutOldHands(me, movement.OnStateChangedField)?.Cast<MovementContext.OnStateChangeDelegate>();
        movement.PhysicalConditionChangedField = WithoutOldHands(me, movement.PhysicalConditionChangedField)?.Cast<Il2CppSystem.Action<EPhysicalCondition, EPhysicalCondition>>();
    }

    private static Il2CppSystem.Delegate WithoutOldHands(Player me, Il2CppSystem.Delegate all)
    {
        if (all == null)
        {
            return null;
        }

        var left = all;
        foreach (var one in all.GetInvocationList())
        {
            // Not "!= null", which Unity also denies for something destroyed that is still there.
            var hands = one.Target?.TryCast<Player.AbstractHandsController>();
            if (hands is not null && hands.Pointer != me._handsController?.Pointer)
            {
                left = Il2CppSystem.Delegate.Remove(left, one);
            }
        }

        return left;
    }

    private static Callback Answer(string what)
    {
        return (Action<IResult>)(result =>
        {
            LastShiftPlugin.Detail(result == null || result.Succeed ? $"{what} worked." : $"{what} failed: {result.Error}");
        });
    }

    /// <summary>The ammo of the old gun would only fill the bags, unless one of the two that are left takes it.</summary>
    private static void TakeOver(Player me, Owned next)
    {
        var secondary = GunRoles.IsSecondary(next.Gun);
        var old = Guns.GetValueOrDefault(secondary);
        Guns[secondary] = next;
        RememberAmmo(next.Weapon.GetCurrentMagazine());
        foreach (var item in me.Equipment.GetAllItems().ToManagedList())
        {
            var isOldMagazine = AmmoOf.ContainsKey(item.StringTemplateId) && Guns.Values.All(owned => owned.Magazine != item.StringTemplateId)
                && item.CurrentAddress?.Container?.ParentItem?.TryCast<Weapon>() == null;
            var isOldAmmo = old != null && Guns.Values.All(owned => owned.Gun.Ammo != old.Gun.Ammo) && IsLoose(item, old.Gun.Ammo);
            if (isOldMagazine || isOldAmmo)
            {
                Discard(item);
            }
        }
    }

    private static void Tidy(Player me)
    {
        // Asking while the hands are still changing, or for the gun that is in them already, leaves them empty.
        var isChanging = me._processStatus != Player.EProcessStatus.None && Time.time < _toHandsAt + MostSecondsForHands;
        if (_toHands != null && Time.time >= _toHandsAt && !isChanging)
        {
            LastShiftPlugin.Detail($"Into the hands: {_toHands.StringTemplateId}, now {me.HandsController?.Item?.StringTemplateId}, {me._processStatus}, {Time.time - _toHandsAt:0.00} s later.");
            if (me.HandsController?.Item?.Id != _toHands.Id)
            {
                me.LastEquippedWeaponOrKnifeItem = _toHands;
                me.TrySetLastEquippedWeapon();
            }

            _toHands = null;
        }
        else if (Useless.Count > 0 && Time.time >= _nextTidy)
        {
            // The game does only one of these at a time.
            _nextTidy = Time.time + 1;
            var (item, tries) = Useless.Dequeue();
            if (IsWaiting(item))
            {
                Useless.Enqueue((item, tries));
            }
            else if (me.Equipment.GetAllItems().ToManagedList().Exists(carried => carried.Id == item.Id))
            {
                // It also refuses while the hands are busy, so keep asking.
                me.InventoryController.RemoveItem(item, (Action<IResult>)(result =>
                {
                    var worked = result == null || result.Succeed;
                    if (!worked && tries + 1 < MostTries)
                    {
                        Useless.Enqueue((item, tries + 1));
                        return;
                    }

                    LastShiftPlugin.Detail($"Removing {item.StringTemplateId} {(worked ? "worked" : $"failed: {result.Error}")} after {tries + 1} tries.");
                }));
            }
        }
    }

    /// <summary>The game lets nobody into a bag they have not searched, and a new one counts as that. Whatever is worn is open right away.</summary>
    private static void OpenWornBags(Player me)
    {
        foreach (var name in Storage)
        {
            var bag = me.Equipment.GetSlot(name)?.ContainedItem?.TryCast<SearchableItem>();
            if (bag == null || me.SearchController.IsSearched(bag))
            {
                continue;
            }

            var search = me.SearchController.Cast<PlayerSearchController>();
            search._searchedItems.Add(bag);
            foreach (var item in bag.GetAllItems().ToManagedList())
            {
                search.SetItemAsKnown(item, false);
            }

            search.InvokeItemSearched(bag);
            LastShiftPlugin.Detail($"Opened {bag.StringTemplateId} in {name}: {search.IsSearched(bag)}.");
        }
    }

    private static void RememberAmmo(Magazine magazine)
    {
        var ammo = magazine?.FirstRealAmmo()?.StringTemplateId;
        if (ammo != null)
        {
            AmmoOf[magazine.StringTemplateId] = ammo;
        }
    }

    private static bool Store(Player me, Item item)
    {
        foreach (var name in Heals.IsOurs(item) ? HealStorage : Storage)
        {
            var container = me.Equipment.GetSlot(name)?.ContainedItem?.TryCast<CompoundItem>();
            var bag = container?.TryCast<SearchableItem>();
            if (container == null || (bag != null && !me.SearchController.IsSearched(bag)))
            {
                continue;
            }

            foreach (var grid in container.Grids)
            {
                var location = grid.CheckCompatibility(item) ? grid.FindLocationForItem(item) : null;
                if (location != null)
                {
                    me.InventoryController.AddAndRaiseEvents(item, location);
                    return grid.Contains(item);
                }
            }
        }

        return false;
    }
}
