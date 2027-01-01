using System.Runtime.CompilerServices;
using EFT;
using EFT.InventoryLogic;

[assembly: InternalsVisibleTo("LastShift.Fika")]

namespace LastShift;

// The optional Fika assembly supplies the network side of a solo run.
internal static class Coop
{
    internal static bool Requested;
    internal static IShiftClient Client;
    internal static bool Headless;
    internal static bool Hosting;
    internal static Player Target;
    internal static bool IsBot(Player player) => player.IsAI || Client?.IsRemoteBot(player) == true;
}

internal interface IShiftClient
{
    bool IsRemoteBot(Player player);
    bool Give(Player player, Item item, ItemAddress address);
    bool PickingUp(Item item);
    void StartWave(int wave, int level, bool overtime, bool hunted, bool executioner, bool shockwave);
    bool ReadWave();
    int Left { get; }
    void Purge();
    void Leave(string profileId, string exit);
}
