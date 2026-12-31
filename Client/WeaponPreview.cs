using System;
using EFT.UI.DragAndDrop;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LastShift;

/// <summary>One per card view. Poll the game's icon cache only while a weapon icon is pending.</summary>
internal sealed class WeaponPreview
{
    private Card _card;
    private bool _russian;
    private Image _picture;
    private ItemIcon _pending;
    private float _pollAt;
    private float _retryAt;
    private float _stopAt;
    private static bool _warned;

    public void Clear()
    {
        if (_card == null)
        {
            return;
        }
        _card = null;
        _pending = null;
        _retryAt = 0;
        if (_picture)
        {
            _picture.enabled = false;
            _picture.sprite = null;
        }
    }

    private static void Layout(TMP_Text label, bool picture)
    {
        var rect = label.rectTransform;
        rect.anchoredPosition = new Vector2(0, picture ? -182 : -82);
        rect.sizeDelta = new Vector2(rect.sizeDelta.x, picture ? 164 : 264);
        label.textWrappingMode = TextWrappingModes.Normal;
    }

    public void Show(Card card, TMP_Text label)
    {
        try
        {
            if (!ReferenceEquals(_card, card) || _russian != Strings.Russian)
            {
                Clear();
                _card = card;
                _russian = Strings.Russian;
                Layout(label, false);
                label.text = card.GunText?.Invoke() ?? Strings.Get(card.Text);
                if (card.GunText == null)
                {
                    return;
                }

                _pollAt = 0;
                _retryAt = Time.unscaledTime + 1.5f;
                _stopAt = Time.unscaledTime + 8;
                _pending = ItemViewFactory.LoadItemIcon(card.Items[0].Item, 1, false);
            }

            var now = Time.unscaledTime;
            if ((_pending == null && _retryAt == 0) || now < _pollAt)
            {
                return;
            }

            _pollAt = now + 0.1f;
            var sprite = _pending?.Sprite;
            if (!sprite)
            {
                if (now >= _stopAt)
                {
                    _pending = null;
                    _retryAt = 0;
                }
                else if (_retryAt > 0 && now >= _retryAt)
                {
                    _retryAt = 0;
                    _pending = ItemViewFactory.LoadItemIcon(card.Items[0].Item, 1, true);
                }
                return;
            }

            _pending = null;
            _retryAt = 0;
            if (!_picture)
            {
                _picture = new GameObject("WeaponPreview").AddComponent<Image>();
                _picture.raycastTarget = false;
                _picture.preserveAspect = true;
                var rect = _picture.rectTransform;
                rect.SetParent(label.rectTransform.parent, false);
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1);
                rect.anchoredPosition = new Vector2(0, -78);
                rect.sizeDelta = new Vector2(340, 96);
            }

            _picture.sprite = sprite;
            Layout(label, true);
            _picture.enabled = true;
        }
        catch (Exception exception)
        {
            _pending = null;
            _retryAt = 0;
            if (!_warned)
            {
                _warned = true;
                LastShiftPlugin.LogSource.LogWarning($"Weapon preview unavailable. {exception.Message}");
            }
        }
    }
}
