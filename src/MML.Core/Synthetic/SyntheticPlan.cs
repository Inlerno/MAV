using System.Globalization;
using System.Text.Json;
using MML.Core.Contracts;

namespace MML.Core.Synthetic;

public enum SyntheticScenario { Motion, BoundaryFixture }

public enum ExpectedAdmission { Allowed, Excluded }

public enum SyntheticFault { None, Duplicate, ReorderBeforePrevious, Drop, CommitUncertain }

public sealed record SyntheticPlannedEvent(
    string CaseId,
    ReferenceEvent Reference,
    ExpectedAdmission ExpectedAdmission,
    SyntheticFault Fault = SyntheticFault.None,
    uint? TestWindowsMessageMs = null);

/// <summary>A lazily enumerated L1 plan. Enumerations start from the same seed.</summary>
public sealed class SyntheticPlan
{
    public const string GeneratorVersion = "mml-l1-v1";

    private readonly RunManifest _manifest;
    private readonly SessionSegment _segment;

    public SyntheticPlan(RunManifest manifest, Guid segmentId, Guid plannedStream, uint seed, SyntheticScenario scenario)
    {
        MeasurementContractV1.ValidateManifest(manifest);
        if (manifest.Level != RunLevel.L1 || plannedStream == Guid.Empty || !Enum.IsDefined(scenario))
        {
            throw new ArgumentException("A synthetic plan requires an L1 manifest, a stream ID and a known scenario.");
        }

        _manifest = manifest;
        _segment = manifest.Segments.SingleOrDefault(segment => segment.SegmentId == segmentId)
            ?? throw new ArgumentException("The planned segment must belong to the run.", nameof(segmentId));
        PlannedStream = plannedStream;
        Seed = seed;
        Scenario = scenario;
        Profile = manifest.SyntheticProfile == RunProfiles.Baseline.Name ? RunProfiles.Baseline : RunProfiles.Extended;
        EventCount = scenario == SyntheticScenario.BoundaryFixture ? 8 : Profile.NominalEventCount;

        var lastTick = scenario == SyntheticScenario.BoundaryFixture
            ? checked(_segment.StartQpc + 4)
            : MotionTick(EventCount - 1);
        if (_segment.EndQpc is long end && lastTick >= end)
        {
            throw new ArgumentException("The plan does not fit inside the supplied segment.", nameof(manifest));
        }
    }

    public Guid PlannedStream { get; }
    public uint Seed { get; }
    public SyntheticScenario Scenario { get; }
    public SyntheticProfile Profile { get; }
    public long EventCount { get; }

    public IEnumerable<SyntheticPlannedEvent> Enumerate() =>
        Scenario == SyntheticScenario.BoundaryFixture ? EnumerateFixture() : EnumerateMotion();

    internal ReferenceEvent MarkAttempt(
        SyntheticPlannedEvent planned, Guid attemptStream, long attemptSequence, long attemptTick)
    {
        var inSegment = planned.ExpectedAdmission == ExpectedAdmission.Allowed &&
            attemptTick >= _segment.StartQpc && (_segment.EndQpc is null || attemptTick < _segment.EndQpc);
        return planned.Reference with
        {
            RefStream = attemptStream,
            RefSeq = attemptSequence,
            Stage = ReferenceStage.Attempted,
            QpcLo = attemptTick,
            QpcHi = attemptTick,
            SegmentId = inSegment ? _segment.SegmentId : null
        };
    }

    private IEnumerable<SyntheticPlannedEvent> EnumerateMotion()
    {
        var state = Seed;
        for (long index = 0; index < EventCount; index++)
        {
            var payload = NextMotion(ref state);
            var id = "motion_" + (index + 1).ToString("D8", CultureInfo.InvariantCulture);
            yield return Create(index + 1, id, MotionTick(index), payload);
        }
    }

    private IEnumerable<SyntheticPlannedEvent> EnumerateFixture()
    {
        var state = Seed;
        var samePayload = NextMotion(ref state);
        var tick = _segment.StartQpc;
        yield return Create(1, "A", tick, samePayload);
        yield return Create(2, "B", tick, samePayload, fault: SyntheticFault.Duplicate);
        yield return Create(3, "C", tick, samePayload, fault: SyntheticFault.ReorderBeforePrevious);
        yield return Create(4, "D", tick, samePayload, fault: SyntheticFault.Drop);
        yield return Create(5, "excluded", tick + 1, NextMotion(ref state), ExpectedAdmission.Excluded);
        yield return Create(6, "commit", tick + 2, NextMotion(ref state), fault: SyntheticFault.CommitUncertain);
        yield return Create(7, "dword_before", tick + 3, NextMotion(ref state), testWindowsMessageMs: 0xffff_fffe);
        yield return Create(8, "dword_after", tick + 4, NextMotion(ref state), testWindowsMessageMs: 3);
    }

    private SyntheticPlannedEvent Create(
        long sequence, string id, long tick, JsonElement payload,
        ExpectedAdmission admission = ExpectedAdmission.Allowed,
        SyntheticFault fault = SyntheticFault.None, uint? testWindowsMessageMs = null)
    {
        var reference = new ReferenceEvent(_manifest.RunId, PlannedStream, sequence, ReferenceStage.Planned, id,
            _manifest.Timebase.TimebaseId, tick, tick, ObservationKind.Relative, payload,
            admission == ExpectedAdmission.Allowed ? _segment.SegmentId : null, CoordinateSpace.DeviceCount);
        return new SyntheticPlannedEvent(id, reference, admission, fault, testWindowsMessageMs);
    }

    private long MotionTick(long index) =>
        checked((long)(_segment.StartQpc + (Int128)index * _manifest.Timebase.FrequencyHz / Profile.EventsPerSecond));

    private static JsonElement NextMotion(ref uint state)
    {
        var dx = NextDelta(ref state);
        var dy = NextDelta(ref state);
        return JsonSerializer.SerializeToElement(new { dx, dy });
    }

    private static int NextDelta(ref uint state)
    {
        state = unchecked(1_664_525u * state + 1_013_904_223u);
        return (int)((state >> 24) % 33) - 16;
    }
}
