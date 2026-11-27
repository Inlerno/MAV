using MML.Core.Timing;
using Xunit;

namespace MML.Foundation.Tests;

public sealed class TimingTests
{
    private static readonly Guid Timebase = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Segment = Guid.Parse("00000000-0000-0000-0000-000000000002");

    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 2)]
    [InlineData(5, 2)]
    [InlineData(-1, 0)]
    [InlineData(-3, -2)]
    [InlineData(-5, -2)]
    public void RoundsHalfToEvenAfterSubtracting(long difference, long expected)
    {
        var start = new MeasurementPoint(Timebase, Segment, long.MaxValue - 100);
        Assert.Equal(expected, MeasurementTime.IntervalMicroseconds(
            start, start with { Ticks = start.Ticks + difference }, 2_000_000));
    }

    [Fact]
    public void WidensTickSubtractionAndReportsResultOverflow()
    {
        var start = new MeasurementPoint(Timebase, Segment, long.MinValue);
        var end = start with { Ticks = long.MaxValue };
        Assert.Equal(2_000_000, MeasurementTime.IntervalMicroseconds(start, end, long.MaxValue));
        Assert.Throws<OverflowException>(() => MeasurementTime.IntervalMicroseconds(start, end, 1));
    }

    [Fact]
    public void KeepsOrderingUncertaintySeparateFromRawTicks()
    {
        var point = new MeasurementPoint(Timebase, Segment, 100);
        Assert.Equal(TimestampOrder.SameTick, MeasurementTime.CompareTimestamps(point, point, sameThread: true));
        Assert.Equal(TimestampOrder.Earlier, MeasurementTime.CompareTimestamps(point, point with { Ticks = 101 }, sameThread: true));
        Assert.Equal(TimestampOrder.Ambiguous, MeasurementTime.CompareTimestamps(point, point, sameThread: false));
        Assert.Equal(TimestampOrder.Ambiguous, MeasurementTime.CompareTimestamps(point, point with { Ticks = 99 }, sameThread: false));
        Assert.Equal(TimestampOrder.Later, MeasurementTime.CompareTimestamps(point, point with { Ticks = 98 }, sameThread: false));

        var nextSegment = point with { SegmentId = Guid.NewGuid() };
        var otherTimebase = point with { TimebaseId = Guid.NewGuid() };
        Assert.Equal(TimestampOrder.Incomparable, MeasurementTime.CompareTimestamps(point, nextSegment, sameThread: false));
        Assert.Equal(TimestampOrder.Incomparable, MeasurementTime.CompareTimestamps(point, otherTimebase, sameThread: true));
        Assert.Throws<ArgumentException>(() => MeasurementTime.IntervalMicroseconds(point, nextSegment, 10_000_000));
        Assert.Throws<ArgumentException>(() => MeasurementTime.IntervalMicroseconds(point, otherTimebase, 10_000_000));
    }

    [Fact]
    public void UnwrapsDwordOnlyWithinTheAnchoredContinuityBound()
    {
        const ulong beforeWrap = 0x1_fffffffeUL;
        Assert.Equal(0x2_00000003UL, WindowsMessageTime.TryAdvance(beforeWrap, 3, 5, continuous: true));
        Assert.Equal(beforeWrap, WindowsMessageTime.TryAdvance(beforeWrap, 0xffff_fffe, 0, continuous: true));
        Assert.Null(WindowsMessageTime.TryAdvance(beforeWrap, 3, 4, continuous: true));
        Assert.Null(WindowsMessageTime.TryAdvance(beforeWrap, 3, 100, continuous: false));
        Assert.Null(WindowsMessageTime.TryAdvance(beforeWrap, 3, 0x8000_0000, continuous: true));
        Assert.Null(WindowsMessageTime.TryAdvance(ulong.MaxValue, 0, 1, continuous: true));
    }

    [Fact]
    public void BracketsUtcSamplingAndDetectsForwardAndBackwardCorrections()
    {
        const long utc = 134_000_000_000_000_000;
        const long frequency = 10_000_000;
        var first = UtcAnchor.Capture(Timebase, new FakeClock(100, utc, 104));
        Assert.Equal(new UtcProjection(utc + 16, utc + 20), first.Project(120, frequency));
        Assert.Equal(new UtcProjection(utc - 1, utc), new UtcAnchor(Timebase, 2, utc, 3).Project(1, 30_000_000));
        Assert.False(first.HasDiscontinuityTo(new UtcAnchor(Timebase, 200, utc + 107, 202), frequency, 5));
        Assert.True(first.HasDiscontinuityTo(new UtcAnchor(Timebase, 200, utc + 108, 202), frequency, 5));
        Assert.True(first.HasDiscontinuityTo(new UtcAnchor(Timebase, 200, utc + 90, 202), frequency, 5));
    }

    private sealed class FakeClock(long before, long utc, long after) : IMeasurementClock
    {
        private int _step;

        public long GetTimestamp() => _step++ switch
        {
            0 => before,
            2 => after,
            _ => throw new InvalidOperationException("Unexpected QPC read.")
        };

        public long GetUtcFileTime() => _step++ == 1
            ? utc
            : throw new InvalidOperationException("Unexpected UTC read.");
    }
}
