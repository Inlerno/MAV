using System.Text;
using System.Text.Json;
using MML.Core.Contracts;
using Xunit;

namespace MML.Foundation.Tests;

public sealed class MeasurementContractTests
{
    private const string Manifest = """
        {
          "schema_version": 1,
          "run_id": "00000000-0000-0000-0000-000000000001",
          "session_id": "00000000-0000-0000-0000-000000000002",
          "scenario": "contract_fixture",
          "level": "l1",
          "timebase": { "timebase_id": "00000000-0000-0000-0000-000000000003", "frequency_hz": "10000000" },
          "sources": [{ "source_id": "00000000-0000-0000-0000-000000000004", "adapter": "synthetic" }],
          "segments": [{
            "segment_id": "00000000-0000-0000-0000-000000000005",
            "generation": "1",
            "start_qpc": "9007199254740990",
            "end_qpc": "9007199254741040"
          }],
          "utc_anchors": [{
            "timebase_id": "00000000-0000-0000-0000-000000000003",
            "qpc_before": "9007199254740990",
            "file_time_utc": "134000000000000000",
            "qpc_after": "9007199254740992"
          }],
          "synthetic_profile": "baseline"
        }
        """;

    private const string Observation = """
        {
          "source_id": "00000000-0000-0000-0000-000000000004",
          "seq": "17",
          "segment_id": "00000000-0000-0000-0000-000000000005",
          "kind": "relative",
          "clock_point": "synthetic",
          "time_quality": "point",
          "payload": { "dx": -4, "dy": 2 },
          "observe_qpc": "9007199254740993",
          "coordinate_space": "device_count",
          "l1_reference_id": "fixture_002"
        }
        """;

    [Fact]
    public void RoundTripsV1WithLargeIntegersAndDistinctReferenceId()
    {
        var manifest = ReadManifest();
        var observation = ReadObservation(manifest);
        var manifestBytes = MeasurementJson.WriteManifest(manifest);
        var manifestRoundTrip = MeasurementJson.ReadManifest(manifestBytes);
        Assert.Equal(10_000_000, manifestRoundTrip.Timebase.FrequencyHz);
        Assert.Equal(134_000_000_000_000_000, Assert.Single(manifestRoundTrip.UtcAnchors).FileTimeUtc);
        var bytes = MeasurementJson.WriteObservation(observation, manifest);
        using var document = JsonDocument.Parse(bytes);
        Assert.Equal("9007199254740993", document.RootElement.GetProperty("observe_qpc").GetString());
        Assert.Equal("17", document.RootElement.GetProperty("seq").GetString());
        var roundTrip = MeasurementJson.ReadObservation(bytes, manifestRoundTrip);

        Assert.Equal(9_007_199_254_740_993, roundTrip.ToMeasurementPoint(manifest.Timebase.TimebaseId)!.Value.Ticks);
        Assert.Equal("fixture_002", roundTrip.L1ReferenceId);
        Assert.Equal(-4, roundTrip.Payload.GetProperty("dx").GetInt32());

        var reference = new ReferenceEvent(manifest.RunId, Guid.NewGuid(), 2, ReferenceStage.Attempted,
            "fixture_002", manifest.Timebase.TimebaseId, roundTrip.ObserveQpc!.Value, roundTrip.ObserveQpc.Value,
            roundTrip.Kind, roundTrip.Payload, observation.SegmentId, observation.CoordinateSpace);
        var result = MeasurementJson.ReadReference(MeasurementJson.WriteReference(reference, manifest), manifest);
        Assert.Equal(roundTrip.L1ReferenceId, result.ReferenceId);
        Assert.Equal(ReferenceStage.Attempted, result.Stage);
        Assert.Throws<JsonException>(() => MeasurementJson.WriteReference(reference with
            { Stage = ReferenceStage.Inserted }, manifest));
    }

    [Theory]
    [InlineData("\"schema_version\": 1", "\"schema_version\": 2")]
    [InlineData("\"frequency_hz\": \"10000000\"", "\"frequency_hz\": 10000000")]
    [InlineData("\"scenario\": \"contract_fixture\"", "\"scenario\": null")]
    [InlineData("\"level\": \"l1\"", "\"level\": \"natural\"")]
    public void RejectsUnknownSchemaAndMalformedManifest(string original, string replacement)
    {
        Assert.Throws<JsonException>(() =>
            MeasurementJson.ReadManifest(Encoding.UTF8.GetBytes(Manifest.Replace(original, replacement))));
    }

