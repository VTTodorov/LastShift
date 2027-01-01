using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LastShift;

/// <summary>Everything the mod writes on the screen.</summary>
internal static class Hud
{
    private const string RootName = "LastShiftHud";
    private static readonly Color CardColor = new(0.04f, 0.04f, 0.04f, 0.94f);
    private static readonly Color HeldColor = new(0.35f, 0.28f, 0.05f, 0.97f);

    private static GameObject _root;
    private static TextMeshProUGUI _title;
    private static TextMeshProUGUI _subtitle;
    private static TextMeshProUGUI _score;
    private static TextMeshProUGUI _perks;
    private static Image _shade;
    private static readonly Color BackColor = new(0, 0, 0, 0.6f);
    private const int MostCards = 4;
    private const float CardPadding = 18;
    private const float CardsTop = 244;

    // What the lists at the edges need.
    private const float EdgeWidth = 285;
    private const float ListWidth = 262;
    private const float NarrowListWidth = 235;
    private const float PictureHeight = 110;

    private sealed record Layout(Vector2 Size, float Gap, float LargestText);

    private static readonly Layout Wide = new(new(420, 290), 24, 20);
    private static readonly Layout Tall = new(new(330, 440), 12, 16);

    private sealed record CardView(Image Back, TextMeshProUGUI Kind, TextMeshProUGUI Name, TextMeshProUGUI Text, TextMeshProUGUI Key, Image Picture);

    private static Layout _layout;

    private static readonly List<CardView> Cards = new();
    private static Image _titleBack;
    private static Image _scoreBack;
    private static Image _perksBack;
    private static TextMeshProUGUI _warning;
    private static Image _warningBack;
    private static TextMeshProUGUI _killer;
    private static Image _killerBack;
    private static readonly List<TextMeshProUGUI> Marks = new();

    public static void ShowTitle(string title, string subtitle)
    {
        Build();
        _root.SetActive(true);
        _title.text = title;
        _subtitle.text = subtitle;
        var width = Mathf.Max(Width(_title), Width(_subtitle));
        _titleBack.enabled = title.Length > 0;
        _titleBack.rectTransform.sizeDelta = new Vector2(width + 50, subtitle.Length == 0 ? 72 : 79 + _subtitle.preferredHeight);
    }

    public static void ShowScore(string text)
    {
        Build();
        _score.text = text;
        _score.enabled = true;
        FitBack(_scoreBack, _score);
    }

    public static void HideScore()
    {
        if (_root != null)
        {
            _score.enabled = false;
            _scoreBack.enabled = false;
        }
    }

    /// <summary>Nothing to say hides it.</summary>
    public static void ShowWarning(string text)
    {
        if (_root == null && text.Length == 0)
        {
            return;
        }

        Build();
        _warning.text = text;
        _warning.enabled = text.Length > 0;
        FitBack(_warningBack, _warning);
    }

    /// <summary>Below the cards. Nothing to say hides it.</summary>
    public static void ShowKiller(string text)
    {
        Build();
        _killer.text = text;
        _killer.enabled = text.Length > 0;
        FitBack(_killerBack, _killer);
    }

    /// <summary>Next to the cards, and gone with them.</summary>
    public static void ShowList(string text)
    {
        Build();
        _perks.text = text;
        _perks.enabled = true;
        FitBack(_perksBack, _perks);
    }

    /// <summary>Darkens the game behind the text.</summary>
    public static void Dim(bool on)
    {
        Build();
        _shade.enabled = on;
    }

    public static void ShowCards(IReadOnlyList<Card> cards, int held, float progress)
    {
        Build();
        var layout = cards.Count == MostCards || cards.Any(card => card?.Gun != null) ? Tall : Wide;
        Arrange(layout);

        // On a narrow screen they would cover what is at the edges.
        var total = cards.Count * (layout.Size.x + layout.Gap);
        var scale = layout == Wide ? 1 : Mathf.Clamp((_root.GetComponent<RectTransform>().rect.width - 2 * EdgeWidth) / total, 0.7f, 1);
        for (var i = 0; i < Cards.Count; i++)
        {
            var view = Cards[i];
            var card = i < cards.Count ? cards[i] : null;
            view.Back.gameObject.SetActive(card != null);
            if (card != null)
            {
                view.Back.rectTransform.anchoredPosition = new Vector2((i - (cards.Count - 1) / 2f) * (layout.Size.x + layout.Gap) * scale, -CardsTop);
                view.Back.rectTransform.localScale = new Vector3(scale, scale, 1);
                view.Back.color = i == held ? Color.Lerp(CardColor, HeldColor, 0.3f + progress * 0.7f) : CardColor;
                view.Kind.text = $"<color=#{card.Tint}>{card.Kind}</color>";
                view.Name.text = card.Name;
                view.Text.text = card.Text;
                view.Key.text = $"Hold <b>{i + 1}</b>";
                var picture = card.Gun == null ? null : Pictures.Of(card.Items[0].Item);
                view.Picture.enabled = picture != null;
                view.Picture.sprite = picture;
                Place(view.Text, layout, card.Gun == null ? 82 : 90 + PictureHeight, 50);
            }
        }
    }

