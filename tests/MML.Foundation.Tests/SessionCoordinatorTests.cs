using MML.Core.Sessions;
using MML.Core.Timing;
using Xunit;

namespace MML.Foundation.Tests;

public sealed class SessionCoordinatorTests
{
    [Fact]
    public void StartNeedsAuthorizationPreparationAndCommittedSegment()
    {
        var clock = new FakeClock();
        var coordinator = new SessionCoordinator(clock, 10);

        Assert.Null(coordinator.TryStart(Guid.NewGuid(), authorized: false));
        var attempt = Start(coordinator);
        Assert.Null(coordinator.TryStart(Guid.NewGuid(), authorized: true));
        Assert.True(coordinator.Snapshot.PreparationPending);
        Assert.Null(coordinator.Snapshot.Opening);
        Assert.Equal(AdmissionDecision.Closed, coordinator.TryAdmit(default, 0, ContextEvidence.Verified));

        var opening = Prepare(coordinator, attempt);
        Assert.Equal(SessionState.Starting, coordinator.Snapshot.State);
        Assert.Equal(AdmissionDecision.Closed, coordinator.TryAdmit(opening, 0, ContextEvidence.Verified));
        clock.Ticks = 6;
        CompleteOpening(coordinator, opening);

        Assert.Equal(SessionState.Recording, coordinator.Snapshot.State);
        Assert.Equal(AdmissionDecision.BeforeActivation, coordinator.TryAdmit(opening, 5, ContextEvidence.Verified));
        Assert.Equal(AdmissionDecision.UnverifiedContext, coordinator.TryAdmit(opening, 6, ContextEvidence.Unknown));
        Assert.Equal(AdmissionDecision.UnverifiedContext, coordinator.TryAdmit(opening, 6, ContextEvidence.Denied));
        Assert.Equal(AdmissionDecision.Accepted, coordinator.TryAdmit(opening, 6, ContextEvidence.Verified));
    }

