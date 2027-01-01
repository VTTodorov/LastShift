using System;
using System.Collections.Generic;
using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using UnityEngine;

namespace LastShift;

/// <summary>The game's own pictures of guns, with everything that is on them.</summary>
internal static class Pictures
{
    private static readonly Dictionary<string, ItemIcon> Known = new();

    public static void Reset()
    {
        Known.Clear();
    }

    /// <returns>Nothing while the game is still drawing it.</returns>
    public static Sprite Of(Item item)
    {
        if (!Known.TryGetValue(item.Id, out var icon))
        {
            try
            {
                icon = ItemViewFactory.LoadItemIcon(item);
            }
            catch (Exception exception)
            {
                // The card says what is on the gun as well.
                LastShiftPlugin.LogSource.LogWarning($"No picture of {item.StringTemplateId}. {exception.Message.Split('\n')[0]}");
            }

            Known[item.Id] = icon;
        }

        return icon?.Sprite;
    }
}
