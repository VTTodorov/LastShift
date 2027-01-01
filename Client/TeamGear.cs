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

/// <summary>
/// Everyone's game has a copy of everyone's gear, and the host checks every move of an item against its copy. So whatever
/// this mod gives or refills has to be the same in all of them.
/// </summary>
internal static class TeamGear
{
    private const float SecondsToAnswer = 8;
    private const float SecondsToFit = 10;
    private const float SecondsBetweenChanges = 0.5f;

    private sealed record Change(string Owner, float Until, AddedItem Added = null, Item Item = null, Il2CppSystem.Threading.Tasks.Task Loading = null, ChangedItem Changed = null, string Gone = null);

    private static readonly Dictionary<int, (HashSet<string> Missing, float Until)> Asked = new();
    private static readonly List<(string Asker, int Number, Il2CppSystem.Threading.Tasks.Task Task, float Until)> Answers = new();
    private static readonly List<Change> Incoming = new();
    private static readonly Dictionary<string, Item> Touched = new();
    private static int _number;
    private static float _nextChange;

    public static void Reset()
    {
        Asked.Clear();
        Answers.Clear();
        Incoming.Clear();
        Touched.Clear();
    }

    /// <summary>Whether somebody still needs a moment to load what is about to be given.</summary>
    public static bool IsWaiting
    {
        get
        {
            var here = Team.Reachable;
            foreach (var number in Asked.Where(entry => Time.time > entry.Value.Until || !entry.Value.Missing.Overlaps(here)).Select(entry => entry.Key).ToList())
            {
                Asked.Remove(number);
            }

            return Asked.Count > 0;
        }
    }

    public static void AskToLoad(List<ResourceKey> models)
    {
        var others = Team.Reachable;
        if (others.Count == 0 || models.Count == 0)
        {
            return;
        }

        Asked[++_number] = (others, Time.time + SecondsToAnswer);
        Team.Send(TeamMessages.Write(new LoadRequest(_number, models.Select(model => (model.path, model.rcid)).Distinct().ToList())));
    }

    public static void Load(string sender, LoadRequest request)
    {
        var models = new Il2CppSystem.Collections.Generic.List<ResourceKey>();
        foreach (var (path, rcid) in request.Models)
        {
            models.Add(new ResourceKey { path = path, rcid = rcid.Length == 0 ? null : rcid });
        }

        Answers.Add((sender, request.Number, Gear.LoadModels(models), Time.time + SecondsToAnswer));
    }

    public static void Loaded(string sender, LoadAnswer answer)
    {
        if (answer.To == Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId && Asked.TryGetValue(answer.Number, out var asked))
        {
            asked.Missing.Remove(sender);
        }
    }

    /// <summary>Right after the player got it. <see cref="IsWaiting"/> until the others have it too.</summary>
    public static void Added(Item item)
    {
        if (!Team.InRaid)
        {
            return;
        }

        var address = item.CurrentAddress;
        var place = address?.TryCast<GridItemAddress>()?.LocationInGrid;
        Team.Send(TeamMessages.Write(new AddedItem(address.Container.ParentItem.Id, address.Container.ID, place is not null, place?.x ?? 0, place?.y ?? 0, place?.r == ItemRotation.Vertical, Team.Pack(item))));

        // They answer once they have it. Until then the player should not do anything with it that they would hear of.
        AskToLoad(Gear.ModelsOf(new() { new Grant(item, null) }).ToManagedList());
    }

    /// <summary>For something that was refilled or repaired in place.</summary>
    public static void Touch(Item item)
    {
        if (Team.InRaid)
        {
            Touched[item.Id] = item;
        }
    }

    public static void Queue(string owner, AddedItem added)
    {
        // Usually loaded already, because the owner asks for that first. But without a model it could not be shown in their hands.
        var item = Team.Unpack(added.Item);
        var loading = Gear.LoadModels(Gear.ModelsOf(new() { new Grant(item, null) }));
        Incoming.Add(new(owner, Time.time + SecondsToFit, Added: added, Item: item, Loading: loading));
        Apply();
    }

    public static void Queue(string owner, ChangedItem changed)
    {
        Incoming.Add(new(owner, Time.time + SecondsToFit, Changed: changed));
        Apply();
    }

    public static void QueueGone(string owner, string id)
    {
        Incoming.Add(new(owner, Time.time + SecondsToFit, Gone: id));
        Apply();
    }

    private static bool Remove(Player owner, string id)
    {
        var item = Find(owner, id);
        item?.CurrentAddress?.RemoveWithoutRestrictions(item);
        return true;
    }

    public static void Tick(Player me)
    {
        Apply();
        for (var i = Answers.Count - 1; i >= 0; i--)
        {
            var (asker, number, task, until) = Answers[i];
            if (Time.time > until || ((task == null || task.IsCompleted) && !Incoming.Exists(change => change.Owner == asker)))
            {
                Answers.RemoveAt(i);
                Team.Send(TeamMessages.Write(new LoadAnswer(asker, number)));
            }
        }

        if (Touched.Count > 0 && Time.time >= _nextChange)
        {
            _nextChange = Time.time + SecondsBetweenChanges;
            SendTouched(me);
        }
    }

