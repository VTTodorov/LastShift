using System;
using EFT;
using EFT.UI;
using EFT.UI.Matchmaker;
using JsonType;
using SPTushonka.Common.Http;
using UnityEngine;

namespace LastShift;

/// <summary>Last Shift on the map select screen, next to Factory. It is Factory under a name and an id of its own.</summary>
internal static class MapEntry
{
    // The server has the name for this id.
    private const string EntryId = "6b34f1a05c0a5e0000000001";
    private const string FactoryId = "55f2d3fd4bdc2d5f408b4567";
    private const string Title = "Last Shift";

    // Factory is at 470, 510.
    private const float IconX = 385;
    private const float IconY = 545;

    private static readonly Color Amber = new(0.88f, 0.63f, 0.25f);

    private static LocationSettings.Location _entry;
    private static MatchMakerSelectionLocationScreen _screen;
    private static bool _chosen;

    /// <summary>F7 only does something if the map could not be added.</summary>
    public static bool Failed { get; private set; }

    public static bool IsEntry(LocationSettings.Location location)
    {
        return location != null && location._Id == EntryId;
    }

    /// <summary>Only while the screen makes its buttons: two maps with Factory's name for the scene could confuse the rest of the game.</summary>
    public static void Add(MatchMakerSelectionLocationScreen screen, LocationSettings locations)
    {
        try
        {
            _screen = screen;

            // Without the server's part it would be a normal raid, with the player's own gear.
            var answer = RequestHandler.GetJson("/lastshift/active");
            if (!answer.Contains("yes") && !answer.Contains("no"))
            {
                throw new InvalidOperationException("The server does not know this mod.");
            }

            _entry ??= Create(locations.locations[FactoryId]);
            locations.locations[EntryId] = _entry;
            Failed = false;
        }
        catch (Exception exception)
        {
            Failed = true;
            LastShiftPlugin.LogSource.LogError($"Last Shift is not on the map. {exception}");
        }
    }

    public static void Remove(LocationSettings locations)
    {
        locations?.locations?.Remove(EntryId);
    }

    public static void Tick()
    {
        // Read, because the screen changes its choice in more than one way.
        if (_screen != null && _screen.isActiveAndEnabled)
        {
            var chosen = IsEntry(_screen._selectedLocation);
            if (chosen != _chosen)
            {
                _chosen = chosen;
                LastShiftPlugin.Detail($"{(chosen ? "Chosen" : "No longer chosen")} on the map.");
            }
        }
    }

    /// <returns>Whether the raid that is about to start was chosen as a run. Good for one raid.</returns>
    public static bool TakeChoice()
    {
        var chosen = _chosen;
        _chosen = false;
        return chosen;
    }

    public static void Paint(LocationButton button)
    {
        if (button._iconImage != null)
        {
            button._iconImage.color = Amber;
        }
    }

    public static void Describe(LocationInfoPanel panel)
    {
        var best = Scoring.Best();
        panel._name.text = Title;
        panel._description.text = "The night crew never came home. Start with nothing, pick a gun, and hold the plant against wave after wave. "
            + "After each one you choose a card: supplies, a better gun, or something that changes how you fight. Bosses come every fifth wave, and only then can you leave. Clear wave 10 to win and open the next level. The foreman pays for every run, and twice as much if you walk out alive."
            + "\n\nYour own gear stays safe, whatever happens."
            + $"\n\n{(best == null ? "No runs finished yet." : $"<color=#E0A040>Best score: {best.Points:N0} in {best.Waves} waves{(best.Level > 0 ? $", level {best.Level}" : "")}</color>")}"
            + (Career.Open == 0 ? "" : $"\nOpen: level {Career.Open} of {Levels.Highest}")
            + $"\n\n{Career.Describe(3)}";
    }

    private static LocationSettings.Location Create(LocationSettings.Location factory)
    {
        var entry = factory.MemberwiseClone().Cast<LocationSettings.Location>();
        entry._Id = EntryId;
        entry.Name = Title;
        entry.IconX = IconX;
        entry.IconY = IconY;
        entry.DisabledForScav = true;

        // A new character has not opened Factory yet, but can play here. Factory itself stays closed.
        entry.LockedByQuest = false;
        entry.HiddenWhenLockedByQuest = false;

        // Fika takes the length of the raid from here.
        entry.EscapeTimeLimit = RaidCreatedPatch.Minutes;
        LastShiftPlugin.Detail("Last Shift is on the map.");
        return entry;
    }
}
