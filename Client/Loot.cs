using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace LastShift;

/// <summary>Enemies sometimes drop something useful, and nothing else can be picked up. Walking over a drop takes it.</summary>
internal static class Loot
{
    private const float AmmoChance = 0.3f;
    private const float HealChance = 0.15f;
    private const float TakeMetres = 1.7f;
    private const float TakeHeight = 2.2f;
    private const float SecondsBetweenCleanups = 1;
    private const float SecondsToLoad = 10;

    private sealed class Drop
    {
        public string Heal;
        public Item Item;
        public Vector3 Place;
        public int Wave;
        public float Since;
        public Il2CppSystem.Threading.Tasks.Task Loading;
        public LootItem Shown;
        public bool Tried;
    }

    private static readonly List<Drop> Drops = new();
    private static readonly HashSet<string> Thrown = new();
    private static readonly List<GameObject> GunsOfDead = new();
    private static float _nextCleanup;
    private static bool _reported;

    public static void Reset()
    {
        // The things themselves go with the raid.
        Drops.Clear();
        Thrown.Clear();
        GunsOfDead.Clear();
        _nextCleanup = 0;
        _reported = false;
    }

    /// <summary>For another run in the same raid.</summary>
    public static void Clear()
    {
        Drops.ForEach(Remove);
        Drops.Clear();
    }

    /// <summary>Whether the player is kept from using it.</summary>
    public static bool Forbids(IInteractive thing)
    {
        var item = thing?.TryCast<LootItem>();
        if (item != null)
        {
            return item.TryCast<Corpse>() != null || !IsPlayers(item);
        }

        return thing?.TryCast<LootableContainer>() != null;
    }

    /// <summary>The player's old gun disappears from the floor.</summary>
    public static void Trash(Item item)
    {
        Trash(item.Id);
        Team.Send(TeamMessages.Write(MessageKind.Trash, item.Id));
    }

    public static void Trash(string id)
    {
        Thrown.Add(id);
    }

    public static void DropFrom(IReadOnlyList<Death> deaths, int wave)
    {
        foreach (var death in deaths)
        {
            var boss = death.Role.ToString().StartsWith("boss");
            var luck = (Perks.Has(Perk.Scrounger) ? 2 : 1) * (Career.Has(Rule.FewDrops) ? Levels.Drops : 1);
            var aside = Vector3.zero;
            if (Cards.Gun != null && (boss || UnityEngine.Random.value < AmmoChance * luck))
            {
                Add(Cards.Gun.Box, null, death.Place, wave);
                aside = Vector3.right * 0.5f;
            }

            if (boss || UnityEngine.Random.value < HealChance * luck)
            {
                var heal = Heals.ForDrop();
                Add(heal, heal, death.Place + aside, wave);
            }
        }
    }

    public static void Tick(Player me)
    {
        for (var i = Drops.Count - 1; i >= 0; i--)
        {
            var drop = Drops[i];
            if (!drop.Tried && (drop.Loading == null || drop.Loading.IsCompleted || Time.time - drop.Since > SecondsToLoad))
            {
                drop.Tried = true;
                Show(drop, me);
            }

            // It may have rolled away from where it fell.
            var place = drop.Shown != null ? drop.Shown.transform.position : drop.Place;
            var way = place - me.Position;
            if (Math.Abs(way.y) < TakeHeight && new Vector2(way.x, way.z).magnitude < TakeMetres)
            {
                Take(drop);
                Drops.RemoveAt(i);
            }
        }

        if (Time.time >= _nextCleanup)
        {
            _nextCleanup = Time.time + SecondsBetweenCleanups;
            CleanFloor();
        }
    }

    /// <summary>What was left behind for a whole wave is gone.</summary>
    public static void WaveCleared(int wave)
    {
        foreach (var drop in Drops.FindAll(drop => drop.Wave < wave))
        {
            Remove(drop);
            Drops.Remove(drop);
        }
    }

    public static IEnumerable<(Vector3 Place, string Text)> Marks()
    {
        foreach (var drop in Drops)
        {
            var place = drop.Shown != null ? drop.Shown.transform.position : drop.Place;
            yield return (place + Vector3.up * 0.4f, drop.Heal == null ? "<color=#E0C060>AMMO</color>" : "<color=#7CC47C>HEAL</color>");
        }
    }