    public static void HideCards()
    {
        if (_perks != null)
        {
            _perks.enabled = false;
            _perksBack.enabled = false;
        }

        foreach (var view in Cards)
        {
            if (view.Back != null)
            {
                view.Back.gameObject.SetActive(false);
            }
        }
    }

    public static void ShowMarks(IReadOnlyList<(Vector2 Place, string Text)> marks)
    {
        Build();
        while (Marks.Count < marks.Count)
        {
            var mark = Label(_root.transform, new Vector2(0, 0), new Vector2(120, 30), 16);
            mark.color = new Color(1, 0.3f, 0.3f);
            Marks.Add(mark);
        }

        for (var i = 0; i < Marks.Count; i++)
        {
            Marks[i].enabled = i < marks.Count;
            if (i < marks.Count)
            {
                Marks[i].rectTransform.anchorMin = Marks[i].rectTransform.anchorMax = marks[i].Place;
                Marks[i].text = marks[i].Text;
            }
        }
    }

    public static void HideAll()
    {
        if (_root != null && _root.activeSelf)
        {
            HideCards();
            _score.enabled = false;
            _scoreBack.enabled = false;
            _shade.enabled = false;
            _killer.enabled = false;
            _killerBack.enabled = false;
            foreach (var mark in Marks)
            {
                mark.enabled = false;
            }

            _root.SetActive(false);
        }
    }

    private static void Build()
    {
        if (_root != null)
        {
            return;
        }

        // A live update leaves the previous version's behind.
        var old = GameObject.Find(RootName);
        if (old != null)
        {
            Object.Destroy(old);
        }

        Cards.Clear();
        Marks.Clear();
        _root = new GameObject(RootName);
        Object.DontDestroyOnLoad(_root);
        var canvas = _root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 210;
        var scaler = _root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 1;
        _shade = new GameObject("Shade").AddComponent<Image>();
        _shade.rectTransform.SetParent(_root.transform, false);
        _shade.rectTransform.anchorMin = Vector2.zero;
        _shade.rectTransform.anchorMax = Vector2.one;
        _shade.rectTransform.sizeDelta = Vector2.zero;
        _shade.color = new Color(0, 0, 0, 0.85f);
        _shade.raycastTarget = false;
        _shade.enabled = false;
        _titleBack = Back(new Vector2(0.5f, 0.9f), new Vector2(0.5f, 1), new Vector2(0, 38));
        _scoreBack = Back(new Vector2(1, 0.8f), new Vector2(1, 1), new Vector2(-18, 10));
        _perksBack = Back(new Vector2(0, 0.8f), new Vector2(0, 1), new Vector2(18, 10));
        _warningBack = Back(new Vector2(0.5f, 0.74f), new Vector2(0.5f, 0.5f), Vector2.zero);
        _warning = Label(_root.transform, new Vector2(0.5f, 0.74f), new Vector2(1000, 90), 26);
        _killerBack = Back(new Vector2(0.5f, 0.41f), new Vector2(0.5f, 0.5f), Vector2.zero);
        _killer = Label(_root.transform, new Vector2(0.5f, 0.41f), new Vector2(1000, 160), 21);
        _title = Label(_root.transform, new Vector2(0.5f, 0.9f), new Vector2(1400, 60), 38);
        _subtitle = Label(_root.transform, new Vector2(0.5f, 0.855f), new Vector2(1400, 40), 21);
        _subtitle.alignment = TextAlignmentOptions.Top;
        _score = Label(_root.transform, new Vector2(1, 0.8f), new Vector2(420, 260), 18);
        _score.rectTransform.pivot = new Vector2(1, 1);
        _score.rectTransform.anchoredPosition = new Vector2(-30, 0);
        _score.alignment = TextAlignmentOptions.TopRight;
        _score.enabled = false;
        _perks = Label(_root.transform, new Vector2(0, 0.8f), new Vector2(262, 700), 17);
        _perks.rectTransform.pivot = new Vector2(0, 1);
        _perks.rectTransform.anchoredPosition = new Vector2(30, 0);
        _perks.alignment = TextAlignmentOptions.TopLeft;
        _perks.enableWordWrapping = true;
        _perks.enabled = false;
        _layout = null;
        for (var i = 0; i < MostCards; i++)
        {
            var back = new GameObject("Card").AddComponent<Image>();
            back.rectTransform.SetParent(_root.transform, false);
            back.rectTransform.anchorMin = back.rectTransform.anchorMax = new Vector2(0.5f, 1);
            back.rectTransform.pivot = new Vector2(0.5f, 1);
            back.raycastTarget = false;
            var picture = new GameObject("Picture").AddComponent<Image>();
            picture.rectTransform.SetParent(back.transform, false);
            picture.rectTransform.anchorMin = picture.rectTransform.anchorMax = picture.rectTransform.pivot = new Vector2(0.5f, 1);
            picture.rectTransform.anchoredPosition = new Vector2(0, -82);
            picture.preserveAspect = true;
            picture.raycastTarget = false;
            picture.enabled = false;
            Cards.Add(new(back, Row(back, 16, 16), Row(back, 18, 28, FontStyles.Bold), Row(back, 12, 20), Row(back, 18, 18), picture));
            back.gameObject.SetActive(false);
        }
    }