    [Fact]
    public void ManualPauseSurvivesLockAndUnlock()
    {
        var coordinator = NewRecording(out var attempt, out var first);
        coordinator.Pause(attempt);
        coordinator.Lock(attempt);
        coordinator.Unlock(attempt);
        CompleteClosing(coordinator);

        Assert.Equal(PauseReason.Manual, coordinator.Snapshot.PauseReasons);
        Assert.False(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        Assert.True(coordinator.ResumeManually(attempt, Ready(coordinator)));
        var next = Opening(coordinator);
        CompleteOpening(coordinator, next);
        Assert.True(next.Generation > first.Generation);
        Assert.Equal(AdmissionDecision.StaleSegment, coordinator.TryAdmit(first, 0, ContextEvidence.Verified));
        Assert.Equal(AdmissionDecision.Accepted, coordinator.TryAdmit(next, 0, ContextEvidence.Verified));
    }

    [Fact]
    public void UnlockWaitsForPreviousSegmentAndCanThenResumeAutomatically()
    {
        var coordinator = NewRecording(out var attempt, out _);
        coordinator.Lock(attempt);
        coordinator.Unlock(attempt);
        Assert.False(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        CompleteClosing(coordinator);
        Assert.True(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        CompleteOpening(coordinator, Opening(coordinator));
        Assert.Equal(SessionState.Recording, coordinator.Snapshot.State);
    }

    [Fact]
    public void ExclusiveClosingBoundRetainsAnObservationOnTheClosingTick()
    {
        var clock = new FakeClock { Ticks = 50 };
        var coordinator = NewRecording(out var attempt, out var first, clock);
        Assert.Equal(AdmissionDecision.Accepted, coordinator.TryAdmit(first, 50, ContextEvidence.Verified));
        Assert.Equal(AdmissionDecision.InvalidTimestamp, coordinator.TryAdmit(first, 51, ContextEvidence.Verified));

        coordinator.Pause(attempt);
        Assert.Equal(51, Closing(coordinator).EndQpc);
        Assert.Equal(50, Closing(coordinator).ClosedAtQpc);
        CompleteClosing(coordinator);

        Assert.True(coordinator.ResumeManually(attempt, Ready(coordinator)));
        var next = Opening(coordinator);
        Assert.Equal(51, next.StartQpc);
        CompleteOpening(coordinator, next);
        Assert.Equal(AdmissionDecision.BeforeActivation, coordinator.TryAdmit(next, 50, ContextEvidence.Verified));
        clock.Ticks = 51;
        Assert.Equal(AdmissionDecision.Accepted, coordinator.TryAdmit(next, 51, ContextEvidence.Verified));
    }

    [Fact]
    public void SuspendAndWakeStillRequireManualResumeAfterUnlock()
    {
        var coordinator = NewRecording(out var attempt, out _);
        coordinator.Lock(attempt);
        coordinator.Suspend(attempt);
        coordinator.Wake(attempt);
        coordinator.Unlock(attempt);
        CompleteClosing(coordinator);

        Assert.Equal(PauseReason.NeedManualResume, coordinator.Snapshot.PauseReasons);
        Assert.False(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        Assert.True(coordinator.ResumeManually(attempt, Ready(coordinator)));
        CompleteOpening(coordinator, Opening(coordinator));
        Assert.Equal(SessionState.Recording, coordinator.Snapshot.State);
    }

    [Theory]
    [InlineData(StopReason.UserSwitched)]
    [InlineData(StopReason.RemoteDisconnected)]
    public void WindowsSessionExitOverridesUnlock(StopReason reason)
    {
        var coordinator = NewRecording(out var attempt, out _);
        coordinator.Lock(attempt);
        coordinator.Stop(attempt, reason);
        coordinator.Unlock(attempt);
        Assert.False(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        CompleteClosing(coordinator);
        Assert.True(coordinator.CompleteStop(attempt, terminalCommitConfirmed: true));
        Assert.Equal(SessionState.Completed, coordinator.Snapshot.State);
        Assert.Equal(reason, coordinator.Snapshot.StopReason);
    }

    [Fact]
    public void StopDuringPreparationWaitsForCleanupAndIgnoresRepeat()
    {
        var coordinator = new SessionCoordinator(new FakeClock(), 10);
        var attempt = Start(coordinator);
        coordinator.Stop(attempt, StopReason.Operator);
        coordinator.Stop(attempt, StopReason.RemoteDisconnected);

        Assert.False(coordinator.Snapshot.CanFinalize);
        Assert.False(coordinator.CompleteStop(attempt, terminalCommitConfirmed: true));
        Assert.True(coordinator.CompletePreparation(attempt, ready: true, Ready(coordinator)));
        Assert.Null(coordinator.Snapshot.Opening);
        Assert.True(coordinator.Snapshot.CanFinalize);
        Assert.True(coordinator.CompleteStop(attempt, terminalCommitConfirmed: true));
        Assert.Equal(StopReason.Operator, coordinator.Snapshot.StopReason);
        Assert.False(coordinator.CompleteStop(attempt, terminalCommitConfirmed: true));
    }

    [Fact]
    public async Task StopWinsWhileAutomaticOpeningAwaitsCommit()
    {
        var coordinator = NewRecording(out var attempt, out _);
        coordinator.Lock(attempt);
        CompleteClosing(coordinator);
        coordinator.Unlock(attempt);
        Assert.True(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        var opening = Opening(coordinator);
        var beforeStop = Ready(coordinator);
        var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayedAcknowledgement = AcknowledgeAfterCommitAsync();
        coordinator.Stop(attempt, StopReason.Operator);
        Assert.Equal(AdmissionDecision.Closed, coordinator.TryAdmit(opening, opening.StartQpc, ContextEvidence.Verified));
        Assert.False(coordinator.Snapshot.CanFinalize);

        commit.SetResult();
        Assert.True(await delayedAcknowledgement);
        Assert.Equal(SessionState.Stopping, coordinator.Snapshot.State);
        Assert.Null(coordinator.Snapshot.Active);
        Assert.Equal(new SegmentClosing(opening, opening.StartQpc, opening.StartQpc), coordinator.Snapshot.Closing);
        Assert.False(coordinator.CompleteStop(attempt, terminalCommitConfirmed: true));
        CompleteClosing(coordinator);
        Assert.True(coordinator.CompleteStop(attempt, terminalCommitConfirmed: true));

        async Task<bool> AcknowledgeAfterCommitAsync()
        {
            await commit.Task;
            return coordinator.CompleteOpening(opening, SegmentOpenOutcome.Committed, beforeStop);
        }
    }

    [Fact]
    public void LateReadinessCannotReopenAfterLossOfContext()
    {
        var coordinator = NewRecording(out var attempt, out var active);
        var previousReadiness = Ready(coordinator);
        coordinator.BlockForUnavailableResources(attempt, PauseReason.ContextUnavailable);
        Assert.Equal(AdmissionDecision.Closed, coordinator.TryAdmit(active, 0, ContextEvidence.Verified));
        CompleteClosing(coordinator);

        Assert.False(coordinator.ResumeManually(attempt, previousReadiness));
        Assert.True(coordinator.ResumeManually(attempt, Ready(coordinator)));
        var next = Opening(coordinator);
        var oldOpeningReadiness = Ready(coordinator);
        coordinator.BlockForUnavailableResources(attempt, PauseReason.SourceUnavailable);
        Assert.True(coordinator.CompleteOpening(next, SegmentOpenOutcome.Committed, oldOpeningReadiness));
        Assert.Null(coordinator.Snapshot.Active);
        Assert.Equal(PauseReason.SourceUnavailable, coordinator.Snapshot.PauseReasons);
        Assert.Equal(SessionState.Paused, coordinator.Snapshot.State);
    }

    [Theory]
    [InlineData(0, PauseReason.AuthorizationUnavailable)]
    [InlineData(1, PauseReason.ContextUnavailable)]
    [InlineData(2, PauseReason.ContextUnavailable)]
    [InlineData(3, PauseReason.ContextUnavailable)]
    [InlineData(4, PauseReason.SourceUnavailable)]
    [InlineData(5, PauseReason.StorageUnavailable)]
    [InlineData(6, PauseReason.IndicatorUnavailable)]
    public void EachRequiredCheckBlocksActivation(int unavailable, PauseReason expected)
    {
        var coordinator = new SessionCoordinator(new FakeClock(), 10);
        var attempt = Start(coordinator);
        var opening = Prepare(coordinator, attempt);
        var readiness = Ready(coordinator);
        readiness = unavailable switch
        {
            0 => readiness with { Authorized = false },
            1 => readiness with { SameWindowsSession = false },
            2 => readiness with { PermittedDesktop = false },
            3 => readiness with { PermittedContext = false },
            4 => readiness with { SourceHealthy = false },
            5 => readiness with { StorageWritable = false },
            _ => readiness with { IndicatorReady = false }
        };

        Assert.True(coordinator.CompleteOpening(opening, SegmentOpenOutcome.Committed, readiness));
        Assert.Equal(SessionState.Paused, coordinator.Snapshot.State);
        Assert.Equal(expected, coordinator.Snapshot.PauseReasons);
        Assert.Equal(AdmissionDecision.Closed, coordinator.TryAdmit(opening, 0, ContextEvidence.Verified));
    }

    [Fact]
    public void StorageRetryMayResumeDuringUnlockButNotAfterExpiry()
    {
        var clock = new FakeClock();
        var coordinator = NewRecording(out var attempt, out _, clock);
        coordinator.Lock(attempt);
        CompleteClosing(coordinator);
        coordinator.Unlock(attempt);
        Assert.True(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        Assert.True(coordinator.CompleteOpening(Opening(coordinator), SegmentOpenOutcome.RetryableFailure, Ready(coordinator)));
        Assert.Equal(PauseReason.StorageUnavailable, coordinator.Snapshot.PauseReasons);
        clock.Ticks = 10;
        Assert.True(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        var opening = Opening(coordinator);
        clock.Ticks = 11;
        Assert.True(coordinator.CompleteOpening(opening, SegmentOpenOutcome.Committed, Ready(coordinator)));
        Assert.Null(coordinator.Snapshot.Active);
        CompleteClosing(coordinator);

        Assert.False(coordinator.RetryUnlock(attempt, Ready(coordinator)));
        Assert.True(coordinator.ResumeManually(attempt, Ready(coordinator)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailureDuringStopChangesTerminalOutcome(bool failBarrier)
    {
        var coordinator = NewRecording(out var attempt, out _);
        coordinator.Stop(attempt, StopReason.Operator);
        if (!failBarrier)
        {
            coordinator.Stop(attempt, StopReason.Failure);
        }
        Assert.True(coordinator.CompleteClosing(Closing(coordinator), confirmed: !failBarrier));
        Assert.True(coordinator.CompleteStop(attempt, terminalCommitConfirmed: true));
        Assert.Equal(SessionState.Failed, coordinator.Snapshot.State);
        Assert.Equal(StopReason.Operator, coordinator.Snapshot.StopReason);
        Assert.True(coordinator.Snapshot.CriticalFailure);
    }

    [Fact]
    public void UnresolvedOpenCannotActivateAndFailsTheRun()
    {
        var coordinator = new SessionCoordinator(new FakeClock(), 10);
        var attempt = Start(coordinator);
        var opening = Prepare(coordinator, attempt);
        Assert.True(coordinator.CompleteOpening(opening, SegmentOpenOutcome.UnresolvedFailure, Ready(coordinator)));
        Assert.Null(coordinator.Snapshot.Active);
        Assert.True(coordinator.CompleteStop(attempt, terminalCommitConfirmed: true));
        Assert.Equal(SessionState.Failed, coordinator.Snapshot.State);
    }

    [Fact]
    public void RecoveredSessionIsTerminalAndOldCommandsCannotAffectNewAttempt()
    {
        var coordinator = new SessionCoordinator(new FakeClock(), 10);
        var sessionId = Guid.NewGuid();
        Assert.True(coordinator.RecordInterrupted(sessionId));
        var prior = Assert.IsType<SessionAttempt>(coordinator.Snapshot.Attempt);
        Assert.Equal(SessionState.Interrupted, coordinator.Snapshot.State);
        Assert.False(coordinator.ResumeManually(prior, Ready(coordinator)));
        Assert.True(coordinator.Reset(prior));
        var next = coordinator.TryStart(sessionId, authorized: true);
        Assert.NotNull(next);
        Assert.NotEqual(prior, next);
        coordinator.Stop(prior, StopReason.Failure);
        Assert.False(coordinator.CompletePreparation(prior, ready: true, Ready(coordinator)));
        Assert.Equal(SessionState.Starting, coordinator.Snapshot.State);
    }

    [Fact]
    public void SharedTestLeaseStaysHeldThroughPauseAndTeardown()
    {
        var lease = new FakeLease();
        var owner = new SessionCoordinator(new FakeClock(), 10);
        var challenger = new SessionCoordinator(new FakeClock(), 10);
        var ownerAttempt = Start(owner);
        Assert.True(lease.TryAcquire());
        CompleteOpening(owner, Prepare(owner, ownerAttempt));

        owner.Pause(ownerAttempt);
        CompleteClosing(owner);
        var deniedAttempt = Start(challenger);
        Assert.True(challenger.CompletePreparation(deniedAttempt, ready: lease.TryAcquire(), Ready(challenger)));
        Assert.Null(challenger.Snapshot.Opening);
        Assert.True(challenger.CompleteStop(deniedAttempt, terminalCommitConfirmed: true));
        Assert.Equal(SessionState.Failed, challenger.Snapshot.State);

        owner.Stop(ownerAttempt, StopReason.Operator);
        Assert.False(lease.TryAcquire());
        Assert.True(owner.CompleteStop(ownerAttempt, terminalCommitConfirmed: true));
        lease.Release();
        Assert.True(challenger.Reset(deniedAttempt));
        var newAttempt = Start(challenger);
        Assert.True(lease.TryAcquire());
        CompleteOpening(challenger, Prepare(challenger, newAttempt));
        Assert.Equal(SessionState.Recording, challenger.Snapshot.State);
    }

    private sealed class FakeLease
    {
        private int _held;

        public bool TryAcquire() => Interlocked.CompareExchange(ref _held, 1, 0) == 0;

        public void Release() => Interlocked.Exchange(ref _held, 0);
    }

    private static SessionCoordinator NewRecording(out SessionAttempt attempt, out SegmentOpening active, FakeClock? clock = null)
    {
        var coordinator = new SessionCoordinator(clock ?? new FakeClock(), 10);
        attempt = Start(coordinator);
        active = Prepare(coordinator, attempt);
        CompleteOpening(coordinator, active);
        return coordinator;
    }

    private static SessionAttempt Start(SessionCoordinator coordinator) =>
        Assert.IsType<SessionAttempt>(coordinator.TryStart(Guid.NewGuid(), authorized: true));

    private static SegmentOpening Prepare(SessionCoordinator coordinator, SessionAttempt attempt)
    {
        Assert.True(coordinator.CompletePreparation(attempt, ready: true, Ready(coordinator)));
        return Opening(coordinator);
    }

    private static SegmentOpening Opening(SessionCoordinator coordinator) =>
        Assert.IsType<SegmentOpening>(coordinator.Snapshot.Opening);

    private static SegmentClosing Closing(SessionCoordinator coordinator) =>
        Assert.IsType<SegmentClosing>(coordinator.Snapshot.Closing);

    private static void CompleteOpening(SessionCoordinator coordinator, SegmentOpening opening) =>
        Assert.True(coordinator.CompleteOpening(opening, SegmentOpenOutcome.Committed, Ready(coordinator)));

    private static void CompleteClosing(SessionCoordinator coordinator) =>
        Assert.True(coordinator.CompleteClosing(Closing(coordinator), confirmed: true));

    private static SessionReadiness Ready(SessionCoordinator coordinator) =>
        new(true, true, true, true, true, true, true, coordinator.Snapshot.ReadinessRevision);

    private sealed class FakeClock : IMeasurementClock
    {
        public long Ticks { get; set; }
        public long GetTimestamp() => Ticks;
        public long GetUtcFileTime() => throw new NotSupportedException();
    }
}
