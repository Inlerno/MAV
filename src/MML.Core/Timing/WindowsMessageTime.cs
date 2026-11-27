namespace MML.Core.Timing;

public static class WindowsMessageTime
{
    private const uint HalfCounterPeriod = 1u << 31;

    /// <summary>
    /// Advances an anchored timestamp on a continuous source. The caller supplies an
    /// independently established upper bound on elapsed milliseconds in the same epoch.
    /// </summary>
    public static ulong? TryAdvance(
        ulong previousMilliseconds, uint nextRawMilliseconds, uint maximumGapMilliseconds, bool continuous)
    {
        var delta = unchecked(nextRawMilliseconds - (uint)previousMilliseconds);
        if (!continuous || maximumGapMilliseconds >= HalfCounterPeriod || delta > maximumGapMilliseconds ||
            ulong.MaxValue - previousMilliseconds < delta)
        {
            return null;
        }

        return previousMilliseconds + delta;
    }
}
