using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.InventoryLogic;

namespace LastShift;

/// <param name="Taken">What it does besides giving its items.</param>
/// <param name="Once">Whether it is not offered again once it was picked.</param>
/// <param name="Perk">The one it gives, if it is more than a number.</param>
/// <param name="Gun">If it is one. Then the card shows a picture of it.</param>
/// <param name="Sights">What the player chooses from next, each with the gun itself.</param>
internal sealed record Card(string Kind, string Tint, string Name, string Text, List<Grant> Items, Action Taken = null, bool Once = false, Perk? Perk = null, Gun Gun = null, Func<List<Card>> Sights = null);

/// <summary>The deck. Every offer has something to stay alive with, a gun, and something that changes how the run plays.</summary>
internal static class Cards
{
    private const double LuckyChance = 0.12;
    private const double CharmedChance = 0.4;
    private const string Green = "7CC47C";
    private const string Blue = "7CA8E0";
    private const string Orange = "E0A040";
    private const string Red = "E06060";

    // The first ones are what every run starts with. The cards begin with the second ones.
    private static readonly (int Tier, string Name, string Id)[] Armor =
    {
        (0, "PACA soft armor", "5648a7494bdc2d9d488b4583"),
        (1, "Trooper armor", "5c0e655586f774045612eeb2"),
        (2, "Korund armor", "5f5f41476bdad616ad46d631"),
        (3, "Hexgrid armor", "5fd4c474dd870108a754b241")
    };

    private static readonly (int Tier, string Name, string Id)[] Helmets =
    {
        (0, "SSh-68 helmet", "5c06c6a80db834001b735491"),
        (1, "ULACH helmet", "5b40e1525acfc4771e1c6611"),
        (2, "Altyn helmet", "5aa7e276e5b5b000171d0647")
    };

    // The first ones in the list of curses.
    private const int MildCurses = 5;
    private static readonly HashSet<string> Used = new();
    private static readonly List<Card> Taken = new();
    private static readonly Random Random = new();

    /// <summary>The perks of this run, for the screen.</summary>
    public static string Collection => string.Join("\n", Taken.Select(card => card.Name));

    /// <summary>The same with what they do, for the inventory.</summary>
    public static string Details => PerkText.List(Taken.ConvertAll(card => new OwnedPerk(card.Name, card.Text, card.Kind == "CURSE", card.Perk == null ? "" : Perks.State(card.Perk.Value))));

    public static void Reset()
    {
        Used.Clear();
        Taken.Clear();
    }

    public static void Remember(Card card)
    {
        if (card.Once)
        {
            Used.Add(card.Name);
        }

        if (card.Items.Count == 0 && card.Kind is not ("SUPPLIES" or "MYSTERY"))
        {
            Taken.Add(card);
        }
    }

    public static List<Grant> StartingGear()
    {
        return new()
        {
            Gear.Worn("5648a69d4bdc2ded0b8b457b", EquipmentSlot.TacticalVest),
            Gear.Worn("56e335e4d2720b6c058b456d", EquipmentSlot.Backpack),
            Gear.Worn(Armor[0].Id, EquipmentSlot.ArmorVest),
            Gear.Worn(Helmets[0].Id, EquipmentSlot.Headwear)
        };
    }

    /// <summary>Two primaries, then two secondaries. The player takes one of each.</summary>
    public static List<Card> FirstGuns()
    {
        var guns = new[] { false, true }.SelectMany(secondary => GunRoles.At(0, secondary).OrderBy(_ => Random.Next()).Take(2)).ToList();

        // One of them is an unlocked one, or they would hardly ever come up.
        var unlocked = Career.OpenGuns();
        if (unlocked.Count > 0)
        {
            var name = unlocked[Random.Next(unlocked.Count)];
            var gun = GunList.All.First(gun => gun.Name == name);
            guns[GunRoles.IsSecondary(gun) ? 3 : 1] = gun;
        }

        return guns.ConvertAll(gun => GunCard(Role(gun), Blue, gun, false));
    }

