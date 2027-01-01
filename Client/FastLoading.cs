using System;
using Comfort.Common;
using Diz.Jobs;

namespace LastShift;

/// <summary>
/// In a raid the game only loads models in the first 4 milliseconds of a frame, and the next enemies wait behind the guns.
/// So while nobody is fighting, it gets more of every frame.
/// </summary>
/// <remarks>
/// Not with the game's own SetForceMode. Then waiting for the next frame does not wait at all, and a loop that waits
/// for something else freezes the game for good.
/// </remarks>
internal static class FastLoading
{
    private const int Milliseconds = 20;

    private static bool _isOn;
    private static long _usualTicks;

    public static void Set(bool on)
    {
        if (on == _isOn || !Singleton<JobScheduler>.Instantiated)
        {
            return;
        }

        _isOn = on;
        var scheduler = Singleton<JobScheduler>.Instance;
        if (on)
        {
            _usualTicks = scheduler.FrameTicks;
            scheduler.FrameTicks = Math.Max(_usualTicks, Milliseconds * TimeSpan.TicksPerMillisecond);
        }
        else
        {
            scheduler.FrameTicks = _usualTicks;
        }
    }
}
