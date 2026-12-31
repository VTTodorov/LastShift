using System;
using System.Globalization;

namespace LastShiftServer;

internal static class PaymentText
{
    private static readonly (string English, string Russian)[] Praise =
    [
        ("You walked out of there on your own feet. Good work. Here is your full pay.",
            "Своими ногами с Завода вышел! Хорошая работа. Держи всю сумму."),
        ("The plant is quiet and you are alive. That is worth full pay.",
            "На Заводе тихо, а ты живой. За такую работу плачу сполна."),
        ("Not many come back from that shift. You did. Full pay, as agreed.",
            "Мало кто с такой смены возвращается. А ты, гляжу, вернулся. Держи всю сумму, как договаривались."),
    ];

    private static readonly (string English, string Russian)[] Comfort =
    [
        ("They carried you out, but you made them pay for it. Here is half, for your trouble.",
            "Тебя-то оттуда на руках вынесли, но и ты им здорово задал. Держи половину за труды."),
        ("Not your best shift. Half pay, and try to stay on your feet next time.",
            "Не задалась у тебя смена, боец. Держи половину. В следующий раз постарайся на ногах устоять."),
        ("You went down fighting. Half pay is what I give for that.",
            "Ты до последнего отстреливался, это я ценю. Половину заработал."),
    ];

    public static string Message(string language, bool survived, int points, int waves, int kills, int pay)
    {
        var words = survived ? Praise : Comfort;
        var line = words[Random.Shared.Next(words.Length)];
        if (language == "ru")
        {
            static string Amount(int value) => value.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ');
            return $"{line.Russian}\n\nLast Shift\nОчки: {Amount(points)}\nПройдено волн: {waves}\nУбийств: {kills}\nВыплата: {Amount(pay)} руб.";
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"{line.English}\n\nLast Shift: {points:N0} points, {waves} wave{(waves == 1 ? "" : "s")} cleared, {kills} kill{(kills == 1 ? "" : "s")}. {pay:N0} roubles.");
    }
}