    /// <summary>One part of a card. Its text gets smaller if there is too much of it.</summary>
    private static TextMeshProUGUI Row(Image card, float smallest, float largest, FontStyles style = FontStyles.Normal)
    {
        var row = Label(card.transform, new Vector2(0.5f, 1), Vector2.zero, largest);
        row.rectTransform.pivot = new Vector2(0.5f, 1);
        row.fontStyle = style;
        row.enableWordWrapping = true;
        row.fontSizeMin = smallest;
        row.fontSizeMax = largest;
        row.enableAutoSizing = smallest < largest;
        return row;
    }

    private static void Arrange(Layout layout)
    {
        if (_layout == layout)
        {
            return;
        }

        _layout = layout;
        _perks.rectTransform.sizeDelta = new Vector2(layout == Tall ? NarrowListWidth : ListWidth, _perks.rectTransform.sizeDelta.y);
        foreach (var view in Cards)
        {
            view.Back.rectTransform.sizeDelta = layout.Size;
            view.Picture.rectTransform.sizeDelta = new Vector2(layout.Size.x - 2 * CardPadding, PictureHeight);
            view.Text.fontSizeMax = layout.LargestText;
            Place(view.Kind, layout, 12, layout.Size.y - 34);
            Place(view.Name, layout, 36, layout.Size.y - 74);
            Place(view.Key, layout, layout.Size.y - 38, 12);
        }
    }

    /// <param name="bottom">How much stays free below it.</param>
    private static void Place(TextMeshProUGUI row, Layout layout, float top, float bottom)
    {
        row.rectTransform.sizeDelta = new Vector2(layout.Size.x - 2 * CardPadding, layout.Size.y - top - bottom);
        row.rectTransform.anchoredPosition = new Vector2(0, -top);
    }

    /// <summary>Something dark behind a text, or it cannot be read in front of a bright wall.</summary>
    private static Image Back(Vector2 anchor, Vector2 pivot, Vector2 place)
    {
        var back = new GameObject("Back").AddComponent<Image>();
        back.rectTransform.SetParent(_root.transform, false);
        back.rectTransform.anchorMin = back.rectTransform.anchorMax = anchor;
        back.rectTransform.pivot = pivot;
        back.rectTransform.anchoredPosition = place;
        back.color = BackColor;
        back.raycastTarget = false;
        back.enabled = false;
        return back;
    }

    private static void FitBack(Image back, TextMeshProUGUI label)
    {
        back.enabled = label.text.Length > 0;
        back.rectTransform.sizeDelta = new Vector2(Width(label) + 24, label.preferredHeight + 20);
    }

    private static float Width(TextMeshProUGUI label)
    {
        return Mathf.Min(label.preferredWidth, label.rectTransform.sizeDelta.x);
    }

    private static TextMeshProUGUI Label(Transform parent, Vector2 anchor, Vector2 size, float fontSize)
    {
        var label = new GameObject("Label").AddComponent<TextMeshProUGUI>();
        label.rectTransform.SetParent(parent, false);
        label.rectTransform.anchorMin = label.rectTransform.anchorMax = anchor;
        label.rectTransform.sizeDelta = size;
        label.rectTransform.anchoredPosition = Vector2.zero;
        label.alignment = TextAlignmentOptions.Center;
        label.fontSize = fontSize;
        label.raycastTarget = false;
        return label;
    }
}
