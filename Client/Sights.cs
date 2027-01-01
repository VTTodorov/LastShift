using System;
using System.Collections.Generic;
using System.Linq;
using EFT.InventoryLogic;

namespace LastShift;

/// <summary>Puts the sight on a gun that the player chose for it.</summary>
internal static class Sights
{
    private const int MostChoices = 4;

    /// <summary>Nothing in the list means the gun as it comes.</summary>
    public static List<SightOption> ChoicesFor(Gun gun)
    {
        var choices = SightList.All.Where(option => option.Preset == gun.Preset).ToList();

        // Those without a sight of their own still have their iron sights.
        if (choices.Count is > 0 and < MostChoices && choices.All(option => option.Parts.Length > 0))
        {
            choices.Add(null);
        }

        return choices;
    }

    public static void Put(Item weapon, SightOption option)
    {
        if (option == null || option.Parts.Length == 0)
        {
            return;
        }

        foreach (var place in option.Remove.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            At(weapon, place)?.RemoveItemWithoutRestrictions();
        }

        var slot = At(weapon, option.Place);
        foreach (var id in option.Parts)
        {
            var part = Gear.Create(id);
            if (slot == null || slot.ContainedItem != null || !slot.CheckCompatibility(part))
            {
                LastShiftPlugin.LogSource.LogWarning($"No place for {id} at {option.Place} of {option.Preset}.");
                return;
            }

            slot.AddWithoutRestrictions(part);
            slot = id == option.Parts[^1] ? null : TopOf(part, option.Parts[Array.IndexOf(option.Parts, id) + 1]);
        }
    }

    /// <summary>Where the next part goes on a mount.</summary>
    private static Slot TopOf(Item mount, string next)
    {
        var part = Gear.Create(next);
        return mount.TryCast<CompoundItem>()?.Slots.FirstOrDefault(slot => slot.ID.Contains("scope") && slot.ContainedItem == null && slot.CheckCompatibility(part));
    }

    private static Slot At(Item weapon, string place)
    {
        Slot found = null;
        var holder = weapon;
        foreach (var name in place.Split('/'))
        {
            found = holder?.TryCast<CompoundItem>()?.Slots.FirstOrDefault(slot => slot.ID == name);
            holder = found?.ContainedItem;
        }

        return found;
    }
}
