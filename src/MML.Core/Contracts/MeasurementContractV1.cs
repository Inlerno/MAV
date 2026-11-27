using System.Text.Json;

namespace MML.Core.Contracts;

public static class MeasurementContractV1
{
    public const int SchemaVersion = 1;

    public static void ValidateManifest(RunManifest manifest)
    {
        Require(manifest.SchemaVersion == SchemaVersion, "Unsupported schema_version.");
        Require(manifest.RunId != Guid.Empty && manifest.SessionId != Guid.Empty &&
            IsToken(manifest.Scenario), "Invalid run or session identity.");
        Require(manifest.Timebase is { FrequencyHz: > 0 } && manifest.Timebase.TimebaseId != Guid.Empty,
            "Invalid timebase.");
        Require(manifest.Sources is { Count: > 0 } &&
            manifest.Sources.All(source => source is not null && source.SourceId != Guid.Empty &&
                Enum.IsDefined(source.Adapter)) &&
            manifest.Sources.Select(source => source.SourceId).Distinct().Count() == manifest.Sources.Count,
            "Invalid or repeated source.");
        Require(manifest.Segments is not null &&
            manifest.Segments.All(segment => segment is not null && segment.SegmentId != Guid.Empty &&
                segment.Generation > 0 && (segment.EndQpc is null || segment.EndQpc >= segment.StartQpc)) &&
            manifest.Segments.Select(segment => segment.SegmentId).Distinct().Count() == manifest.Segments.Count,
            "Invalid or repeated segment.");

        SessionSegment? previous = null;
        foreach (var segment in manifest.Segments!)
        {
            Require(previous is null || (previous.Generation < segment.Generation &&
                previous.EndQpc is long previousEnd && previousEnd <= segment.StartQpc),
                "Segments must be ordered, non-overlapping and closed before the next segment.");
            previous = segment;
        }

        Require(manifest.UtcAnchors is not null && manifest.UtcAnchors.All(anchor =>
            anchor is not null && anchor.TimebaseId == manifest.Timebase.TimebaseId),
            "UTC anchors must belong to the run timebase.");
        if (manifest.Level == RunLevel.L1)
        {
            Require(manifest.SyntheticProfile == RunProfiles.Baseline.Name ||
                manifest.SyntheticProfile == RunProfiles.Extended.Name, "Unknown L1 synthetic profile.");
            Require(manifest.Sources.All(source => source.Adapter == SourceAdapter.Synthetic),
                "L1 requires a synthetic source.");
        }
        else
        {
            Require(manifest.Level == RunLevel.L2 && manifest.SyntheticProfile is null &&
                manifest.Sources.All(source => source.Adapter != SourceAdapter.Synthetic),
                "Invalid controlled L2 profile.");
        }
    }

    public static void ValidateBatch(CaptureBatch batch, RunManifest manifest)
    {
        RequireKnownVersionAndLevel(manifest);
        var source = manifest.Sources.SingleOrDefault(item => item.SourceId == batch.SourceId);
        var segment = manifest.Segments.SingleOrDefault(item => item.SegmentId == batch.SegmentId);
        Require(source?.Adapter == SourceAdapter.RawInputBuffered && segment is not null &&
            batch.BatchId != Guid.Empty && batch.Records > 0 && batch.QpcBefore <= batch.QpcAfter &&
            InSegment(batch.QpcBefore, segment) && InSegment(batch.QpcAfter, segment),
            "Invalid buffered capture batch.");
    }

    public static void ValidateObservation(InputObservation observation, RunManifest manifest, CaptureBatch? batch = null)
    {
        RequireKnownVersionAndLevel(manifest);
        var source = manifest.Sources.SingleOrDefault(item => item.SourceId == observation.SourceId)
            ?? throw new JsonException("Unknown observation source.");
        var segment = manifest.Segments.SingleOrDefault(item => item.SegmentId == observation.SegmentId)
            ?? throw new JsonException("Unknown observation segment.");

        Require(observation.Seq > 0, "Observation sequence must be positive.");
        Require(manifest.Level == RunLevel.L1 ? IsToken(observation.L1ReferenceId) : observation.L1ReferenceId is null,
            "Invalid L1 reference ID for the run level.");

        var expectedClock = source.Adapter switch
        {
            SourceAdapter.Synthetic => ClockPoint.Synthetic,
            SourceAdapter.RawInputStandard => ClockPoint.MessageDequeue,
            SourceAdapter.RawInputBuffered => ClockPoint.BatchRead,
            SourceAdapter.LowLevelHooks => ClockPoint.HookCallback,
            SourceAdapter.ApplicationEvents => ClockPoint.ApplicationHandler,
            _ => throw new JsonException("Unknown source adapter.")
        };

        Require(observation.ClockPoint == expectedClock, "Clock point does not match the source.");
        if (source.Adapter == SourceAdapter.RawInputBuffered)
        {
            if (batch is null)
            {
                throw new JsonException("Buffered observation requires its capture batch.");
            }

            ValidateBatch(batch, manifest);
            Require(batch.BatchId == observation.BatchId &&
                batch.SourceId == source.SourceId && batch.SegmentId == segment.SegmentId &&
                observation.BatchIndex is int index && index >= 0 && index < batch.Records &&
                observation.TimeQuality == TimeQuality.BatchWindow && observation.ObserveQpc is null &&
                observation.WinMsgMs is null, "Invalid buffered observation.");
        }
        else
        {
            Require(batch is null && observation.BatchId is null && observation.BatchIndex is null &&
                observation.TimeQuality == TimeQuality.Point &&
                observation.ObserveQpc is long ticks && InSegment(ticks, segment) &&
                (manifest.Level != RunLevel.L1 || observation.WinMsgMs is null),
                "Invalid point observation.");
        }

        ValidatePayload(observation.Kind, observation.CoordinateSpace, observation.Payload);
    }

