using MML.Core.Contracts;

namespace MML.Core.Synthetic;

public sealed record SyntheticDispatchReceipt(
    long AttemptSequence,
    string ReferenceId,
    long CallQpc,
    long ReturnedQpc);

/// <summary>The replay owns the journal and writes it independently of the receiving callback.</summary>
public interface ISyntheticReferenceJournal
{
    void WritePlanned(SyntheticPlannedEvent item);
    void CompletePlan();
    void WriteAttempt(ReferenceEvent attempt);
    void WriteReceipt(SyntheticDispatchReceipt receipt);
}

public readonly record struct SyntheticReplayResult(long Planned, long Attempted, long Returned);

public static class SyntheticReplay
{
    /// <summary>Replays in plan order without pacing. The receiving callback owns any downstream decisions.</summary>
    public static SyntheticReplayResult Run(
        SyntheticPlan plan, Guid attemptStream, ISyntheticReferenceJournal journal, Func<long> monotonicTicks,
        Action<SyntheticPlannedEvent, ReferenceEvent> submit, CancellationToken cancellationToken = default)
    {
        if (attemptStream == Guid.Empty || attemptStream == plan.PlannedStream)
        {
            throw new ArgumentException("Attempts require a separate stream ID.", nameof(attemptStream));
        }

        foreach (var item in plan.Enumerate())
        {
            cancellationToken.ThrowIfCancellationRequested();
            journal.WritePlanned(item);
        }

        cancellationToken.ThrowIfCancellationRequested();
        journal.CompletePlan();

        long attempted = 0;
        foreach (var item in plan.Enumerate())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attempt = plan.MarkAttempt(item, attemptStream, ++attempted, monotonicTicks());
            journal.WriteAttempt(attempt);
            cancellationToken.ThrowIfCancellationRequested();
            var beforeCall = monotonicTicks();
            submit(item, attempt);
            var returnedAt = monotonicTicks();
            if (beforeCall < attempt.QpcLo || returnedAt < beforeCall)
            {
                throw new InvalidOperationException("The replay clock moved backwards.");
            }

            journal.WriteReceipt(new SyntheticDispatchReceipt(attempt.RefSeq, attempt.ReferenceId, beforeCall, returnedAt));
        }

        return new SyntheticReplayResult(plan.EventCount, attempted, attempted);
    }
}
