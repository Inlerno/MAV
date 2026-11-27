using MML.Core.Timing;

namespace MML.Core.Sessions;

/// <summary>
/// Serializes session transitions with admission. The host owns resource operations
/// and acknowledges the tickets exposed in the snapshot.
/// </summary>
public sealed class SessionCoordinator(IMeasurementClock clock, long autoResumeWindowTicks)
{
    private const PauseReason ReadinessReasons = PauseReason.AuthorizationUnavailable |
        PauseReason.ContextUnavailable | PauseReason.SourceUnavailable | PauseReason.StorageUnavailable |
        PauseReason.IndicatorUnavailable;

    private readonly object _sync = new();
    private readonly IMeasurementClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly long _autoResumeWindowTicks = autoResumeWindowTicks > 0 ? autoResumeWindowTicks
        : throw new ArgumentOutOfRangeException(nameof(autoResumeWindowTicks));

    private SessionState _state;
    private SessionAttempt? _attempt;
    private PauseReason _reasons;
    private StopReason? _stopReason;
    private bool _criticalFailure;
    private bool _preparationPending;
    private long _generation;
    private long _readinessRevision;
    private SegmentOpening? _opening;
    private bool _openingValid;
    private bool _openingAutomatic;
    private SegmentOpening? _active;
    private long _activeFromQpc;
    private long? _lastAdmittedQpc;
    private long? _previousEndQpc;
    private SegmentClosing? _closing;
    private bool _unlockMayResume;
    private long? _unlockedAt;

    public SessionSnapshot Snapshot
    {
        get
        {
            lock (_sync)
            {
                return new(_state, _attempt, _reasons, _preparationPending, _readinessRevision, _opening, _active, _closing,
                    _stopReason, _criticalFailure);
            }
        }
    }

