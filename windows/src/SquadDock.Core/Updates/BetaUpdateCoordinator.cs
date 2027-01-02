// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

/// <summary>Exclusively owned, disposable unprivileged staging object. The
/// production implementation must create a new ordinary private temporary file
/// and delete only that exact object on disposal; no executable path is exposed.</summary>
public interface IBetaUpdateCandidate : IDisposable
{
    Stream Content { get; }
}
public enum BetaCoordinatorState { NoCheckYet, Checking, NoNewRelease, VerifiedCandidate, AwaitingUac, ProtectedReady, ExitIntentAccepted, Cancelled, Failed }
public enum BetaHelperOutcome { ProtectedReady, UacDenied, Rejected, Unconfirmed }
/// <summary>Future authenticated helper connection and protected staged lease.
/// Abort discards the candidate and cannot force a client to close. Confirmation
/// only allows the helper to WAIT for voluntary exit and reverify maintenance;
/// it is not permission to force exit or immediately execute.</summary>
public interface IBetaProtectedHandoffLease : IAsyncDisposable
{
    BetaHelperOutcome Outcome { get; }
    Task<bool> ConfirmWaitForVoluntaryExitAsync(CancellationToken ct);
    Task<bool> CommitExitIntentAsync(CancellationToken ct);
    Task AbortAsync(CancellationToken ct);
}
public enum BetaCoordinatorResult { Unavailable, OptedOut, Deferred, Busy, NoNewRelease, VerifiedCandidate, AwaitingUserConsent, AwaitingExitIntent, VoluntaryExitAllowed, Cancelled, Failed }