    /// <summary>One that can be survived with the first gun.</summary>
    public static Card StartingCurse()
    {
        var card = Curses()[Random.Next(MildCurses)];
        card.Taken();
        Remember(card);
        return card;
    }

    public static List<Card> Offer(int wave)
    {
        var cards = new List<Card>
        {
            Pick(Random.Next(2) == 0 ? Supplies(wave) : Survival()),
            NextGun(wave, false),
            NextGun(wave, true),
            Pick(Wild())
        };
        if (Career.Has(Rule.FewerCards))
        {
            cards.RemoveAt(Random.Next(cards.Count));
        }

        return cards;
    }

    /// <summary>Also says how far the guns are, from 0 to 6.</summary>
    public static int StepAfter(int wave)
    {
        return wave switch { 0 => 0, 1 => 1, <= 3 => 2, <= 5 => 3, <= 7 => 4, <= 9 => 5, _ => 6 };
    }

    private static Card Pick(List<Card> cards)
    {
        var free = cards.Where(card => !Used.Contains(card.Name) && !Career.IsLocked(card.Name)).ToList();
        return free[Random.Next(free.Count)];
    }

    private static Card NextGun(int wave, bool secondary)
    {
        var step = StepAfter(wave);
        var lucky = step < 6 && Random.NextDouble() < (Perks.Has(Perk.LuckyCharm) ? CharmedChance : LuckyChance);
        var guns = GunRoles.At(lucky ? step + 1 : step, secondary);
        var free = guns.Where(gun => !Used.Contains(gun.Name)).ToList();
        var gun = (free.Count > 0 ? free : guns)[Random.Next(free.Count > 0 ? free.Count : guns.Count)];
        return GunCard(lucky ? $"LUCKY FIND  -  {Role(gun)}" : Role(gun), lucky ? Orange : Blue, gun, true);
    }

    private static string Role(Gun gun)
    {
        return GunRoles.IsSecondary(gun) ? "SECONDARY" : "PRIMARY";
    }

    private static List<Card> Supplies(int wave)
    {
        const string kind = "SUPPLIES";
        var tier = Math.Min(1 + (wave - 1) / 3, 3);
        var cards = new List<Card>
        {
            new(kind, Green, "Tourniquet stash", "Two more tourniquets in every refill.", new(), () => Heals.AddTourniquets(2)),
            new(kind, Green, "Pocketful of grenades", "Four F-1 grenades.",
                Enumerable.Range(0, 4).Select(_ => Gear.Stored("5710c24ad2720bc3458b45a3")).ToList())
        };
        if (Heals.CanSkipAhead)
        {
            cards.Add(new(kind, Green, "Medic's bag", "Your heals are two waves better from now on.", new(), () => Heals.SkipAhead(2)));
        }

        var armor = Armor.Last(item => item.Tier <= tier);
        cards.Add(new(kind, Green, armor.Name, "Replaces the armor you wear.", new() { Gear.Worn(armor.Id, EquipmentSlot.ArmorVest) }, null, true));
        var helmet = Helmets.Last(item => item.Tier <= tier);
        cards.Add(new(kind, Green, helmet.Name, "Replaces the helmet you wear.", new() { Gear.Worn(helmet.Id, EquipmentSlot.Headwear) }, null, true));
        return cards;
    }

