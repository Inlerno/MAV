using System.Text.Json;
using MML.Core.Contracts;
using MML.Core.Synthetic;
using MML.Runtime.Synthetic;
using Xunit;

namespace MML.Foundation.Tests;

public sealed class SyntheticReplayTests
{
    [Fact]
    public void Seed42MatchesGoldenBoundarySequence()
    {
        var plan = CreatePlan(SyntheticScenario.BoundaryFixture);
        var first = plan.Enumerate().ToArray();
        var second = plan.Enumerate().ToArray();
        Assert.Equal(8, first.Length);
        Assert.Equal(
        [
            "A|100|15|6|Allowed|None|-",
            "B|100|15|6|Allowed|Duplicate|-",
            "C|100|15|6|Allowed|ReorderBeforePrevious|-",
            "D|100|15|6|Allowed|Drop|-",
            "excluded|101|-1|7|Excluded|None|-",
            "commit|102|14|-10|Allowed|CommitUncertain|-",
            "dword_before|103|-1|14|Allowed|None|4294967294",
            "dword_after|104|9|7|Allowed|None|3"
        ], first.Select(Summarize));
        Assert.Equal(first.Select(Summarize), second.Select(Summarize));
        Assert.Equal(first.Select((_, index) => (long)index + 1), first.Select(item => item.Reference.RefSeq));
        Assert.Equal(8, first.Select(item => item.Reference.ReferenceId).Distinct().Count());
        Assert.Null(first[4].Reference.SegmentId);
        var otherSeed = CreatePlan(SyntheticScenario.BoundaryFixture, seed: 43);
        Assert.NotEqual(Summarize(first[0]), Summarize(otherSeed.Enumerate().First()));
    }

    [Theory]
    [InlineData("baseline", 3_600_000L, 10_001L)]
    [InlineData("extended", 4_800_000L, 1_250L)]
    public void MotionProfilesUseTheirApprovedCountsAndRationalCadence(string profile, long count, long secondOffset)
    {
        var plan = CreatePlan(SyntheticScenario.Motion, profile: profile, frequency: 10_001_000);
        Assert.Equal(count, plan.EventCount);
        var sample = plan.Enumerate().Take(3).ToArray();
        Assert.Equal("motion_00000001", sample[0].Reference.ReferenceId);
        Assert.Equal("motion_00000002", sample[1].Reference.ReferenceId);
        Assert.Equal(100 + secondOffset, sample[1].Reference.QpcLo);
        Assert.Equal(100 + 2 * 10_001_000 / plan.Profile.EventsPerSecond, sample[2].Reference.QpcLo);
    }

    [Fact]
    public void RejectsAPlanWhoseFinalEventFallsOutsideTheSegment()
    {
        Assert.Throws<ArgumentException>(() => CreatePlan(SyntheticScenario.BoundaryFixture, endQpc: 104));
        Assert.Throws<ArgumentException>(() => CreatePlan(SyntheticScenario.Motion, endQpc: 200));
    }

    [Fact]
    public void ReceiverLossDuplicationAndReorderingDoNotChangeTheReference()
    {
        var plan = CreatePlan(SyntheticScenario.BoundaryFixture);
        var journal = new SpyJournal();
        var received = new List<string>();
        long ticks = 200;
        var result = SyntheticReplay.Run(plan, Guid.NewGuid(), journal, () => ticks++, Receive, TestContext.Current.CancellationToken);

        Assert.Equal(new SyntheticReplayResult(8, 8, 8), result);
        Assert.Equal(["A", "B", "C", "D", "excluded", "commit", "dword_before", "dword_after"],
            journal.Attempts.Select(item => item.ReferenceId));
        Assert.Equal(["A", "C", "B", "B", "commit", "dword_before", "dword_after"], received);
        Assert.All(journal.Attempts, item => Assert.Equal(ReferenceStage.Attempted, item.Stage));
        Assert.All(journal.Attempts, item => Assert.NotEqual(plan.PlannedStream, item.RefStream));
        Assert.Equal(journal.Attempts.Select(item => item.ReferenceId), journal.Receipts.Select(item => item.ReferenceId));
        Assert.All(journal.Receipts, receipt => Assert.True(receipt.ReturnedQpc >= receipt.CallQpc));

        void Receive(SyntheticPlannedEvent planned, ReferenceEvent attempt)
        {
            Assert.True(journal.PlanComplete);
            Assert.Equal(8, journal.Planned.Count);
            Assert.Equal(attempt, journal.Attempts[^1]);
            Assert.Equal(journal.Attempts.Count - 1, journal.Receipts.Count);
            switch (planned.CaseId)
            {
                case "B" or "D" or "excluded":
                    return;
                case "C":
                    received.AddRange(["C", "B", "B"]);
                    return;
                default:
                    received.Add(planned.Reference.ReferenceId);
                    return;
            }
        }
    }

    [Fact]
    public void ExceptionLeavesAnAttemptWithoutReceiptAndStopsFurtherSubmission()
    {
        var plan = CreatePlan(SyntheticScenario.BoundaryFixture);
        var journal = new SpyJournal();
        long ticks = 200;
        var error = Assert.Throws<InvalidOperationException>(() => SyntheticReplay.Run(
            plan, Guid.NewGuid(), journal, () => ticks++,
            (_, attempt) =>
            {
                if (attempt.RefSeq == 2)
                {
                    throw new InvalidOperationException("Test receiver failed.");
                }
            }, TestContext.Current.CancellationToken));

        Assert.Equal("Test receiver failed.", error.Message);
        Assert.Equal(8, journal.Planned.Count);
        Assert.Equal(2, journal.Attempts.Count);
        Assert.Equal("A", Assert.Single(journal.Receipts).ReferenceId);
    }

