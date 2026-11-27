namespace MML.Core.Timing;

public interface IMeasurementClock
{
    long GetTimestamp();
    long GetUtcFileTime();
}

public readonly record struct UtcProjection(long EarliestFileTime, long LatestFileTime);

public sealed record UtcAnchor
{
    public UtcAnchor(Guid timebaseId, long qpcBefore, long fileTimeUtc, long qpcAfter)
    {
        if (timebaseId == Guid.Empty || qpcBefore > qpcAfter || fileTimeUtc < 0)
        {
            throw new ArgumentException("Invalid UTC anchor.");
        }

        TimebaseId = timebaseId;
        QpcBefore = qpcBefore;
        FileTimeUtc = fileTimeUtc;
        QpcAfter = qpcAfter;
    }

    public Guid TimebaseId { get; }
    public long QpcBefore { get; }
    public long FileTimeUtc { get; }
    public long QpcAfter { get; }

    public static UtcAnchor Capture(Guid timebaseId, IMeasurementClock clock) =>
        new(timebaseId, clock.GetTimestamp(), clock.GetUtcFileTime(), clock.GetTimestamp());

    /// <summary>Projects only sampling uncertainty; system UTC error and drift are separate.</summary>
    public UtcProjection Project(long qpc, long frequencyHz)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequencyHz);
        return new UtcProjection(
            ProjectBoundary((Int128)qpc - QpcAfter, frequencyHz, roundUp: false),
            ProjectBoundary((Int128)qpc - QpcBefore, frequencyHz, roundUp: true));
    }

    public bool HasDiscontinuityTo(UtcAnchor next, long frequencyHz, long toleranceFileTimeTicks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(toleranceFileTimeTicks);
        if (next.TimebaseId != TimebaseId || next.QpcBefore < QpcAfter)
        {
            throw new ArgumentException("UTC anchors must share a timebase and be ordered.");
        }

        var earliest = Project(next.QpcBefore, frequencyHz).EarliestFileTime;
        var latest = Project(next.QpcAfter, frequencyHz).LatestFileTime;
        return (Int128)next.FileTimeUtc < (Int128)earliest - toleranceFileTimeTicks ||
            (Int128)next.FileTimeUtc > (Int128)latest + toleranceFileTimeTicks;
    }

    private long ProjectBoundary(Int128 ticks, long frequencyHz, bool roundUp)
    {
        const long fileTimeTicksPerSecond = 10_000_000;
        var numerator = ticks * fileTimeTicksPerSecond;
        var quotient = numerator / frequencyHz;
        var remainder = numerator % frequencyHz;
        if (roundUp && remainder > 0)
        {
            quotient++;
        }
        else if (!roundUp && remainder < 0)
        {
            quotient--;
        }

        return checked((long)(FileTimeUtc + quotient));
    }
}
