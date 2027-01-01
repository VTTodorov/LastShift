using System;
using System.Collections.Generic;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;

namespace LastShift;

/// <param name="Slots">Where it is worn, or nothing for something that is carried.</param>
/// <param name="Then">What happens once the player has it.</param>
internal sealed record Grant(Item Item, EquipmentSlot[] Slots, Action Then = null);

/// <summary>Takes the player's gear away and hands out new gear.</summary>
internal static class Gear
{
    private const float SecondsBetween = 0.25f;
    private const float GiveUpAfter = 20;
    private const float GiveUpStoringAfter = 3;
    private const int MostTries = 15;
    private const int MostSpareRounds = 120;
    private const float SecondsBeforeHands = 0.5f;

    // The knife stays, so that the hands are never empty. The rest of what stays cannot help.
    private static readonly EquipmentSlot[] Taken =
    {
        EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster, EquipmentSlot.Backpack,
        EquipmentSlot.TacticalVest, EquipmentSlot.ArmorVest, EquipmentSlot.Headwear, EquipmentSlot.Earpiece, EquipmentSlot.Eyewear,
        EquipmentSlot.FaceCover, EquipmentSlot.SecuredContainer
    };

    private static readonly EquipmentSlot[] GunSlots = { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster };

    private static readonly EquipmentSlot[] Changeable =
    {
        EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster,
        EquipmentSlot.ArmorVest, EquipmentSlot.Headwear, EquipmentSlot.TacticalVest, EquipmentSlot.Backpack
    };

    private static readonly EquipmentSlot[] Storage = { EquipmentSlot.TacticalVest, EquipmentSlot.Pockets, EquipmentSlot.Backpack };

    // The game's own places for what is on the quick keys.
    private static readonly EquipmentSlot[] HealStorage = { EquipmentSlot.Pockets, EquipmentSlot.TacticalVest, EquipmentSlot.Backpack };

    private static readonly Queue<Grant> Waiting = new();
    private static readonly List<Il2CppSystem.Threading.Tasks.Task> Loading = new();
    private static readonly Dictionary<string, string> AmmoOf = new();
    private static readonly Dictionary<string, Item> Builds = new();
    private static float _next;
    private static float _since;
    private static float _quietUntil;
    private static readonly Queue<(Item Item, int Tries)> Useless = new();
    private static Grant _wearing;
    private static Item _old;
    private static Item _oldGun;
    private static readonly HandOver HandOver = new();
    private static Weapon _toHands;
    private static float _toHandsAt;
    private static float _nextTidy;
    private static string _oldAmmo;

    public static void Reset()
    {
        Waiting.Clear();
        Loading.Clear();
        AmmoOf.Clear();
        Builds.Clear();
        _oldAmmo = null;
        Useless.Clear();
        _wearing = null;
        _old = null;
        _oldGun = null;
        _toHands = null;
    }