    [Fact]
    public void JournalFailureBeforeSubmissionPreventsReceiverCall()
    {
        var plan = CreatePlan(SyntheticScenario.BoundaryFixture);
        var journal = new SpyJournal { FailOnAttempt = true };
        var called = false;
        Assert.Throws<IOException>(() =>
            SyntheticReplay.Run(plan, Guid.NewGuid(), journal, () => 101, (_, _) => called = true, TestContext.Current.CancellationToken));
        Assert.False(called);
        Assert.True(journal.PlanComplete);
    }

    [Fact]
    public void CancellationAfterAttemptBeforeCallDoesNotCreateAReceipt()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var plan = CreatePlan(SyntheticScenario.BoundaryFixture);
        var journal = new SpyJournal { AfterAttempt = cancellation.Cancel };
        Assert.Throws<OperationCanceledException>(() =>
            SyntheticReplay.Run(plan, Guid.NewGuid(), journal, () => 101,
                (_, _) => throw new InvalidOperationException("Cancelled call must not be submitted."), cancellation.Token));
        Assert.Single(journal.Attempts);
        Assert.Empty(journal.Receipts);
    }

    [Fact]
    public void FileFixtureContainsContractValidSeparateStreamsAndRefusesToOverwrite()
    {
        var root = Directory.CreateTempSubdirectory("mml-l1-test-");
        var directory = Path.Combine(root.FullName, "fixture");
        try
        {
            var result = SyntheticFixture.Write(directory, 42, TestContext.Current.CancellationToken);
            Assert.Equal(new SyntheticReplayResult(8, 8, 8), result);
            var manifest = MeasurementJson.ReadManifest(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
            var expectedIds = new List<string>();
            foreach (var line in File.ReadLines(Path.Combine(directory, "planned.ndjson")))
            {
                using var json = JsonDocument.Parse(line);
                var reference = MeasurementJson.ReadReference(
                    System.Text.Encoding.UTF8.GetBytes(json.RootElement.GetProperty("reference").GetRawText()), manifest);
                Assert.Equal(ReferenceStage.Planned, reference.Stage);
                expectedIds.Add(reference.ReferenceId);
            }

            var attemptIds = File.ReadLines(Path.Combine(directory, "attempted.ndjson"))
                .Select(line => MeasurementJson.ReadReference(System.Text.Encoding.UTF8.GetBytes(line), manifest))
                .Select(item => item.ReferenceId);
            Assert.Equal(expectedIds, attemptIds);
            Assert.Equal(8, File.ReadLines(Path.Combine(directory, "receipts.ndjson")).Count());
            Assert.True(File.Exists(Path.Combine(directory, "completion.json")));
            Assert.False(File.Exists(Path.Combine(directory, "completion.tmp")));
            Assert.Throws<IOException>(() => SyntheticFixture.Write(directory, 43, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    File.Delete(file);
                }
                Directory.Delete(directory);
            }
            root.Delete();
        }
    }

    private static SyntheticPlan CreatePlan(
        SyntheticScenario scenario, uint seed = 42, string profile = "baseline", long frequency = 10_000_000, long? endQpc = null)
    {
        var segment = new SessionSegment(Guid.NewGuid(), 1, 100, endQpc);
        var manifest = new RunManifest(1, Guid.NewGuid(), Guid.NewGuid(), "synthetic_fixture", RunLevel.L1,
            new TimebaseDefinition(Guid.NewGuid(), frequency), [new SourceDefinition(Guid.NewGuid(), SourceAdapter.Synthetic)],
            [segment], [], profile);
        return new SyntheticPlan(manifest, segment.SegmentId, Guid.NewGuid(), seed, scenario);
    }

    private static string Summarize(SyntheticPlannedEvent item) =>
        FormattableString.Invariant(
            $"{item.CaseId}|{item.Reference.QpcLo}|{item.Reference.Payload.GetProperty("dx").GetInt32()}|{item.Reference.Payload.GetProperty("dy").GetInt32()}|{item.ExpectedAdmission}|{item.Fault}|{item.TestWindowsMessageMs?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}");

    private sealed class SpyJournal : ISyntheticReferenceJournal
    {
        public List<SyntheticPlannedEvent> Planned { get; } = [];
        public List<ReferenceEvent> Attempts { get; } = [];
        public List<SyntheticDispatchReceipt> Receipts { get; } = [];
        public bool PlanComplete { get; private set; }
        public bool FailOnAttempt { get; init; }
        public Action? AfterAttempt { get; init; }

        public void WritePlanned(SyntheticPlannedEvent item) => Planned.Add(item);
        public void CompletePlan() => PlanComplete = true;

        public void WriteAttempt(ReferenceEvent attempt)
        {
            if (FailOnAttempt)
            {
                throw new IOException("No journal write.");
            }
            Attempts.Add(attempt);
            AfterAttempt?.Invoke();
        }

        public void WriteReceipt(SyntheticDispatchReceipt receipt) => Receipts.Add(receipt);
    }
}