    public static void ValidateReference(ReferenceEvent reference, RunManifest manifest)
    {
        RequireKnownVersionAndLevel(manifest);
        Require(reference.RunId == manifest.RunId && reference.TimebaseId == manifest.Timebase.TimebaseId &&
            reference.RefStream != Guid.Empty && reference.RefSeq > 0 && IsToken(reference.ReferenceId) &&
            Enum.IsDefined(reference.Stage) &&
            (manifest.Level != RunLevel.L1 || reference.Stage is ReferenceStage.Planned or ReferenceStage.Attempted) &&
            reference.QpcLo <= reference.QpcHi, "Invalid reference event.");
        if (reference.SegmentId is Guid segmentId)
        {
            Require(manifest.Segments.Any(segment => segment.SegmentId == segmentId &&
                InSegment(reference.QpcLo, segment) && InSegment(reference.QpcHi, segment)),
                "Invalid reference segment.");
        }

        ValidatePayload(reference.Kind, reference.CoordinateSpace, reference.Payload);
    }

    private static void RequireKnownVersionAndLevel(RunManifest manifest) =>
        Require(manifest.SchemaVersion == SchemaVersion && manifest.Level is RunLevel.L1 or RunLevel.L2,
            "Unsupported manifest schema version or level.");

    private static bool InSegment(long ticks, SessionSegment segment) =>
        ticks >= segment.StartQpc && (segment.EndQpc is null || ticks < segment.EndQpc);

    private static void ValidatePayload(ObservationKind kind, CoordinateSpace? space, JsonElement payload)
    {
        Require(payload.ValueKind == JsonValueKind.Object, "Payload must be an object.");
        switch (kind)
        {
            case ObservationKind.Relative:
                Require(space == CoordinateSpace.DeviceCount && HasFields(payload, "dx", "dy") &&
                    IsInt(payload, "dx") && IsInt(payload, "dy"), "Invalid relative payload.");
                break;
            case ObservationKind.Absolute:
                Require(space == CoordinateSpace.Normalized65535 && HasFields(payload, "x", "y") &&
                    IsInt(payload, "x", 0, 65_535) && IsInt(payload, "y", 0, 65_535), "Invalid absolute payload.");
                break;
            case ObservationKind.Cursor:
                Require(space is CoordinateSpace.ScreenPx or CoordinateSpace.ClientPx &&
                    HasFields(payload, "x", "y") && IsInt(payload, "x") && IsInt(payload, "y"), "Invalid cursor payload.");
                break;
            case ObservationKind.Button:
                Require(space is null && HasFields(payload, "button", "transition") &&
                    IsInt(payload, "button", 1, 5) && ReadString(payload, "transition") is "down" or "up",
                    "Invalid button payload.");
                break;
            case ObservationKind.Wheel:
                Require(space is null && HasFields(payload, "axis", "delta") && IsInt(payload, "delta") &&
                    ReadString(payload, "axis") is "horizontal" or "vertical", "Invalid wheel payload.");
                break;
            case ObservationKind.TestKey:
                Require(space is null && HasFields(payload, "test_token", "transition", "repeat_quality") &&
                    IsInt(payload, "test_token", 1) && ReadString(payload, "transition") is "down" or "up" &&
                    ReadString(payload, "repeat_quality") is "primary" or "repeat" or "unknown", "Invalid test key payload.");
                break;
            case ObservationKind.UnknownNative:
                Require(space is null && HasFields(payload, "safe_type_code") && IsInt(payload, "safe_type_code", 0),
                    "Invalid native type payload.");
                break;
            default:
                throw new JsonException("Unknown observation kind.");
        }
    }

    private static bool IsToken(string? value) =>
        value is { Length: > 0 and <= 64 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool HasFields(JsonElement payload, params string[] fields)
    {
        var properties = payload.EnumerateObject().Select(property => property.Name).ToArray();
        return properties.Length == fields.Length && fields.All(field => properties.Contains(field, StringComparer.Ordinal));
    }

    private static bool IsInt(JsonElement payload, string field, int minimum = int.MinValue, int maximum = int.MaxValue) =>
        payload.GetProperty(field) is { ValueKind: JsonValueKind.Number } value &&
        value.TryGetInt32(out var number) && number >= minimum && number <= maximum;

    private static string? ReadString(JsonElement payload, string field) =>
        payload.GetProperty(field) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new JsonException(message);
        }
    }
}
