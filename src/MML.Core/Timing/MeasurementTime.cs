namespace MML.Core.Timing;

public readonly record struct MeasurementPoint(Guid TimebaseId, Guid SegmentId, long Ticks);

public enum TimestampOrder
{
    Earlier,
    SameTick,
    Later,
    Ambiguous,
    Incomparable
}

public static class MeasurementTime
{
    public static long IntervalMicroseconds(MeasurementPoint first, MeasurementPoint second, long frequencyHz)
    {
        if (!ShareSegment(first, second))
        {
            throw new ArgumentException("An interval requires the same timebase and segment.");
        }

        return ConvertTicks((Int128)second.Ticks - first.Ticks, frequencyHz, 1_000_000);
    }

    public static long ConvertTicks(Int128 ticks, long frequencyHz, long unitsPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequencyHz);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(unitsPerSecond);
        var numerator = checked(ticks * unitsPerSecond);
        var quotient = numerator / frequencyHz;
        var remainder = numerator % frequencyHz;
        var twiceRemainder = 2 * Int128.Abs(remainder);
        if (twiceRemainder > frequencyHz || (twiceRemainder == frequencyHz && quotient % 2 != 0))
        {
            quotient += numerator < 0 ? -1 : 1;
        }

        return checked((long)quotient);
    }

    public static TimestampOrder CompareTimestamps(MeasurementPoint left, MeasurementPoint right, bool sameThread)
    {
        if (!ShareSegment(left, right))
        {
            return TimestampOrder.Incomparable;
        }

        var difference = (Int128)left.Ticks - right.Ticks;
        if (!sameThread && Int128.Abs(difference) <= 1)
        {
            return TimestampOrder.Ambiguous;
        }

        return difference < 0 ? TimestampOrder.Earlier
            : difference > 0 ? TimestampOrder.Later
            : TimestampOrder.SameTick;
    }

    private static bool ShareSegment(MeasurementPoint first, MeasurementPoint second) =>
        first.TimebaseId != Guid.Empty && first.TimebaseId == second.TimebaseId &&
        first.SegmentId != Guid.Empty && first.SegmentId == second.SegmentId;
}