    public SessionAttempt? TryStart(Guid sessionId, bool authorized)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        lock (_sync)
        {
            if (_state != SessionState.Idle || !authorized)
            {
                return null;
            }

            _attempt = new SessionAttempt(sessionId, Guid.NewGuid());
            _state = SessionState.Starting;
            _preparationPending = true;
            _readinessRevision++;
            return _attempt;
        }
    }

    /// <summary>Ready requires the exclusive lease, durable start marker and prepared resources.</summary>
    public bool CompletePreparation(SessionAttempt attempt, bool ready, SessionReadiness readiness)
    {
        lock (_sync)
        {
            if (!Matches(attempt) || !_preparationPending)
            {
                return false;
            }

            _preparationPending = false;
            if (_state == SessionState.Stopping)
            {
                return true;
            }

            if (!ready)
            {
                BeginStop(StopReason.Failure);
                return true;
            }

            ApplyReadiness(readiness);
            if (_reasons == PauseReason.None)
            {
                RequestOpening(automatic: false);
            }
            else
            {
                _state = SessionState.Paused;
            }

            return true;
        }
    }

    public void Pause(SessionAttempt attempt)
    {
        lock (_sync)
        {
            if (IsLive(attempt))
            {
                CancelAutomaticResume();
                Block(PauseReason.Manual);
            }
        }
    }

    public void Lock(SessionAttempt attempt)
    {
        lock (_sync)
        {
            if (!IsLive(attempt) || Has(PauseReason.WindowsLocked))
            {
                return;
            }

            _unlockMayResume = _state == SessionState.Recording ||
                (InAutoResumeWindow() && (_opening is null || _openingAutomatic));
            _unlockedAt = null;
            Block(PauseReason.WindowsLocked);
        }
    }

    public void Unlock(SessionAttempt attempt)
    {
        lock (_sync)
        {
            if (!IsLive(attempt) || !Has(PauseReason.WindowsLocked))
            {
                return;
            }

            _reasons &= ~PauseReason.WindowsLocked;
            _unlockedAt = _unlockMayResume ? _clock.GetTimestamp() : null;
            _unlockMayResume = false;
            _readinessRevision++;
        }
    }

    public void Suspend(SessionAttempt attempt)
    {
        lock (_sync)
        {
            if (IsLive(attempt))
            {
                CancelAutomaticResume();
                Block(PauseReason.Suspended | PauseReason.NeedManualResume);
            }
        }
    }

    public void Wake(SessionAttempt attempt)
    {
        lock (_sync)
        {
            if (IsLive(attempt) && Has(PauseReason.Suspended))
            {
                _reasons &= ~PauseReason.Suspended;
                _readinessRevision++;
            }
        }
    }

    /// <summary>Reports a negative observation. Readiness is reassessed when requesting or completing an opening.</summary>
    public void BlockForUnavailableResources(SessionAttempt attempt, PauseReason reasons)
    {
        if (reasons == PauseReason.None || (reasons & ~ReadinessReasons) != PauseReason.None)
        {
            throw new ArgumentOutOfRangeException(nameof(reasons));
        }

        lock (_sync)
        {
            if (IsLive(attempt))
            {
                Block(reasons);
            }
        }
    }

    public bool ResumeManually(SessionAttempt attempt, SessionReadiness readiness)
    {
        lock (_sync)
        {
            if (!IsLive(attempt) || !CanRequestOpening())
            {
                return false;
            }

            CancelAutomaticResume();
            ApplyReadiness(readiness);
            const PauseReason operatorReasons = PauseReason.Manual | PauseReason.NeedManualResume;
            if ((_reasons & ~operatorReasons) != PauseReason.None)
            {
                return false;
            }

            _reasons &= ~operatorReasons;
            RequestOpening(automatic: false);
            return true;
        }
    }

    /// <summary>Retries an eligible unlock after a barrier or a temporary readiness failure.</summary>
    public bool RetryUnlock(SessionAttempt attempt, SessionReadiness readiness)
    {
        lock (_sync)
        {
            return IsLive(attempt) && TryAutomaticResume(readiness);
        }
    }

    public bool CompleteOpening(SegmentOpening opening, SegmentOpenOutcome outcome, SessionReadiness readiness)
    {
        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome));
        }

        lock (_sync)
        {
            if (_opening != opening)
            {
                return false;
            }

            var canActivate = _openingValid && (!_openingAutomatic || InAutoResumeWindow());
            _opening = null;
            _openingValid = false;
            _openingAutomatic = false;

            if (outcome == SegmentOpenOutcome.UnresolvedFailure)
            {
                BeginStop(StopReason.Failure);
                return true;
            }

            if (outcome == SegmentOpenOutcome.RetryableFailure)
            {
                if (IsLive(opening.Attempt))
                {
                    Block(PauseReason.StorageUnavailable);
                }

                return true;
            }

            if (canActivate && IsLive(opening.Attempt))
            {
                ApplyReadiness(readiness);
                if (_reasons == PauseReason.None)
                {
                    _activeFromQpc = Math.Max(opening.StartQpc, _clock.GetTimestamp());
                    _lastAdmittedQpc = null;
                    _active = opening;
                    _state = SessionState.Recording;
                    CancelAutomaticResume();
                    return true;
                }
            }

            _closing = new SegmentClosing(opening, opening.StartQpc, _clock.GetTimestamp());
            _previousEndQpc = opening.StartQpc;
            if (IsLive(opening.Attempt))
            {
                _state = SessionState.Paused;
            }

            return true;
        }
    }

    /// <summary>Confirms the source barrier, accepted tail and durable segment closure.</summary>
    public bool CompleteClosing(SegmentClosing closing, bool confirmed)
    {
        lock (_sync)
        {
            if (_closing != closing)
            {
                return false;
            }

            _closing = null;
            if (!confirmed)
            {
                BeginStop(StopReason.Failure);
            }

            return true;
        }
    }

    public void Stop(SessionAttempt attempt, StopReason reason)
    {
        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason));
        }

        lock (_sync)
        {
            if (IsLive(attempt) || (Matches(attempt) && _state == SessionState.Stopping))
            {
                BeginStop(reason);
            }
        }
    }

    /// <summary>Records the outcome after teardown and the terminal commit have been attempted.</summary>
    public bool CompleteStop(SessionAttempt attempt, bool terminalCommitConfirmed)
    {
        lock (_sync)
        {
            if (!Matches(attempt) || _state != SessionState.Stopping || _preparationPending ||
                _opening is not null || _closing is not null)
            {
                return false;
            }

            _criticalFailure |= !terminalCommitConfirmed;
            _state = _criticalFailure ? SessionState.Failed : SessionState.Completed;
            return true;
        }
    }

    /// <summary>The host has found an unclosed durable start after acquiring exclusive access.</summary>
    public bool RecordInterrupted(Guid sessionId)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        lock (_sync)
        {
            if (_state != SessionState.Idle)
            {
                return false;
            }

            _attempt = new SessionAttempt(sessionId, Guid.NewGuid());
            _state = SessionState.Interrupted;
            return true;
        }
    }

    public bool Reset(SessionAttempt attempt)
    {
        lock (_sync)
        {
            if (!Matches(attempt) || _state is not (SessionState.Completed or SessionState.Failed or SessionState.Interrupted))
            {
                return false;
            }

            _state = SessionState.Idle;
            _attempt = null;
            _reasons = PauseReason.None;
            _stopReason = null;
            _criticalFailure = false;
            _generation = 0;
            _previousEndQpc = null;
            return true;
        }
    }

    public AdmissionDecision TryAdmit(SegmentOpening observedIn, long observedQpc, ContextEvidence evidence)
    {
        lock (_sync)
        {
            if (_active is not SegmentOpening active)
            {
                return AdmissionDecision.Closed;
            }

            if (active != observedIn)
            {
                return AdmissionDecision.StaleSegment;
            }

            if (evidence != ContextEvidence.Verified)
            {
                return AdmissionDecision.UnverifiedContext;
            }

            if (observedQpc < _activeFromQpc)
            {
                return AdmissionDecision.BeforeActivation;
            }

            if (observedQpc == long.MaxValue || observedQpc > _clock.GetTimestamp())
            {
                return AdmissionDecision.InvalidTimestamp;
            }

            _lastAdmittedQpc = Math.Max(_lastAdmittedQpc ?? observedQpc, observedQpc);
            return AdmissionDecision.Accepted;
        }
    }

    private bool Matches(SessionAttempt attempt) => _attempt == attempt;

    private bool IsLive(SessionAttempt attempt) => Matches(attempt) &&
        _state is SessionState.Starting or SessionState.Recording or SessionState.Paused;

    private bool Has(PauseReason reason) => (_reasons & reason) != PauseReason.None;

    private bool CanRequestOpening() => _state == SessionState.Paused && !_preparationPending &&
        _opening is null && _closing is null;

    private bool InAutoResumeWindow()
    {
        if (_unlockedAt is not long started)
        {
            return false;
        }

        var age = (Int128)_clock.GetTimestamp() - started;
        return age >= 0 && age <= _autoResumeWindowTicks;
    }

    private void CancelAutomaticResume()
    {
        _unlockMayResume = false;
        _unlockedAt = null;
    }

    private bool TryAutomaticResume(SessionReadiness readiness)
    {
        if (!InAutoResumeWindow() || !CanRequestOpening())
        {
            return false;
        }

        ApplyReadiness(readiness);
        if (_reasons != PauseReason.None)
        {
            return false;
        }

        RequestOpening(automatic: true);
        return true;
    }

    private void ApplyReadiness(SessionReadiness readiness)
    {
        if (readiness.Revision != _readinessRevision)
        {
            _reasons |= PauseReason.ContextUnavailable;
            return;
        }

        _reasons &= ~ReadinessReasons;
        if (!readiness.Authorized)
        {
            _reasons |= PauseReason.AuthorizationUnavailable;
        }
        if (!readiness.SameWindowsSession || !readiness.PermittedDesktop || !readiness.PermittedContext)
        {
            _reasons |= PauseReason.ContextUnavailable;
        }
        if (!readiness.SourceHealthy)
        {
            _reasons |= PauseReason.SourceUnavailable;
        }
        if (!readiness.StorageWritable)
        {
            _reasons |= PauseReason.StorageUnavailable;
        }
        if (!readiness.IndicatorReady)
        {
            _reasons |= PauseReason.IndicatorUnavailable;
        }
        if ((_reasons & ReadinessReasons) != PauseReason.None)
        {
            _readinessRevision++;
        }
    }

    private void RequestOpening(bool automatic)
    {
        var now = _clock.GetTimestamp();
        var start = Math.Max(now, _previousEndQpc ?? now);
        _opening = new SegmentOpening(_attempt!.Value, Guid.NewGuid(), ++_generation, start);
        _openingValid = true;
        _openingAutomatic = automatic;
        _readinessRevision++;
    }

    private void Block(PauseReason reasons)
    {
        _reasons |= reasons;
        CloseAdmission();
        _state = SessionState.Paused;
    }

    private void BeginStop(StopReason reason)
    {
        _stopReason ??= reason;
        _criticalFailure |= reason == StopReason.Failure;
        CancelAutomaticResume();
        CloseAdmission();
        _state = SessionState.Stopping;
    }

    private void CloseAdmission()
    {
        _readinessRevision++;
        _openingValid = false;
        if (_active is SegmentOpening segment)
        {
            _active = null;
            // Preserve admitted observations on the exact tick of the closing transition.
            // EndQpc is the exclusive integer bound, not an extra clock reading.
            var closedAt = _clock.GetTimestamp();
            var now = Math.Max(segment.StartQpc, closedAt);
            var end = _lastAdmittedQpc is long last ? Math.Max(now, last + 1) : now;
            _closing = new SegmentClosing(segment, end, closedAt);
            _previousEndQpc = end;
        }
    }
}
