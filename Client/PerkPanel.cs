using System;
using EFT.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LastShift;

/// <summary>The perks of this run and what they do, on the side of the inventory where a container would be. Nothing can be looted, so it is free.</summary>
internal static class PerkPanel
{
    private const string PanelName = "LastShiftPerks";
    private const float SecondsBetweenLooks = 0.25f;
    private const float Padding = 20;

    // Where that side is if the game does not say, as parts of the screen it is on.
    private static readonly Rect Usual = new(0.66f, 0.03f, 0.33f, 0.92f);

    private static GameObject _panel;
    private static TextMeshProUGUI _text;
    private static float _next;
    private static bool _failed;

    /// <summary>Whether the player is looking at it.</summary>
    public static bool IsOpen { get; private set; }

    public static void Tick(bool running)
    {
        if (_failed || (!running && _panel == null))
        {
            return;
        }

        try
        {
            var items = running ? Items() : null;
            IsOpen = items != null;
            if (items == null)
            {
                if (_panel != null)
                {
                    _panel.SetActive(false);
                }

                return;
            }

            if (_panel == null)
            {
                Build(items.transform);
            }

            if (_panel.activeSelf && Time.unscaledTime < _next)
            {
                return;
            }

            _next = Time.unscaledTime + SecondsBetweenLooks;
            if (!_panel.activeSelf)
            {
                _panel.SetActive(true);
                _panel.transform.SetAsLastSibling();
                Place(items);
            }

            _text.text = Cards.Details;
        }
        catch (Exception exception)
        {
            // Nothing else depends on it.
            _failed = true;
            IsOpen = false;
            LastShiftPlugin.LogSource.LogError($"Could not show the perks in the inventory. {exception}");
        }
    }

    private static ItemsPanel Items()
    {
        var screen = CommonUI.Instance?.InventoryScreen;
        if (screen == null || !screen.isActiveAndEnabled)
        {
            return null;
        }

        var items = screen._itemsPanel;
        return items != null && items.isActiveAndEnabled ? items : null;
    }

    private static void Place(ItemsPanel items)
    {
        var place = Usual;
        var whole = items.transform.TryCast<RectTransform>();
        var side = items._simpleStashPanel == null ? null : items._simpleStashPanel.transform.TryCast<RectTransform>();
        if (whole != null && side != null)
        {
            // In the game's own measure, whatever the shape of the screen.
            var low = whole.InverseTransformPoint(side.TransformPoint(side.rect.min));
            var high = whole.InverseTransformPoint(side.TransformPoint(side.rect.max));
            var all = whole.rect;
            var found = new Rect((low.x - all.xMin) / all.width, (low.y - all.yMin) / all.height, (high.x - low.x) / all.width, (high.y - low.y) / all.height);
            var fits = found.xMin > 0.45f && found.xMax < 1.05f && found.width is > 0.15f and < 0.5f && found.height is > 0.4f and < 1.1f;
            LastShiftPlugin.Detail($"The free side of the inventory is {found}{(fits ? "" : ", which cannot be right")}.");
            if (fits)
            {
                place = found;
            }
        }

        var panel = _panel.transform.Cast<RectTransform>();
        panel.anchorMin = place.min;
        panel.anchorMax = place.max;
        panel.offsetMin = panel.offsetMax = Vector2.zero;
    }

    private static void Build(Transform parent)
    {
        // A live update leaves the previous version's behind.
        var old = parent.Find(PanelName);
        if (old != null)
        {
            UnityEngine.Object.Destroy(old.gameObject);
        }

        var back = new GameObject(PanelName).AddComponent<Image>();
        _panel = back.gameObject;
        _panel.SetActive(false);
        back.rectTransform.SetParent(parent, false);
        back.color = new Color(0.04f, 0.04f, 0.04f, 0.94f);
        back.raycastTarget = false;
        _panel.AddComponent<LayoutElement>().ignoreLayout = true;

        _text = new GameObject("Text").AddComponent<TextMeshProUGUI>();
        _text.rectTransform.SetParent(back.rectTransform, false);
        _text.rectTransform.anchorMin = Vector2.zero;
        _text.rectTransform.anchorMax = Vector2.one;
        _text.rectTransform.offsetMin = new Vector2(Padding, Padding);
        _text.rectTransform.offsetMax = new Vector2(-Padding, -Padding);
        _text.alignment = TextAlignmentOptions.TopLeft;
        _text.raycastTarget = false;

        // A long run has more perks than fit at full size.
        _text.enableAutoSizing = true;
        _text.fontSizeMin = 9;
        _text.fontSizeMax = 20;
    }
}
