using System.Text.Json;
using System.Text.Json.Serialization;
using MML.Core.Timing;

namespace MML.Core.Contracts;

public enum RunLevel { L1, L2 }
public enum SourceAdapter { Synthetic, RawInputStandard, RawInputBuffered, LowLevelHooks, ApplicationEvents }
public enum ObservationKind { Relative, Absolute, Cursor, Button, Wheel, TestKey, UnknownNative }
public enum CoordinateSpace
{
    DeviceCount,
    [JsonStringEnumMemberName("normalized_65535")]
    Normalized65535,
    ScreenPx,
    ClientPx
}
public enum ClockPoint { Synthetic, MessageDequeue, HookCallback, ApplicationHandler, BatchRead }
public enum TimeQuality { Point, BatchWindow }
public enum ReferenceStage { Planned, Attempted, Inserted, AppDelivery }

public sealed record TimebaseDefinition(Guid TimebaseId, long FrequencyHz);
public sealed record SourceDefinition(Guid SourceId, SourceAdapter Adapter);
public sealed record SessionSegment(Guid SegmentId, long Generation, long StartQpc, long? EndQpc = null);

public sealed record RunManifest(
    int SchemaVersion,
    Guid RunId,
    Guid SessionId,
    string Scenario,
    RunLevel Level,
    TimebaseDefinition Timebase,
    IReadOnlyList<SourceDefinition> Sources,
    IReadOnlyList<SessionSegment> Segments,
    IReadOnlyList<UtcAnchor> UtcAnchors,
    string? SyntheticProfile = null);

public sealed record CaptureBatch(
    Guid BatchId,
    Guid SegmentId,
    Guid SourceId,
    long QpcBefore,
    long QpcAfter,
    int Records);

public sealed record InputObservation(
    Guid SourceId,
    long Seq,
    Guid SegmentId,
    ObservationKind Kind,
    ClockPoint ClockPoint,
    TimeQuality TimeQuality,
    JsonElement Payload,
    long? ObserveQpc = null,
    uint? WinMsgMs = null,
    CoordinateSpace? CoordinateSpace = null,
    string? L1ReferenceId = null,
    Guid? BatchId = null,
    int? BatchIndex = null)
{
    public MeasurementPoint? ToMeasurementPoint(Guid timebaseId) =>
        ObserveQpc is long ticks ? new MeasurementPoint(timebaseId, SegmentId, ticks) : null;
}

public sealed record ReferenceEvent(
    Guid RunId,
    Guid RefStream,
    long RefSeq,
    ReferenceStage Stage,
    string ReferenceId,
    Guid TimebaseId,
    long QpcLo,
    long QpcHi,
    ObservationKind Kind,
    JsonElement Payload,
    Guid? SegmentId = null,
    CoordinateSpace? CoordinateSpace = null);
