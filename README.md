# Last Shift

Wave after wave on Factory, roguelike style. Start with a PACA vest and an old steel helmet, pick two guns, and choose a card after every wave. Your own gear is never at risk.

A mod for SPT 5.0.1. It has a client part and a server part, both in the same zip, and needs no other mods.

## What it does

- Adds **Last Shift** to the map select screen, next to Factory.
- Sends waves of scavs, PMCs and raiders after you, with a boss wave every fifth wave.
- Offers four cards after each wave: supplies or a survival perk, a new primary, a new secondary, and a damage perk, a curse or a mystery box.
- Shows what is on a gun before you pick it, and lets you choose its sight on most of them.
- Has 141 guns, 39 perks and 7 curses, so runs turn out different.
- Can be won: clear wave 10, then go home, go on without end, or start the next level.
- Has 8 levels, each with one more rule that makes it harder.
- Has 10 goals that unlock new cards and first guns.
- Keeps score, with your ten best runs saved.
- Lets you restart on the spot when you go down, without loading the map again.
- Pays you in roubles for every run.

## Your character is safe

You go in without your own gear, and the server throws the result of the raid away. You don't lose or gain items, experience or health in a run. The only thing you keep is the pay.

## Installation

1. Close the game and the SPT server.
2. Download the zip.
3. Extract it into your SPT folder, the one with `EscapeFromTarkov.exe`.
4. Start SPT.

You need both parts:

- `BepInEx/plugins/VTTodorov-LastShift`
- `SPT_Runtime/user/mods/VTTodorov-LastShift`

To remove the mod, delete both folders. Your best scores and your progress are in `BepInEx/config`, in `LastShift.scores.json` and `LastShift.progress.json`.

## How to play

1. Choose your PMC, then **Last Shift** on the map select screen, and start the raid.
2. Pick a primary and a secondary. Hold **1**, **2**, **3** or **4** for half a second to take a card.
3. Survive the wave. The next one comes 10 seconds after you pick a card.
4. After a boss wave you can hold **0** to leave alive, or pick a card and go on.
5. Clear wave 10 to win. Then hold **1** to keep going, **2** to start the next level right there, or **3** to go home.

If you don't pick a card within 45 seconds, you get a random one. After a boss wave there is no time limit.

Your heals are refilled and improved after every wave, and they are always on the quick keys: **4** for health, **5** for heavy bleeds and **6** for the rest, such as a splint or Propital.

When you go down, hold **1** to restart or **2** to give up. Once you have won, **3** lets you change the level.

## Levels

Winning opens the next level. You choose the level before a run, and every level keeps the rules of those before it. Each one adds 10% to your points.

| Level | What it adds |
| --- | --- |
| 1 | Your heals are two waves behind |
| 2 | One more enemy in every wave |
| 3 | Two raiders come with every boss wave |
| 4 | You take 15% more damage |
| 5 | Enemies drop half as much |
| 6 | Three cards to pick from, not four |
| 7 | You start with a random curse |
| 8 | One more boss in every boss wave |

## Goals

| Goal | What it unlocks |
| --- | --- |
| Clear wave 3 | Mossberg 590A1 as a first gun |
| Get 4 kills in a row, each within 6 seconds | Lucky charm card |
| Get 10 headshots in one run | Reaper card |
| Kill a boss | SKS as a first gun |
| Kill 100 enemies in all your runs | Second life card |
| Clear 3 waves in one run without being hurt | Saiga-9 as a first gun |
| Get 3 kills from 40 m or more in one run | Hunted card |
| Kill a boss with a pistol in your hands | Desert Eagle .50 as a first gun |
| Win a shift | All in card |
| Win at level 3 or higher | PPSh-41 as a first gun |

Goals count even if you go down. They give you more to choose from, not a stronger start for free.

## Score and pay

You get points for kills, headshots, long shots, kills in a row, cleared waves and time survived. Clearing a wave without being hurt gives a bonus, and leaving alive adds 25%.

| How the run ends | Pay |
| --- | --- |
| You leave alive | 10 roubles per point |
| You go down, then restart or give up | 5 roubles per point |

The money comes in a message from the Shift Foreman, apart from your quest rewards. You have 30 days to collect it.

## Good to know

- Enemies can't be looted during a run, and there is no loot on the map. Some enemies drop ammo or heals instead.
- You carry one primary and one secondary. A new gun only replaces the one of its kind. Pistols and the smallest submachine guns are secondaries.
- After you pick a gun, you can choose its sight: a red dot for short range or a scope for medium range. Some old guns only have their iron sights.
- While cards are on the screen, **1** to **4** only pick cards. They don't change your gun or heal you.
- Ammo packs are for the gun in your hands.
- Magazines fill and empty instantly during a run.
- Every wave starts with full health: destroyed limbs, bleeds and fractures are healed too.
- You don't get hungry or thirsty.
- The two outside areas, the south yard and the loading area at Gate_o, are closed.
- Your inventory lists the perks you have and what they do.
- Bodies, their guns, blood and bullet holes disappear when the next wave starts, which keeps long runs smooth. This includes the blood and gore from Atsuko's Dynamic Brutal Blood & Gore.
- The end screen says who or what killed you.
- An enemy that gets stuck for 30 seconds is moved to another spot near you.
- If you see no enemy for a minute, all of them are marked through the walls until you see one.
- Camping hurts. After 25 seconds around the same spot you get a warning, and 10 seconds later you start losing health, more and more until you get 7 meters away. A floor up or down counts too.
- A raid lasts up to 4 hours, so there is time for many runs.
- Closing the game in the middle of a run pays nothing.
- Normal Factory raids stay as they are.
- Made for single player. It does not work with Fika.
- Mods that change enemy spawns on Factory may get in the way.

## Reporting a problem

Set `Detailed = true` in `BepInEx/config/com.vttodorov.lastshift.cfg`, play until it happens again, and include `BepInEx/LogOutput.log` in your report.

## Building from source

You need the .NET 10 SDK and an SPT 5.0.1 installation that has been started at least once, because the first start creates `BepInEx/interop`.

```
dotnet msbuild LastShift.proj -p:SPTPath="C:\SPT"
```

This writes the zip to `release/`. To test the rules for score and perks:

```
dotnet run --project test/Rules.csproj -- .
```

## Support

If you enjoy the mod, you can [support me with a donation](https://www.paypal.com/ncp/payment/BB5QCS8KAENM8). It is completely optional, and everyone gets the same mod either way.

## License

[MIT](LICENSE)
