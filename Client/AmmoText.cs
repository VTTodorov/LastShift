namespace LastShift;

/// <summary>How a card tells about ammo. Knows nothing about the game, so that it can be tested without it.</summary>
public static class AmmoText
{
    private const int PenetrationPerClass = 10;
    private const int BestClass = 6;

    public static string Describe(string name, int damage, int penetration, int pellets)
    {
        var armor = System.Math.Min(penetration / PenetrationPerClass, BestClass);
        return Strings.Format("<color=#E0C060>{0}</color>\n<b>{1}{2}</b> damage, <b>{3}</b> penetration\n",
                name, pellets > 1 ? $"{pellets} x " : "", damage, penetration)
            + (armor > 0 ? Strings.Format("Good up to armor class {0}", armor) : Strings.Get("Weak against armor"));
    }
}