    [Theory]
    [InlineData("\"dx\": -4, \"dy\": 2", "\"dx\": -4, \"dy\": 2, \"key_code\": 65")]
    [InlineData("\"dx\": -4, \"dy\": 2", "\"dx\": 0, \"dx\": -4")]
    [InlineData("\"dx\": -4, \"dy\": 2", "\"dx\": -4, \"dy\": \"secret\"")]
    [InlineData("\"observe_qpc\": \"9007199254740993\"", "\"observe_qpc\": null")]
    [InlineData("\"observe_qpc\": \"9007199254740993\"", "\"observe_qpc\": \"9007199254741040\"")]
    [InlineData("\"l1_reference_id\": \"fixture_002\"", "\"l1_reference_id\": null")]
    [InlineData("\"seq\": \"17\"", "\"seq\": \"017\"")]
    [InlineData("\"seq\": \"17\"", "\"seq\": \"0\"")]
    [InlineData("00000000-0000-0000-0000-000000000004", "00000000-0000-0000-0000-000000000099")]
    [InlineData("00000000-0000-0000-0000-000000000005", "00000000-0000-0000-0000-000000000099")]
    public void RejectsMalformedPayloadTimeAndReferences(string original, string replacement)
    {
        var manifest = ReadManifest();
        Assert.Throws<JsonException>(() =>
            MeasurementJson.ReadObservation(Encoding.UTF8.GetBytes(Observation.Replace(original, replacement)), manifest));
    }

    [Fact]
    public void BufferedObservationsUseBatchWindowWithoutIndividualTimestamp()
    {
        var manifest = ReadManifest();
        var observation = ReadObservation(manifest);
        var segment = Assert.Single(manifest.Segments);
        var source = Assert.Single(manifest.Sources);
        manifest = manifest with
        {
            Level = RunLevel.L2,
            SyntheticProfile = null,
            Sources = [source with { Adapter = SourceAdapter.RawInputBuffered }]
        };
        var batch = new CaptureBatch(Guid.NewGuid(), segment.SegmentId, source.SourceId,
            segment.StartQpc, segment.StartQpc + 1, 2);
        batch = MeasurementJson.ReadBatch(MeasurementJson.WriteBatch(batch, manifest), manifest);
        Assert.Throws<JsonException>(() => MeasurementJson.WriteBatch(batch with { QpcAfter = segment.EndQpc!.Value }, manifest));
        observation = observation with
        {
            ClockPoint = ClockPoint.BatchRead,
            TimeQuality = TimeQuality.BatchWindow,
            ObserveQpc = null,
            L1ReferenceId = null,
            BatchId = batch.BatchId,
            BatchIndex = 1
        };
        var result = MeasurementJson.ReadObservation(MeasurementJson.WriteObservation(observation, manifest, batch), manifest, batch);
        Assert.Null(result.ToMeasurementPoint(manifest.Timebase.TimebaseId));
        Assert.Throws<JsonException>(() => MeasurementJson.WriteObservation(observation, manifest));
        Assert.Throws<JsonException>(() => MeasurementJson.WriteObservation(observation with { BatchIndex = 2 }, manifest, batch));
        Assert.Throws<JsonException>(() => MeasurementJson.WriteObservation(observation with { ObserveQpc = batch.QpcBefore }, manifest, batch));
        Assert.Throws<JsonException>(() => MeasurementJson.WriteObservation(observation, manifest, batch with { SourceId = Guid.NewGuid() }));
    }

    [Fact]
    public void NominalProfileCountsMatchApprovedRatesAndDurations()
    {
        Assert.Equal(3_600_000, RunProfiles.Baseline.NominalEventCount);
        Assert.Equal(4_800_000, RunProfiles.Extended.NominalEventCount);
    }

    private static RunManifest ReadManifest() => MeasurementJson.ReadManifest(Encoding.UTF8.GetBytes(Manifest));

    private static InputObservation ReadObservation(RunManifest manifest) =>
        MeasurementJson.ReadObservation(Encoding.UTF8.GetBytes(Observation), manifest);
}
