using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace LastShift;

internal static class WaveCleanup
{
    private static ConfigEntry<bool> enabled;
    private static ManualLogSource log;
    private static readonly HashSet<string> bots = new(StringComparer.Ordinal);
    private static readonly HashSet<string> dead = new(StringComparer.Ordinal);
    private static readonly HashSet<string> weapons = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> held = new();
    private static readonly Dictionary<string, WeaponPrefab> heldModels = new();
    private static bool warned;

    internal static void Configure(ConfigFile config, ManualLogSource logger)
    {
        log = logger;
        enabled = config.Bind("Gameplay", "Clear bot bodies and weapons", true,
            "Clear bot bodies and weapons between waves. / Перед новой волной убирать тела ботов и их оружие.");
    }

    // Keep IDs until the body appears, even across a restart in the same raid.
    internal static void Remember(string id)
    {
        if (!string.IsNullOrWhiteSpace(id)) bots.Add(id);
    }

    internal static void EndRaid()
    {
        bots.Clear();
        dead.Clear();
        weapons.Clear();
        held.Clear();
        heldModels.Clear();
        warned = false;
    }

    private static void Warn(Exception error)
    {
        if (warned) return;
        warned = true;
        log?.LogWarning("Could not clear a weapon. " + error.Message);
    }

    // The hands may already be detached when the corpse is processed.
    // Recheck ownership at cleanup, since a pooled model may have been reassigned.
    internal static void Capture(Player player)
    {
        try
        {
            if (bots.Count == 0 || !player || player.IsYourPlayer || !Coop.IsBot(player)) return;
            string id = player.ProfileId;
            if (!bots.Contains(id)) return;
            var hands = player.HandsController;
            var gun = hands?.Item?.TryCast<Weapon>();
            if (gun == null || string.IsNullOrEmpty(gun.Id)) return;
            held[id] = gun.Id;
            var root = hands.ControllerGameObject;
            if (!root || root == player.gameObject) return;
            var model = root.GetComponentInChildren<WeaponPrefab>(true);
            if (model && model._weaponData?.Id == gun.Id) heldModels[id] = model;
        }
        catch (Exception ex) { Warn(ex); }
    }

    private static void Note(Item item)
    {
        if (item != null && !string.IsNullOrEmpty(item.Id) && item.TryCast<Weapon>() != null)
            weapons.Add(item.Id);
    }

    // Record weapons before hiding the body. The game may still need the inventory.
    internal static bool ShouldClear(Corpse corpse)
    {
        if (enabled?.Value != true) return false;
        try
        {
            string id = corpse.PlayerProfileID;
            if (!bots.Contains(id)) return false;
            dead.Add(id);
            if (held.TryGetValue(id, out string gun)) weapons.Add(gun);
            try { Note(corpse.ItemInHands?.Value); }
            catch (Exception ex) { Warn(ex); }
            try
            {
                var gear = corpse.PlayerBody?.Equipment;
                Note(gear?.GetSlot(EquipmentSlot.FirstPrimaryWeapon)?.ContainedItem);
                Note(gear?.GetSlot(EquipmentSlot.SecondPrimaryWeapon)?.ContainedItem);
                Note(gear?.GetSlot(EquipmentSlot.Holster)?.ContainedItem);
            }
            catch (Exception ex) { Warn(ex); }
            return true;
        }
        catch (Exception ex) { Warn(ex); return false; }
    }

    private static bool Matches(string itemId, IPlayer owner, string main)
    {
        if (owner != null && (owner.IsYourPlayer || owner.ProfileId == main ||
            !dead.Contains(owner.ProfileId) || (!owner.IsAI && Coop.Client == null))) return false;
        return weapons.Contains(itemId) || owner != null;
    }

    private static bool Hide(GameObject go, Player main)
    {
        if (!go || !go.activeInHierarchy || go == main.gameObject || go.transform.IsChildOf(main.transform)) return false;
        var parent = go.GetComponentInParent<Player>();
        if (parent && (!dead.Contains(parent.ProfileId) || parent.IsYourPlayer || !Coop.IsBot(parent))) return false;
        go.SetActive(false);
        return true;
    }

    private static int HideModel(WeaponPrefab model, Player main, string recordedId)
    {
        if (!model) return 0;
        string current = model._weaponData?.Id;
        // A pooled prefab may already have been assigned to a different gun.
        if (recordedId != null && current != null && recordedId != current) return 0;
        if (!Matches(current ?? recordedId, model._player, main.ProfileId)) return 0;
        var root = model.gameObject;
        var mesh = model.WeaponObject;
        bool wasActive = root && root.activeInHierarchy;
        bool hidden = Hide(root, main);
        if (wasActive && !hidden) return 0;
        if (mesh && mesh != root && mesh.activeInHierarchy && !mesh.transform.IsChildOf(root.transform))
            hidden |= Hide(mesh, main);
        return hidden ? 1 : 0;
    }

    // Called once after the native cleanup, before spawning. Detached weapon
    // models can exist without any LootItem, so check both representations.
    internal static void AfterBodies()
    {
        if (dead.Count == 0) return;
        try
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            Player main = world?.MainPlayer;
            if (!main || string.IsNullOrEmpty(main.ProfileId)) return;
            int count = 0;
            var loot = world.LootList;
            for (int i = (loot?.Count ?? 0) - 1; i >= 0; --i)
            {
                try
                {
                    var obj = loot[i]?.TryCast<LootItem>();
                    if (!obj || !obj.gameObject.activeInHierarchy || obj.TryCast<Corpse>() != null) continue;
                    var gun = obj.Item?.TryCast<Weapon>();
                    if (gun == null || !Matches(gun.Id, obj.LastOwner, main.ProfileId)) continue;
                    if (Hide(obj.gameObject, main)) count++;
                }
                catch (Exception ex) { Warn(ex); }
            }
            foreach (string id in dead)
            {
                try
                {
                    if (heldModels.TryGetValue(id, out var model))
                        count += HideModel(model, main, held[id]);
                }
                catch (Exception ex) { Warn(ex); }
            }
            foreach (var model in UnityEngine.Object.FindObjectsOfType<WeaponPrefab>())
            {
                try { count += HideModel(model, main, null); }
                catch (Exception ex) { Warn(ex); }
            }
            LastShiftPlugin.Detail($"Cleared {dead.Count} bodies and {count} weapon models.");
        }
        catch (Exception ex) { Warn(ex); }
        finally
        {
            foreach (string id in dead)
            {
                bots.Remove(id);
                held.Remove(id);
                heldModels.Remove(id);
            }
            dead.Clear();
            weapons.Clear();
        }
    }
}