    private static void Add(string templateId, string heal, Vector3 place, int wave)
    {
        var item = Gear.Create(templateId);
        Drops.Add(new Drop
        {
            Item = item,
            Heal = heal,
            Place = place,
            Wave = wave,
            Since = Time.time,
            Loading = Gear.Load(new() { new Grant(item, null) })
        });
        LastShiftPlugin.Detail($"Dropped {(heal == null ? "ammo" : $"heal {heal}")}.");
    }

    private static void Show(Drop drop, Player me)
    {
        try
        {
            drop.Shown = Singleton<GameWorld>.Instance.ThrowItem(drop.Item, me.Cast<IPlayer>(), drop.Place + Vector3.up * 0.6f, Quaternion.identity, Vector3.zero, Vector3.zero, false);
        }
        catch (Exception exception)
        {
            // It can still be taken, the label says where it is.
            LastShiftPlugin.LogSource.LogWarning($"Could not show a drop. {exception.Message.Split('\n')[0]}");
        }
    }

    private static void Take(Drop drop)
    {
        Remove(drop);
        if (drop.Heal == null)
        {
            Gear.OpenPack();
            Scoring.Say("Ammo pack");
        }
        else
        {
            Scoring.Say(Heals.PickUp(drop.Heal));
        }

        LastShiftPlugin.Detail($"Took {(drop.Heal == null ? "ammo" : $"heal {drop.Heal}")}.");
    }

    private static void Remove(Drop drop)
    {
        if (drop.Shown != null)
        {
            Singleton<GameWorld>.Instance.DestroyLoot(drop.Item.Id);
        }
    }

    /// <summary>A dead hand lets go of its gun, and from then on it is not a part of the body any more. It is no loot either, so nothing else finds it.</summary>
    public static void LetGo(Rigidbody gun)
    {
        if (Run.IsOn && gun != null)
        {
            var whole = gun.GetComponentInParent<WeaponPrefab>();
            GunsOfDead.Add(whole != null ? whole.gameObject : gun.gameObject);
        }
    }

    /// <summary>Every body costs the game time, and nobody needs them. They are only switched off, because the game still looks at some of its dead later.</summary>
    public static void ClearBodies()
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            var list = world.LootList;
            var cleared = 0;
            for (var i = 0; i < list.Count; i++)
            {
                var body = list[i]?.TryCast<Corpse>();
                if (body != null && body.PlayerProfileID != world.MainPlayer.ProfileId && body.gameObject.activeSelf)
                {
                    body.gameObject.SetActive(false);
                    cleared++;
                }
            }

            var guns = 0;
            foreach (var gun in GunsOfDead)
            {
                if (gun != null && gun.activeSelf)
                {
                    gun.SetActive(false);
                    guns++;
                }
            }

            GunsOfDead.Clear();
            LastShiftPlugin.Detail($"Cleared {cleared} bodies and {guns} of their guns.");
        }
        catch (Exception exception)
        {
            LastShiftPlugin.LogSource.LogWarning($"Could not clear the bodies. {exception}");
        }
    }

    /// <summary>The guns the dead let go of, and whatever else lies around. What the player threw away on purpose stays.</summary>
    private static void CleanFloor()
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            var gone = new List<string>();
            var list = world.LootList;
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i]?.TryCast<LootItem>();
                if (item == null || item.TryCast<Corpse>() != null || Drops.Exists(drop => drop.Item.Id == item.ItemId))
                {
                    continue;
                }

                if (!IsPlayers(item) || Thrown.Contains(item.ItemId))
                {
                    gone.Add(item.ItemId);
                }
            }

            gone.ForEach(world.DestroyLoot);
        }
        catch (Exception exception) when (!_reported)
        {
            _reported = true;
            LastShiftPlugin.LogSource.LogWarning($"Could not clean the floor. {exception}");
        }
        catch (Exception)
        {
            // Said once already, and nothing depends on it: what lies there cannot be picked up.
        }
    }

    private static bool IsPlayers(LootItem item)
    {
        // What a teammate puts down is for everyone.
        var owner = item.LastOwner?.ProfileId;
        return owner != null && (owner == Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId || Team.Others.Any(other => other.ProfileId == owner)) && !Drops.Exists(drop => drop.Item.Id == item.ItemId);
    }
}
