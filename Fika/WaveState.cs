using LastShift;

namespace LastShift.FikaSupport;

internal sealed class WaveState
{
    internal WaveOrder Current { get; private set; }
    internal bool Fighting { get; private set; }

    internal bool Accept(WaveOrder order)
    {
        if (order.Serial <= Current.Serial || order.Number < 0 || order.Level is < 0 or > Levels.Highest
            || (byte)order.Flags > 15) return false;
        if (order.Number > 0 && (Fighting || order.Number != Current.Number + 1 ||
            (Current.Number > 0 && order.Level != Current.Level))) return false;
        Current = order;
        Fighting = order.Number > 0;
        return true;
    }

    internal void Finished() => Fighting = false;
}
