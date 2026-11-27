namespace MML.Core.Sessions;

public enum SessionState { Idle, Starting, Recording, Paused, Stopping, Completed, Failed, Interrupted }

[Flags]
public enum PauseReason
{
    None = 0,
    Manual = 1,
    WindowsLocked = 2,
    Suspended = 4,
    NeedManualResume = 8,
    AuthorizationUnavailable = 16,
    ContextUnavailable = 32,
    SourceUnavailable = 64,
    StorageUnavailable = 128,
    IndicatorUnavailable = 256
}

public enum StopReason { Operator, UserSwitched, RemoteDisconnected, Failure }

public enum SegmentOpenOutcome { Committed, RetryableFailure, UnresolvedFailure }

public enum ContextEvidence { Unknown, Denied, Verified }

public enum AdmissionDecision { Accepted, Closed, StaleSegment, UnverifiedContext, BeforeActivation, InvalidTimestamp }

public readonly record struct SessionAttempt(Guid SessionId, Guid AttemptId);

public readonly record struct SegmentOpening(SessionAttempt Attempt, Guid SegmentId, long Generation, long StartQpc);

public readonly record struct SegmentClosing(SegmentOpening Segment, long EndQpc, long ClosedAtQpc);

/// <summary>Current checks from the host, scoped to the designated session and desktop.</summary>
public readonly record struct SessionReadiness(
    bool Authorized,
    bool SameWindowsSession,
    bool PermittedDesktop,
    bool PermittedContext,
    bool SourceHealthy,
    bool StorageWritable,
    bool IndicatorReady,
    long Revision);

public readonly record struct SessionSnapshot(
    SessionState State,
    SessionAttempt? Attempt,
    PauseReason PauseReasons,
    bool PreparationPending,
    long ReadinessRevision,
    SegmentOpening? Opening,
    SegmentOpening? Active,
    SegmentClosing? Closing,
    StopReason? StopReason,
    bool CriticalFailure)
{
    public bool CanFinalize => State == SessionState.Stopping &&
        !PreparationPending && Opening is null && Closing is null;
}