    /// <summary>Right away, for when the game is about to do something with one of these.</summary>
    private static void SendTouched(Player me)
    {
        var carried = me.Equipment.GetAllItems().ToManagedList().Select(item => item.Id).ToHashSet();
        foreach (var item in Touched.Values.Where(item => carried.Contains(item.Id)))
        {
            var magazine = item.TryCast<Magazine>() == null ? null : Team.Pack(item);
            var repairable = item.Components.ToManagedList().Select(component => component.TryCast<RepairableComponent>()).FirstOrDefault(component => component != null);
            Team.Send(TeamMessages.Write(new ChangedItem(item.Id, magazine, item.TryCast<Meds>()?.MedKitComponent?.HpResource ?? -1, repairable?.Durability ?? -1, repairable?.MaxDurability ?? -1)));
        }

        Touched.Clear();
    }

    /// <summary>In order for each player. What does not fit yet waits, because the copy can be a moment behind.</summary>
    private static void Apply()
    {
        var blocked = new HashSet<string>();
        for (var i = 0; i < Incoming.Count; i++)
        {
            var change = Incoming[i];
            if (blocked.Contains(change.Owner))
            {
                continue;
            }

            var late = Time.time > change.Until;
            var done = true;
            try
            {
                var owner = OwnerOf(change.Owner);
                done = owner != null && (change.Added != null ? Add(owner, change, late)
                    : change.Changed != null ? Renew(owner, change.Changed)
                    : Remove(owner, change.Gone));
            }
            catch (Exception exception)
            {
                LastShiftPlugin.LogSource.LogWarning($"Could not update a teammate's gear. {exception}");
            }

            if (!done && !late)
            {
                blocked.Add(change.Owner);
                continue;
            }

            if (!done)
            {
                LastShiftPlugin.LogSource.LogWarning($"A teammate's gear is out of step: {change.Added?.Container ?? change.Changed?.Id}.");
            }

            Incoming.RemoveAt(i--);
        }
    }

    private static bool Add(Player owner, Change change, bool force)
    {
        if (!force && change.Loading?.IsCompleted == false)
        {
            return false;
        }

        var (added, item) = (change.Added, change.Item);
        var parent = Find(owner, added.Parent)?.TryCast<CompoundItem>();
        if (parent == null)
        {
            return false;
        }

        if (Find(owner, item.Id) != null)
        {
            return true;
        }

        ItemAddress address = null;
        if (added.InGrid)
        {
            foreach (var grid in parent.Grids)
            {
                if (grid.ID == added.Container)
                {
                    address = grid.CreateItemAddress(new LocationInGrid(added.X, added.Y, added.Rotated ? ItemRotation.Vertical : ItemRotation.Horizontal));
                    break;
                }
            }
        }
        else
        {
            foreach (var slot in parent.Slots)
            {
                if (slot.ID != added.Container)
                {
                    continue;
                }

                if (slot.ContainedItem != null)
                {
                    if (!force)
                    {
                        return false;
                    }

                    slot.RemoveItemWithoutRestrictions();
                }

                address = slot.CreateItemAddress();
                break;
            }
        }

        if (address == null)
        {
            return false;
        }

        owner.InventoryController.AddAndRaiseEvents(item, address);
        return Find(owner, item.Id) != null;
    }

    private static bool Renew(Player owner, ChangedItem changed)
    {
        var item = Find(owner, changed.Id);
        if (item == null)
        {
            return false;
        }

        var magazine = item.TryCast<Magazine>();
        if (changed.Magazine != null && magazine != null)
        {
            Replace(magazine, Team.Unpack(changed.Magazine).Cast<Magazine>());
        }

        var kit = item.TryCast<Meds>()?.MedKitComponent;
        if (kit != null && changed.Resource >= 0)
        {
            kit.HpResource = changed.Resource;
        }

        if (changed.Durability >= 0)
        {
            foreach (var component in item.Components.ToManagedList())
            {
                var repairable = component.TryCast<RepairableComponent>();
                if (repairable != null)
                {
                    repairable.MaxDurability = changed.MaxDurability;
                    repairable.Durability = changed.Durability;
                }
            }
        }

        item.RaiseRefreshEvent();
        return true;
    }

    /// <summary>The same rounds with the same ids, because moving them later names them.</summary>
    private static void Replace(Magazine magazine, Magazine now)
    {
        Empty(magazine.Cartridges);
        var rounds = now.Cartridges.Items.ToManagedList();
        Empty(now.Cartridges);
        foreach (var round in rounds)
        {
            if (magazine.Cartridges.Add(round, false).Failed)
            {
                LastShiftPlugin.LogSource.LogWarning($"A teammate's {magazine.ShortName} did not take {round.ShortName}.");
            }
        }
    }

    private static void Empty(StackSlot stack)
    {
        foreach (var round in Enumerable.Reverse(stack.Items.ToManagedList()).ToList())
        {
            round.CurrentAddress.RemoveWithoutRestrictions(round);
        }
    }

    private static Player OwnerOf(string id)
    {
        return Team.Others.FirstOrDefault(other => other.ProfileId == id);
    }

    private static Item Find(Player owner, string id)
    {
        if (owner == null)
        {
            return null;
        }

        return owner.Equipment.Id == id ? owner.Equipment : owner.Equipment.GetAllItems().ToManagedList().Find(item => item.Id == id);
    }
}
