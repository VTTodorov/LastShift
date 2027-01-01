using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Il2Cpp;
using static LastShift.HealOrder;

namespace LastShift;

/// <summary>One set of heals that is refilled and upgraded after every wave, instead of a pile of them. What the player found is left alone.</summary>
internal static class Heals
{
    // The first is for the start, then one per wave. The last one repeats.
    private static readonly (string Name, string[] Ids)[] Steps =
    {
        ("AI-2, 2 tourniquets", new[] { Ai2, Bandage, Tourniquet, Tourniquet }),
        ("Car kit, 2 tourniquets", new[] { CarKit, Tourniquet, Tourniquet }),
        ("IFAK, CALOK-B, tourniquet", new[] { Ifak, Calok, Tourniquet }),
        ("IFAK, CALOK-B, tourniquet, splint", new[] { Ifak, Calok, Tourniquet, Splint }),
        ("AFAK, CALOK-B, tourniquet, splint", new[] { Afak, Calok, Tourniquet, Splint }),
        ("AFAK, 2 CALOK-B, splint", new[] { Afak, Calok, Calok, Splint }),
        ("AFAK, 2 CALOK-B, splint, Propital", new[] { Afak, Calok, Calok, Splint, Propital }),
        ("Grizzly, CALOK-B, tourniquet, Propital", new[] { Grizzly, Calok, Tourniquet, Propital }),
        ("Grizzly, 2 CALOK-B, Propital", new[] { Grizzly, Calok, Calok, Propital }),
        ("Grizzly, 2 CALOK-B, 2 Propitals", new[] { Grizzly, Calok, Calok, Propital, Propital })
    };

    private static readonly List<Item> Ours = new();
    private static int _wave;
    private static int _ahead;
    private static int _extraTourniquets;

    private static string _kit = "";
    public static string Text => _extraTourniquets == 0 ? Strings.Get(_kit)
        : Strings.Format("{0}, +{1} {2}", Strings.Get(_kit), _extraTourniquets, _extraTourniquets == 1 ? "tourniquet" : "tourniquets");

    private static int Step => Math.Clamp(_wave + _ahead - (Career.Has(Rule.WeakHeals) ? Levels.WavesBehind : 0), 0, Steps.Length - 1);

    public static bool CanSkipAhead => Step < Steps.Length - 1;

    public static void Reset()
    {
        Ours.Clear();
        _wave = _ahead = _extraTourniquets = 0;
        _kit = "";
    }

    public static void After(int wave)
    {
        _wave = wave;
        Update();
    }

    public static void SkipAhead(int steps)
    {
        _ahead += steps;
        Update();
    }

    public static void AddTourniquets(int count)
    {
        _extraTourniquets += count;
        Update();
    }

    /// <summary>Something of the current level: what is used up if there is anything, or a single-use one.</summary>
    public static string ForDrop()
    {
        var ids = Target();
        var needed = ids.Where(id => !Ours.Exists(item => item.StringTemplateId == id && !IsUsed(item) && IsCarried(item))).ToList();
        var small = ids.Where(id => id is Bandage or Tourniquet or Calok or Splint or Propital).ToList();
        var from = needed.Count > 0 ? needed : small;
        return from[UnityEngine.Random.Range(0, from.Count)];
    }

    /// <returns>What to tell the player.</returns>
    public static string PickUp(string id)
    {
        var used = Ours.Find(item => item.StringTemplateId == id && IsUsed(item) && IsCarried(item));
        if (used != null && Coop.Client == null)
        {
            Refill(used);
            return Strings.Format("{0} refilled", used.ShortName.Localized());
        }
        if (used != null)
        {
            Ours.Remove(used);
            Gear.Discard(used);
        }

        var grant = Gear.Stored(id);
        if (Ours.Count(item => item.StringTemplateId == id && IsCarried(item)) < Target().Count(wanted => wanted == id))
        {
            Ours.Add(grant.Item);
        }

        Gear.Give(new() { grant });
        return Strings.Format("Found {0}", grant.Item.ShortName.Localized());
    }

    public static bool IsOurs(Item item)
    {
        return item != null && Ours.Exists(ours => ours.Id == item.Id);
    }

    public static bool IsCarriedHeal(Item item)
    {
        return IsOurs(item) && Singleton<GameWorld>.Instance?.MainPlayer?.Equipment.GetAllItems().ToManagedList().Exists(carried => carried.Id == item.Id) == true;
    }

    private static List<string> Target()
    {
        return Steps[Step].Ids.Concat(Enumerable.Repeat(Tourniquet, _extraTourniquets)).ToList();
    }

    private static bool IsUsed(Item item)
    {
        var kit = item.TryCast<Meds>()?.MedKitComponent;
        return kit != null && kit.HpResource < kit.MaxHpResource;
    }

    private static bool IsCarried(Item item)
    {
        return Gear.IsWaiting(item) || Singleton<GameWorld>.Instance.MainPlayer.Equipment.GetAllItems().ToManagedList().Exists(carried => carried.Id == item.Id);
    }

    private static void Update()
    {
        _kit = Steps[Step].Name;
        var missing = Target();
        var carried = Singleton<GameWorld>.Instance.MainPlayer.Equipment.GetAllItems().ToManagedList().Select(item => item.Id).ToHashSet();
        Ours.RemoveAll(item => !carried.Contains(item.Id) && !Gear.IsWaiting(item));

        var outdated = new List<Item>();
        foreach (var item in Ours)
        {
            if (Coop.Client != null && IsUsed(item))
            {
                outdated.Add(item);
                continue;
            }
            if (Coop.Client == null) Refill(item);
            if (!missing.Remove(item.StringTemplateId))
            {
                outdated.Add(item);
            }
        }

        LastShiftPlugin.Detail($"Heals: {Text}. Kept {Ours.Count - outdated.Count}, new {missing.Count}, outdated {outdated.Count}.");
        var grants = missing.Select(Gear.Stored).ToList();
        Ours.AddRange(grants.Select(grant => grant.Item));
        if (grants.Count == 0)
        {
            outdated.ForEach(Gear.Discard);
        }
        else
        {
            // The medkit comes first. The old one goes only once the new one is there, should the bags be full.
            grants[0] = grants[0] with { Then = () => outdated.ForEach(Gear.Discard) };
            Gear.Give(grants);
        }
    }

    private static void Refill(Item item)
    {
        var kit = item.TryCast<Meds>()?.MedKitComponent;
        if (kit != null && kit.HpResource < kit.MaxHpResource)
        {
            kit.HpResource = kit.MaxHpResource;
            item.RaiseRefreshEvent();
        }
    }
}