    private static List<Card> Survival()
    {
        return new()
        {
            Stacking("Thick skin", "You take 20% less damage.", () => Perks.Toughen(0.8f)),
            Lasting("Second wind", "You never run out of stamina.", Perk.SecondWind),
            Lasting("Vampire", "Every kill heals you.", Perk.Vampire),
            Lasting("Regeneration", "You heal by yourself after 5 seconds without being hurt.", Perk.Regeneration),
            Lasting("Iron blood", "Bleeds and fractures go away by themselves.", Perk.IronBlood),
            Lasting("Guardian angel", "Once per wave, falling below a third of your health gives half of it back.", Perk.Guardian),
            Lasting("Hardened", "Every kill makes you 2% tougher, up to 40%.", Perk.Hardened),
            Lasting("Armorer", "Your armor is repaired after every wave.", Perk.Armorer),
            Lasting("Bandolier", "Two more spare magazines, or twice the loose rounds, in every refill.", Perk.Bandolier),
            Lasting("Scrounger", "Enemies drop ammo and heals twice as often.", Perk.Scrounger),
            Lasting("Grenadier", "Two F-1 grenades after every wave.", Perk.Grenadier),
            Lasting("Second life", "The first time you go down, you get up again with full health.", Perk.SecondLife),
            Lasting("Lucky charm", "Lucky finds, which are better guns, come up three times as often.", Perk.LuckyCharm)
        };
    }

    private static List<Card> Wild()
    {
        var cards = Powers();
        cards.AddRange(Curses());
        cards.Add(new("MYSTERY", Orange, "Mystery box", "Two random perks. You find out which.", new(), OpenMysteryBox));
        return cards;
    }

    private static List<Card> Powers()
    {
        var cards = new List<Card>
        {
            Stacking("Hollow points", "Your shots do 25% more damage.", () => Perks.Damage *= 1.25f),
            Stacking("Tungsten core", "Your bullets go through armor 40% better.", () => Perks.Penetration *= 1.4f),
            Once("Steady hands", "70% less recoil.", () => Perks.Recoil *= 0.3f),
            Lasting("Explosive rounds", "Every 5th bullet blows up on whoever you hit.", Perk.Explosive),
            Lasting("Growing magazine", "The magazine in your gun refills itself, even while you shoot.", Perk.GrowingMagazine),
            Lasting("Berserker", "The more hurt you are, the harder you hit, up to double.", Perk.Berserker),
            Lasting("Not a scratch", "40% more damage while your health is above 90%.", Perk.Untouched),
            Lasting("Last words", "The last three rounds in the gun do double damage.", Perk.LastRounds),
            Lasting("First strike", "The first shot after 3 quiet seconds does 150% more damage.", Perk.FirstStrike),
            Lasting("Adrenaline", "Every kill gives 15% more damage for 8 seconds, up to 75%.", Perk.Adrenaline),
            Lasting("Low profile", "35% more damage while you crouch or lie down.", Perk.LowProfile),
            Lasting("Rooted", "30% more damage while you stand still.", Perk.Rooted),
            Lasting("Run and gun", "45% more damage while you move.", Perk.RunAndGun),
            Lasting("Lucky shot", "One shot in eight does four times the damage.", Perk.LuckyShot),
            Lasting("One at a time", "50% more damage with single shots.", Perk.Precision),
            Lasting("Hot start", "Double damage in the first 20 seconds of a wave.", Perk.HotStart),
            Lasting("Closing time", "Double damage once two or fewer enemies are left.", Perk.ClosingTime),
            Lasting("Close quarters", "60% more damage while an enemy is within 8 metres.", Perk.CloseQuarters),
            Lasting("Marksman", "70% more damage while nobody is within 30 metres.", Perk.Marksman),
            Lasting("Snowball", "8% more damage for every wave you cleared.", Perk.Snowball),
            Lasting("Scavenger", "Every kill puts 10 rounds in your magazine.", Perk.Scavenger),
            Lasting("Headhunter", "A headshot kill fills your magazine and heals you.", Perk.Headhunter),
            Lasting("Shockwave", "Whoever dies hurts the enemies within 8 metres.", Perk.Shockwave),
            Lasting("Executioner", "Enemies below a quarter of their health drop dead.", Perk.Executioner),
            Lasting("Reaper", "Every kill adds 2% damage, up to 50%.", Perk.Reaper)
        };
        if (Perks.AutoSearFits())
        {
            cards.Add(Lasting("Auto sear", "Your semi-auto rifles and SMGs can fire full auto.", Perk.AutoSear));
        }

        return cards;
    }