/// <summary>Unwired coordinator for future compiled trust + protected helper.
/// Delegates are injected by an independently verified bootstrap; this class
/// performs no OS process launch, elevation, exit, retry, registry or network
/// by itself. A protected helper must independently authenticate original bytes,
/// journal state, actual participants/maintenance and UAC before any install.</summary>
public sealed class BetaUpdateCoordinator(
    Func<BetaUpdateRunSnapshot> observe,
    Func<ProtectedBetaInstallState> readProtectedState,
    Func<IBetaUpdateCandidate> makeCandidate,
    Func<bool, Func<ProtectedBetaInstallState>, Stream, CancellationToken, Task<StagedBetaRelease?>> discover,
    Func<StagedBetaRelease, Stream, CancellationToken, Task<IBetaProtectedHandoffLease>> requestProtectedHandoff) : IAsyncDisposable
{
    private readonly SemaphoreSlim _single = new(1,1);
    private readonly object _gate = new();
    private CancellationTokenSource? _active;
    private IBetaUpdateCandidate? _candidate;
    private StagedBetaRelease? _release;
    private IBetaProtectedHandoffLease? _lease;
    private bool _finalExitIntentAccepted;
    private BetaCoordinatorState _state = BetaCoordinatorState.NoCheckYet;
    private bool _disposed;
    public BetaCoordinatorState State { get { lock (_gate) return _state; } }
    private void SetState(BetaCoordinatorState state) { lock (_gate) _state = state; }
    private BetaUpdateRunDecision Decide(BetaUpdateProgress progress)
    {
        try { return BetaUpdateRunPolicy.Evaluate(observe() with { Progress = progress }); }
        catch (Exception) { return BetaUpdateRunDecision.BlockedUnconfirmed; }
    }
    private static BetaCoordinatorResult Map(BetaUpdateRunDecision decision) => decision switch
    {
        BetaUpdateRunDecision.Unavailable => BetaCoordinatorResult.Unavailable,
        BetaUpdateRunDecision.OptedOut => BetaCoordinatorResult.OptedOut,
        BetaUpdateRunDecision.Cancelled => BetaCoordinatorResult.Cancelled,
        BetaUpdateRunDecision.BlockedUnconfirmed => BetaCoordinatorResult.Failed,
        _ => BetaCoordinatorResult.Deferred
    };
    private void DiscardCandidate()
    {
        _release = null;
        var candidate = _candidate; _candidate = null;
        try { candidate?.Dispose(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    private async Task EndLeaseAsync(bool abort)
    {
        var lease = _lease; _lease = null; _finalExitIntentAccepted = false;
        if (lease is null) return;
        try
        {
            if (abort)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await lease.AbortAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception) { /* helper must fail closed on missing/failed confirmation */ }
        finally { try { await lease.DisposeAsync().ConfigureAwait(false); } catch (Exception) { } }
    }
    private CancellationTokenSource Begin(CancellationToken ct)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _active = CancellationTokenSource.CreateLinkedTokenSource(ct);
            return _active;
        }
    }
    private void End(CancellationTokenSource active)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_active, active)) _active = null;
            active.Dispose();
        }
    }
    // The future UI calls this when voice, capture, opt-in, window maintenance
    // or other observed activity changes; cancellation never terminates a client.
    public void ObserveActivityChanged()
    {
        lock (_gate)
        {
            if (_active is null) return;
            BetaUpdateProgress progress = _state is BetaCoordinatorState.AwaitingUac or BetaCoordinatorState.ProtectedReady or BetaCoordinatorState.ExitIntentAccepted ? BetaUpdateProgress.AwaitingUac : BetaUpdateProgress.CheckingOrStaging;
            var decision = Decide(progress);
            if (decision is not (BetaUpdateRunDecision.InProgress or BetaUpdateRunDecision.AwaitingUac)) _active.Cancel();
        }
    }
    public async Task<BetaCoordinatorResult> CheckAndStageWhenIdleAsync(CancellationToken ct = default)
    {
        if (!await _single.WaitAsync(0, ct).ConfigureAwait(false)) return BetaCoordinatorResult.Busy;
        CancellationTokenSource? active = null;
        try
        {
            if (State != BetaCoordinatorState.NoCheckYet) return State switch
            {
                BetaCoordinatorState.NoNewRelease => BetaCoordinatorResult.NoNewRelease,
                BetaCoordinatorState.VerifiedCandidate => BetaCoordinatorResult.VerifiedCandidate,
                BetaCoordinatorState.Cancelled => BetaCoordinatorResult.Cancelled,
                _ => BetaCoordinatorResult.Failed
            };
            var initial = Decide(BetaUpdateProgress.NoCheckYet);
            if (initial != BetaUpdateRunDecision.IdleCheckAllowed) return Map(initial);
            active = Begin(ct); SetState(BetaCoordinatorState.Checking);
            _candidate = makeCandidate();
            // Reevaluate idle and opt-in each time discovery rereads protected state,
            // including immediately before installer download and afterward.
            ProtectedBetaInstallState ReadCurrent()
            {
                if (Decide(BetaUpdateProgress.CheckingOrStaging) != BetaUpdateRunDecision.InProgress)
                {
                    active.Cancel(); active.Token.ThrowIfCancellationRequested();
                }
                return readProtectedState();
            }
            var result = await discover(true, ReadCurrent, _candidate.Content, active.Token).ConfigureAwait(false);
            active.Token.ThrowIfCancellationRequested();
            if (Decide(BetaUpdateProgress.CheckingOrStaging) != BetaUpdateRunDecision.InProgress)
            {
                active.Cancel(); active.Token.ThrowIfCancellationRequested();
            }
            if (result is null)
            { DiscardCandidate(); SetState(BetaCoordinatorState.NoNewRelease); return BetaCoordinatorResult.NoNewRelease; }
            if (_candidate.Content.Length != result.Verified.Installer.Size || _candidate.Content.Position != 0)
                throw new InvalidDataException("Invalid verified candidate stream.");
            _release = result; SetState(BetaCoordinatorState.VerifiedCandidate);
            return BetaCoordinatorResult.VerifiedCandidate;
        }
        catch (OperationCanceledException)
        { DiscardCandidate(); SetState(BetaCoordinatorState.Cancelled); return BetaCoordinatorResult.Cancelled; }
        catch (Exception)
        { DiscardCandidate(); SetState(BetaCoordinatorState.Failed); return BetaCoordinatorResult.Failed; }
        finally { if (active is not null) End(active); _single.Release(); }
    }
    /// <summary>Request the future normal UAC helper only with an affirmative
    /// user-facing update authorization (the opt-in alone is not UAC consent).
    /// It must return ProtectedReady only after protected byte copy, independent
    /// signature/closure expectation and current protected-state reads/reverification.
    /// Durable journal Stage needs all clients stopped and occurs after actual exit.
    /// No exit or restart happens here, and an unconfirmed outcome is terminal.</summary>
    public async Task<BetaCoordinatorResult> HandoffWhenIdleAsync(bool userFacingUpdateAuthorization, CancellationToken ct = default)
    {
        if (!await _single.WaitAsync(0, ct).ConfigureAwait(false)) return BetaCoordinatorResult.Busy;
        CancellationTokenSource? active = null;
        try
        {
            if (State != BetaCoordinatorState.VerifiedCandidate || _candidate is null || _release is null)
                return BetaCoordinatorResult.Failed;
            var initial = Decide(BetaUpdateProgress.InstallerVerified);
            if (initial != BetaUpdateRunDecision.VerifiedReadyAwaitingUser)
            {
                if (initial is BetaUpdateRunDecision.OptedOut or BetaUpdateRunDecision.Cancelled or BetaUpdateRunDecision.Unavailable)
                { DiscardCandidate(); SetState(BetaCoordinatorState.Cancelled); }
                return Map(initial);
            }
            if (!userFacingUpdateAuthorization) return BetaCoordinatorResult.AwaitingUserConsent;
            active = Begin(ct); SetState(BetaCoordinatorState.AwaitingUac);
            _lease = await requestProtectedHandoff(_release, _candidate.Content, active.Token).ConfigureAwait(false);
            active.Token.ThrowIfCancellationRequested();
            DiscardCandidate();
            var outcome = _lease.Outcome;
            if (outcome != BetaHelperOutcome.ProtectedReady)
            {
                await EndLeaseAsync(abort: true).ConfigureAwait(false);
                SetState(outcome == BetaHelperOutcome.UacDenied ? BetaCoordinatorState.Cancelled : BetaCoordinatorState.Failed);
                return outcome == BetaHelperOutcome.UacDenied ? BetaCoordinatorResult.Cancelled : BetaCoordinatorResult.Failed;
            }
            if (Decide(BetaUpdateProgress.AwaitingUac) != BetaUpdateRunDecision.AwaitingUac)
            {
                active.Cancel(); await EndLeaseAsync(abort: true).ConfigureAwait(false); SetState(BetaCoordinatorState.Cancelled);
                return BetaCoordinatorResult.Cancelled;
            }
            bool waitAccepted = await _lease.ConfirmWaitForVoluntaryExitAsync(active.Token).ConfigureAwait(false);
            if (!waitAccepted || active.IsCancellationRequested || Decide(BetaUpdateProgress.AwaitingUac) != BetaUpdateRunDecision.AwaitingUac)
            {
                await EndLeaseAsync(abort: true).ConfigureAwait(false); SetState(BetaCoordinatorState.Cancelled);
                return BetaCoordinatorResult.Cancelled;
            }
            SetState(BetaCoordinatorState.ProtectedReady);
            return BetaCoordinatorResult.AwaitingExitIntent;
        }
        catch (OperationCanceledException)
        { DiscardCandidate(); await EndLeaseAsync(abort: true).ConfigureAwait(false); SetState(BetaCoordinatorState.Cancelled); return BetaCoordinatorResult.Cancelled; }
        catch (Exception)
        { DiscardCandidate(); await EndLeaseAsync(abort: true).ConfigureAwait(false); SetState(BetaCoordinatorState.Failed); return BetaCoordinatorResult.Failed; }
        finally { if (active is not null) End(active); _single.Release(); }
    }
    /// <summary>Only the explicit final user-facing voluntary shutdown path
    /// calls this after WaitAccepted, immediately before normal app exit. Generic
    /// close/dispose does not commit intent. The helper independently accepts
    /// final intent, then still waits for the actual held normal process to exit.
    /// This result never authorizes installer execution.</summary>
    public async Task<BetaCoordinatorResult> CompleteVoluntaryExitAsync(bool explicitFinalExitIntent,CancellationToken ct=default)
    {
        if(!await _single.WaitAsync(0,ct).ConfigureAwait(false)) return BetaCoordinatorResult.Busy;
        CancellationTokenSource? active=null;
        try
        {
            if(State!=BetaCoordinatorState.ProtectedReady || _lease is null) return BetaCoordinatorResult.Failed;
            if(!explicitFinalExitIntent) return BetaCoordinatorResult.AwaitingExitIntent;
            if(Decide(BetaUpdateProgress.AwaitingUac)!=BetaUpdateRunDecision.AwaitingUac)
            {
                await EndLeaseAsync(abort:true).ConfigureAwait(false); SetState(BetaCoordinatorState.Cancelled); return BetaCoordinatorResult.Cancelled;
            }
            active=Begin(ct);
            _finalExitIntentAccepted=await _lease.CommitExitIntentAsync(active.Token).ConfigureAwait(false);
            if(!_finalExitIntentAccepted || active.IsCancellationRequested || Decide(BetaUpdateProgress.AwaitingUac)!=BetaUpdateRunDecision.AwaitingUac)
            {
                await EndLeaseAsync(abort:true).ConfigureAwait(false); SetState(BetaCoordinatorState.Cancelled); return BetaCoordinatorResult.Cancelled;
            }
            SetState(BetaCoordinatorState.ExitIntentAccepted); return BetaCoordinatorResult.VoluntaryExitAllowed;
        }
        catch(OperationCanceledException)
        { await EndLeaseAsync(abort:true).ConfigureAwait(false); SetState(BetaCoordinatorState.Cancelled); return BetaCoordinatorResult.Cancelled; }
        catch(Exception)
        { await EndLeaseAsync(abort:true).ConfigureAwait(false); SetState(BetaCoordinatorState.Failed); return BetaCoordinatorResult.Failed; }
        finally { if(active is not null) End(active); _single.Release(); }
    }

    /// <summary>Called by the UI if activity/opt-in changes before its actual
    /// voluntary exit. The helper also independently waits for all clients and
    /// never forces exit or installs while the app remains running.</summary>
    public async Task RevokeIfNoLongerIdleAsync()
    {
        ObserveActivityChanged();
        await _single.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_lease is not null && Decide(BetaUpdateProgress.AwaitingUac) != BetaUpdateRunDecision.AwaitingUac)
            {
                await EndLeaseAsync(abort: true).ConfigureAwait(false);
                SetState(BetaCoordinatorState.Cancelled);
            }
        }
        finally { _single.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return; _disposed = true; _active?.Cancel();
        }
        await _single.WaitAsync().ConfigureAwait(false);
        try { DiscardCandidate(); bool abort = !_finalExitIntentAccepted || Decide(BetaUpdateProgress.AwaitingUac) != BetaUpdateRunDecision.AwaitingUac; await EndLeaseAsync(abort).ConfigureAwait(false); SetState(BetaCoordinatorState.Cancelled); }
        finally { _single.Release(); }
    }
}