    /// <summary>For another run in the same raid. What is worn and the gun go when their replacements come, with all that is in them.</summary>
    public static void StartOver(Player me)
    {
        Reset();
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
    public static List<Grant> Armed(Gun gun, EquipmentSlot[] slots)
    {
        var item = CreateBuild(gun);
        var weapon = item.Cast<Weapon>();
        if (gun.Magazine != null && weapon.GetCurrentMagazine() == null)
        {
            weapon.GetMagazineSlot().Add(Create(gun.Magazine));
        }

        var grants = new List<Grant> { new(item, slots) };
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

    public static Func<string> Describe(Weapon weapon, Gun gun)
    {
        var modes = (Weapon.EFireMode[])weapon.FireMode.AvailableEFireModes;
        var speed = Array.IndexOf(modes, Weapon.EFireMode.fullauto) >= 0 ? "Full auto" : Array.IndexOf(modes, Weapon.EFireMode.burst) >= 0 ? "Bursts" : weapon.BoltAction ? "Bolt action" : "Single shots";
        var rounds = weapon.GetCurrentMagazine()?.MaxCount ?? weapon.Chambers.Length;
        var ammo = Create(gun.Ammo).Cast<Ammo>();
        var stats = ammo.AmmoTemplate;
        var name = ammo.Name.Localized();
        var damage = stats.Damage;
        var penetration = stats.PenetrationPower;
        var pellets = stats.ProjectileCount;
        var spares = Spares(gun);
        var loose = LooseRounds(gun);
        return () => Strings.Format("{0}, {1} {2}\n{3}{4} loose rounds\n", Strings.Get(speed), rounds,
                Strings.Get(rounds == 1 ? "round" : "rounds"), gun.Spares == 0 ? "" : Strings.Format("{0} spare magazines, ", spares), loose)
            + AmmoText.Describe(name, damage, penetration, pellets);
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

        var item = MarkAsNew(build.CloneItem());
        Sights.AddTo(item, gun);
        return item;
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

        var loading = Singleton<GameWorld>.Instance.ObjectsFactory.LoadBundlesAndCreatePools(
            ObjectsFactory.PoolsCategory.Raid,
            ObjectsFactory.AssemblyType.Local,
            models.Cast<Il2CppSystem.Collections.Generic.ICollection<ResourceKey>>(),
            JobYieldPriority.General);
        if (!Coop.Hosting) Loading.Add(loading);
        return loading;
    }

    public static void Give(List<Grant> grants)
    {
        // A stream of ammo grants must not keep a blocked pickup alive forever.
        if (Coop.Client == null || Waiting.Count == 0) _since = Time.time;
        Load(grants);
        foreach (var grant in grants)
        {
            Waiting.Enqueue(grant);
        }
    }

    internal static bool WaitingForPickup => Coop.Client != null && Waiting.Count > 0;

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
        if (Waiting.Count == 0)
        {
            return;
        }

        var late = Time.time - _since > GiveUpAfter;
        if (!late && Loading.Exists(task => !task.IsCompleted))
        {
            return;
        }

        foreach (var task in Loading)
        {
            if (task.IsFaulted)
            {
                LastShiftPlugin.LogSource.LogWarning($"Some models did not load. {task.Exception?.Message}");
            }
        }

        Loading.Clear();
        var grant = Waiting.Peek();
        // The local inventory can show an optimistic move before Fika replies.
        if (!late && Coop.Client?.PickingUp(grant.Item) == true) return;
        if (grant.Slots == null ? Store(me, grant.Item) : Wear(me, grant))
        {
            Waiting.Dequeue();
            _since = Time.time;
            grant.Then?.Invoke();
        }
        else if (late || (Coop.Client == null && grant.Slots == null && Time.time - _since > GiveUpStoringAfter))
        {
            LastShiftPlugin.LogSource.LogWarning($"Gave up on handing out {grant.Item.StringTemplateId}.");
            Waiting.Dequeue();
            _since = Time.time;
        }
    }

    /// <summary>Fills every magazine, and replaces the ones that were left behind.</summary>
    public static void Restock()
    {
        var gun = Cards.Gun;
        if (gun == null)
        {
            return;
        }

        var me = Singleton<GameWorld>.Instance.MainPlayer;
        AddAmmo(int.MaxValue);
        Give(new(Loose(gun, Math.Max(0, LooseRounds(gun) - CountLoose(me, gun.Ammo)))));
        if (gun.Spares == 0)
        {
            return;
        }

        var magazineId = CurrentGun(me)?.TryCast<Weapon>()?.GetCurrentMagazine()?.StringTemplateId;
        if (magazineId == null)
        {
            // It is being reloaded. The spare ones tell which it takes.
            magazineId = Magazines(me).Find(magazine => AmmoOf.ContainsKey(magazine.StringTemplateId))?.StringTemplateId;
        }

        if (magazineId == null)
        {
            return;
        }

        var spares = new List<Grant>();
        for (var i = Magazines(me).FindAll(magazine => magazine.StringTemplateId == magazineId).Count; i < Spares(gun) + 1; i++)
        {
            var spare = Create(magazineId);
            Refill(spare.Cast<Magazine>(), gun.Ammo);
            spares.Add(new(spare, null));
        }

        Give(spares);
    }

    /// <summary>An ammo pack: two magazines' worth, or some loose rounds. What does not fit in the magazines goes in the bags.</summary>
    public static void OpenPack()
    {
        var gun = Cards.Gun;
        if (gun == null)
        {
            return;
        }

        if (gun.Spares == 0)
        {
            Give(new(Loose(gun, LooseRounds(gun) / 2)));
            return;
        }

        var me = Singleton<GameWorld>.Instance.MainPlayer;
        var left = AddAmmo(2 * (Magazines(me).Find(magazine => AmmoOf.ContainsKey(magazine.StringTemplateId))?.MaxCount ?? 0));
        Give(new(Loose(gun, Math.Clamp(MostSpareRounds - CountLoose(me, gun.Ammo), 0, left))));
    }

    public static int AddRounds(Magazine magazine, int most)
    {
        // Rounds in a revolver sit in slots of their own, which the hands are busy with.
        if (magazine == null || magazine.TryCast<CylinderMagazine>() != null || magazine.Count >= magazine.MaxCount)
        {
            return 0;
        }

        var ammo = magazine.FirstRealAmmo()?.StringTemplateId ?? AmmoOf.GetValueOrDefault(magazine.StringTemplateId);
        if (ammo == null) return 0;
        int before = magazine.Count;
        if (Coop.Client != null)
        {
            // A Fika magazine already belongs to a player. Give the actual rounds
            // first and let the controller load them. A refused load leaves loose ammo.
            int count = Math.Min(most, magazine.MaxCount - before);
            int remaining = count;
            var grants = new List<Grant>();
            while (remaining > 0)
            {
                var stack = Create(ammo).Cast<Ammo>();
                int amount = Math.Min(remaining, Math.Max(1, stack.StackMaxSize));
                stack.StackObjectsCount = amount;
                remaining -= amount;
                grants.Add(new(stack, null, () =>
                {
                    var me = Singleton<GameWorld>.Instance.MainPlayer;
                    if (!Magazines(me).Exists(m => m.Id == magazine.Id)) return;
                    int load = Math.Min(amount, magazine.MaxCount - magazine.Count);
                    if (load > 0)
                        me.InventoryController.Cast<Player.PlayerInventoryController>().LoadMagazine(stack, magazine, load, false);
                }));
            }
            Give(grants);
            return count;
        }
        Refill(magazine, ammo, most);
        return magazine.Count - before;
    }

    /// <returns>How many did not fit.</returns>
    private static int AddAmmo(int rounds)
    {
        foreach (var magazine in Magazines(Singleton<GameWorld>.Instance.MainPlayer))
        {
            if (rounds > 0 && AmmoOf.ContainsKey(magazine.StringTemplateId))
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

    /// <summary>A new gun takes the place of the one in use, and anything else of what is worn there.</summary>
    /// <returns>Whether it is done. The game needs a moment to take the old one away.</returns>
    private static bool Wear(Player me, Grant grant)
    {
        if (_wearing != grant)
        {
            _wearing = grant;
            _oldGun = grant.Item.TryCast<Weapon>() == null ? null : CurrentGun(me);
            SetOld(_oldGun ?? me.Equipment.GetSlot(grant.Slots[0]).ContainedItem);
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
            if (slot.ContainedItem != null && slot.ContainedItem.Id != grant.Item.Id)
            {
                continue;
            }

            if (Coop.Client != null)
            {
                if (slot.ContainedItem == null && !Coop.Client.Give(me, grant.Item, slot.CreateItemAddress()))
                    return false;
            }
            else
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
                DropAmmoOf(me, grant);
                RememberAmmo(gun.GetCurrentMagazine());
                _toHands = gun;
                _toHandsAt = Time.time + SecondsBeforeHands;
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

    /// <summary>The gun in the hands, or the last one that was, or any.</summary>
    private static Item CurrentGun(Player me)
    {
        foreach (var item in new[] { me.HandsController?.Item, me.LastEquippedWeaponOrKnifeItem })
        {
            if (item?.TryCast<Weapon>() != null && SlotOf(me, item) != null)
            {
                return item;
            }
        }

        foreach (var name in GunSlots)
        {
            var item = me.Equipment.GetSlot(name).ContainedItem;
            if (item != null)
            {
                return item;
            }
        }

        return null;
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
                if (Coop.Client != null)
                {
                    me.InventoryController.RemoveItem(item, Answer($"Removing {item.StringTemplateId}"));
                    break;
                }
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

    /// <summary>It would only fill the bags, unless the new gun takes it too.</summary>
    private static void DropAmmoOf(Player me, Grant next)
    {
        var kept = next.Item.Cast<Weapon>().GetCurrentMagazine()?.StringTemplateId;
        foreach (var item in me.Equipment.GetAllItems().ToManagedList())
        {
            var isOldMagazine = AmmoOf.ContainsKey(item.StringTemplateId) && item.StringTemplateId != kept && SlotOf(me, item) == null;
            if (item.Id != next.Item.Id && ((isOldMagazine && item.CurrentAddress?.Container?.ParentItem?.TryCast<Weapon>() == null) || (_oldAmmo != null && IsLoose(item, _oldAmmo))))
            {
                Discard(item);
            }
        }

        _oldAmmo = Cards.Gun?.Ammo;
    }

    private static void Tidy(Player me)
    {
        if (_toHands != null && Time.time >= _toHandsAt)
        {
            me.LastEquippedWeaponOrKnifeItem = _toHands;
            _toHands = null;
            me.TrySetLastEquippedWeapon();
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
                if (Coop.Client != null && grid.Contains(item)) return true;
                var location = grid.CheckCompatibility(item) ? grid.FindLocationForItem(item) : null;
                if (location != null)
                {
                    if (Coop.Client != null) return Coop.Client.Give(me, item, location);
                    me.InventoryController.AddAndRaiseEvents(item, location);
                    return grid.Contains(item);
                }
            }
        }

        return false;
    }
}