    private static List<Card> Curses()
    {
        const string kind = "CURSE";
        return new()
        {
            new(kind, Red, "Glass cannon", "Double damage, but you take 50% more as well.", new(), () =>
            {
                Perks.Damage *= 2;
                Perks.Toughen(1.5f);
            }, true),
            new(kind, Red, "Juggernaut", "You take 40% less damage, but do 20% less.", new(), () =>
            {
                Perks.Damage *= 0.8f;
                Perks.Toughen(0.6f);
            }, true),
            new(kind, Red, "Heavy hitter", "60% more damage, but your gun kicks twice as hard.", new(), () =>
            {
                Perks.Damage *= 1.6f;
                Perks.Recoil *= 2;
            }, true),
            new(kind, Red, "Overtime", "Two more enemies in every wave, and 50% more points.", new(), () =>
            {
                Perks.Add(Perk.Overtime);
                Scoring.Multiply(1.5);
            }, true),
            new(kind, Red, "High stakes", "Double points, but you take 40% more damage.", new(), () =>
            {
                Perks.Toughen(1.4f);
                Scoring.Multiply(2);
            }, true),
            new(kind, Red, "Hunted", "Tagilla joins every wave, and you get 50% more points.", new(), () =>
            {
                Perks.Add(Perk.Hunted);
                Scoring.Multiply(1.5);
            }, true),
            new(kind, Red, "All in", "Triple damage, but you take twice as much as well.", new(), () =>
            {
                Perks.Damage *= 3;
                Perks.Toughen(2);
            }, true)
        };
    }

    private static void OpenMysteryBox()
    {
        for (var i = 0; i < 2; i++)
        {
            var card = Pick(Powers().Concat(Survival()).ToList());
            card.Taken();
            Remember(card);
            Scoring.Say($"Mystery box: {card.Name}");
            LastShiftPlugin.Detail($"Mystery box: {card.Name}.");
        }
    }

    private static Card Lasting(string name, string text, Perk perk)
    {
        return new("PERK", Orange, name, text, new(), () => Perks.Add(perk), true, perk);
    }

    private static Card Once(string name, string text, Action taken)
    {
        return new("PERK", Orange, name, text, new(), taken, true);
    }

    private static Card Stacking(string name, string text, Action taken)
    {
        return new("PERK", Orange, name, text, new(), taken);
    }

    private static Card GunCard(string kind, string tint, Gun gun, bool replaces)
    {
        var choices = Sights.ChoicesFor(gun);
        var items = Gear.Armed(gun, choices.Count == 1 ? choices[0] : null);
        var weapon = items[0].Item.Cast<Weapon>();
        var text = $"{Gear.Describe(weapon, gun)}\n{GunText.Attachments(weapon, choices.Count > 1)}"
            + (replaces ? $"\n<color=#9A9A9A>Replaces only your {Role(gun).ToLowerInvariant()}</color>" : "");
        return new(kind, tint, gun.Name, text, items, null, true, null, gun, choices.Count > 1 ? () => choices.ConvertAll(choice => SightCard(gun, choice)) : null);
    }

    private static Card SightCard(Gun gun, SightOption choice)
    {
        var items = Gear.Armed(gun, choice);
        if (choice == null)
        {
            return new("AS IT COMES", Green, "Iron sights", "Nothing in the way.", items, null, false, null, gun);
        }

        var sight = Gear.Create(choice.Sight).ShortName.Localized();
        var text = $"{choice.Zoom}\n{(choice.Short ? "Quick to aim. Best indoors and up close." : "Magnified. Best down the long halls.")}";
        return new(choice.Short ? "SHORT RANGE" : "MEDIUM RANGE", choice.Short ? Green : Orange, sight, text, items, null, false, null, gun);
    }
}
