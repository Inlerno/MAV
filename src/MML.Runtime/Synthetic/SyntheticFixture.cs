using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MML.Core.Contracts;
using MML.Core.Synthetic;

namespace MML.Runtime.Synthetic;

public static class SyntheticFixture
{
    public static SyntheticReplayResult Write(string outputDirectory, uint seed, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        var directory = Path.GetFullPath(outputDirectory);
        if (Path.Exists(directory))
        {
            throw new IOException("The L1 fixture output directory must be new.");
        }

        Directory.CreateDirectory(directory);
        var segment = new SessionSegment(Guid.NewGuid(), 1, Stopwatch.GetTimestamp());
        var manifest = new RunManifest(MeasurementContractV1.SchemaVersion, Guid.NewGuid(), Guid.NewGuid(), "boundary_fixture",
            RunLevel.L1, new TimebaseDefinition(Guid.NewGuid(), Stopwatch.Frequency),
            [new SourceDefinition(Guid.NewGuid(), SourceAdapter.Synthetic)], [segment], [], RunProfiles.Baseline.Name);
        var plan = new SyntheticPlan(manifest, segment.SegmentId, Guid.NewGuid(), seed, SyntheticScenario.BoundaryFixture);
        var attemptStream = Guid.NewGuid();

        WriteNewFile(directory, "manifest.json", MeasurementJson.WriteManifest(manifest));
        WriteNewFile(directory, "plan.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            generator_version = SyntheticPlan.GeneratorVersion,
            seed,
            planned_stream = plan.PlannedStream,
            attempt_stream = attemptStream,
            planned_count = Int64String(plan.EventCount),
            pacing = "none",
            receiver = "fixture_noop"
        }));

        SyntheticReplayResult result;
        using (var planned = OpenNewFile(directory, "planned.ndjson"))
        using (var attempted = OpenNewFile(directory, "attempted.ndjson"))
        using (var receipts = OpenNewFile(directory, "receipts.ndjson"))
        {
            var journal = new NdjsonJournal(manifest, planned, attempted, receipts);
            result = SyntheticReplay.Run(plan, attemptStream, journal, Stopwatch.GetTimestamp, (_, _) => { }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            attempted.Flush(flushToDisk: true);
            receipts.Flush(flushToDisk: true);
        }

        WriteNewFile(directory, "completion.tmp", JsonSerializer.SerializeToUtf8Bytes(new
        {
            planned = Int64String(result.Planned),
            attempted = Int64String(result.Attempted),
            returned = Int64String(result.Returned)
        }));
        File.Move(Path.Combine(directory, "completion.tmp"), Path.Combine(directory, "completion.json"));
        return result;
    }

    private static FileStream OpenNewFile(string directory, string name) =>
        new(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read);

    private static void WriteNewFile(string directory, string name, byte[] utf8)
    {
        using var stream = OpenNewFile(directory, name);
        stream.Write(utf8);
        stream.WriteByte((byte)'\n');
        stream.Flush(flushToDisk: true);
    }

    private static string Int64String(long value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed class NdjsonJournal(
        RunManifest manifest, FileStream planned, Stream attempted, Stream receipts) : ISyntheticReferenceJournal
    {
        public void WritePlanned(SyntheticPlannedEvent item)
        {
            using (var json = new Utf8JsonWriter(planned))
            {
                json.WriteStartObject();
                json.WriteString("case_id", item.CaseId);
                json.WriteString("expected_admission", JsonNamingPolicy.SnakeCaseLower.ConvertName(item.ExpectedAdmission.ToString()));
                json.WriteString("fault", JsonNamingPolicy.SnakeCaseLower.ConvertName(item.Fault.ToString()));
                if (item.TestWindowsMessageMs is uint messageTime)
                {
                    json.WriteNumber("test_windows_message_ms", messageTime);
                }

                json.WritePropertyName("reference");
                json.WriteRawValue(MeasurementJson.WriteReference(item.Reference, manifest));
                json.WriteEndObject();
            }

            planned.WriteByte((byte)'\n');
        }

        public void CompletePlan() => planned.Flush(flushToDisk: true);

        public void WriteAttempt(ReferenceEvent attempt)
        {
            attempted.Write(MeasurementJson.WriteReference(attempt, manifest));
            attempted.WriteByte((byte)'\n');
        }

        public void WriteReceipt(SyntheticDispatchReceipt receipt)
        {
            using (var json = new Utf8JsonWriter(receipts))
            {
                json.WriteStartObject();
                json.WriteString("attempt_sequence", Int64String(receipt.AttemptSequence));
                json.WriteString("reference_id", receipt.ReferenceId);
                json.WriteString("call_qpc", Int64String(receipt.CallQpc));
                json.WriteString("returned_qpc", Int64String(receipt.ReturnedQpc));
                json.WriteEndObject();
            }

            receipts.WriteByte((byte)'\n');
        }
    }
}
