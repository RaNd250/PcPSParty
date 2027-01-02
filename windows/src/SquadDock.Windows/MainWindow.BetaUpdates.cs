// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SquadDock.Core.Updates;
using SquadDock.Windows.Desktop;

namespace SquadDock.Windows;

public sealed partial class MainWindow
{
    // All mutable UI fields live only on the dispatcher. Background updater
    // receives immutable observations with monotonic freshness, never XAML or
    // native bridge access. Protected runtime independently proves machine side.
    private sealed record BetaUiObservation(BetaGuiActivity Activity,long PollTimestamp,BetaUpdateBootstrapState Bootstrap);
    private sealed record BetaUiSession(bool SignedIn,string? Identity,long? MessagingSession);
    private BetaUiObservation? _betaObservation;
    private BetaUiSession? _betaSession;
    private readonly DispatcherTimer _betaTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    private WindowsBetaNormalRuntime? _betaRuntime;
    private CancellationTokenSource? _betaAttemptCancellation;
    private bool _betaUiInitialized,_betaStarted,_betaCancelled,_betaWorkRunning,_betaConsentBusy,_betaFinalizing,_betaExitAuthorized,_initialBridgeRefreshPending;
    private int _betaOtherDialogDepth;
    private long _betaConfirmedPollTimestamp,_betaExitReceiptTimestamp;

    private void InitializeBetaGuiLifecycle()
    {
#if SQUADDOCK_QA_FIXTURE
        return; // fixture never discovers, contacts GitHub or launches helper
#else
        if(CompiledBetaReleaseKeySpki.IsEmpty) return; // current production build
        _betaUiInitialized=true;
        AppWindow.Changed+=(_,_)=>{if(DispatcherQueue.HasThreadAccess)PublishBetaGuiSnapshot();else DispatcherQueue.TryEnqueue(PublishBetaGuiSnapshot);};
        _betaTimer.Tick+=async (_,_)=>await BetaGuiTickAsync();
        _betaTimer.Start();
        DispatcherQueue.TryEnqueue(async ()=>await RefreshBetaBootstrapAsync());
#endif
    }

    private async Task RefreshBetaBootstrapAsync()
    {
        if(!_betaUiInitialized||_windowClosed) return;
        byte[] key=CompiledBetaReleaseKeySpki.ToArray();
        var enrollment=await Task.Run(()=>ProtectedBetaDiscoveryReader.TryReadEnrollment(key));
        if(_windowClosed) return;
        var preference=new BetaUpdatePreference(_betaPreferencePath);
        _betaUpdateBootstrap=BetaUpdateBootstrapPolicy.Evaluate(key,enrollment is not null,preference.StorageAvailable);
        _betaUpdatePreference=new BetaUpdatePreference(_betaPreferencePath,_betaUpdateBootstrap==BetaUpdateBootstrapState.Ready);
        // Durable protected opt-out overrides any stale local marker.
        if(enrollment is not null&&!enrollment.State.BetaUpdatesOptedIn)_betaUpdatePreference.TrySet(false);
        RefreshAutomaticBetaUpdatesUi();
        PublishBetaGuiSnapshot();
    }

    private bool BetaWindowVisible()
    {
        try{return AppWindow.IsVisible && (AppWindow.Presenter is not OverlappedPresenter p || p.State!=OverlappedPresenterState.Minimized);}
        catch(Exception){return false;}
    }
    private BetaUiSession CaptureBetaSession()=>new(_accountViewModel.IsSignedIn,
        _accountViewModel.IsSignedIn?_accountViewModel.Identity?.OnlineId:null,
        _accountViewModel.IsSignedIn&&_conversationBridge?.IsMessagingAvailable==true?_conversationBridge.ConversationSession:null);

    private void RecordBetaConfirmedPoll()
    {
        if(!_betaUiInitialized)return;
        _betaConfirmedPollTimestamp=_accountViewModel.StatusKnown&&_partyViewModel.StatusKnown&&
            _accountViewModel.IsSignedIn==_partyViewModel.StatusSignedIn?Stopwatch.GetTimestamp():0;
    }
    private void PublishBetaGuiSnapshot()
    {
        if(!_betaUiInitialized||_windowClosed||_accountViewModel is null||_partyViewModel is null)return;
        var session=CaptureBetaSession();
        bool accountKnown=_accountViewModel.IsBridgeAvailable&&_accountViewModel.StatusKnown&&
            (!session.SignedIn||(!string.IsNullOrWhiteSpace(session.Identity)&&
                (_conversationBridge?.IsMessagingAvailable!=true||session.MessagingSession is not null)));
        bool activeParty=_partyViewModel.InParty||_partyViewModel.IsLive||_partyViewModel.AwaitingParty||
            _partyViewModel.IsMicrophoneEnabled||_partyViewModel.Stage is "joining" or "connecting" or "live" or "leaving";
        // Routine account/friends/read polling keeps status fresh during
        // downloads; it is not user activity. Final exit separately requires
        // every pending read finished before freezing polling.
        bool userBusy=_initialBridgeRefreshPending||_operation||_localAudioTest||_partyViewModel.IsBusy||_accountViewModel.IsQrSignInActive||_loginTracked||
            _conversationViewModel.IsSending||(_conversationViewModel.IsBusy&&!_conversationPolling)||
            !string.IsNullOrWhiteSpace(ConversationInput.Text)||_checkingUpdate||_betaConsentBusy;
        bool dialogBusy=_recordConsentOpen||_singleInviteDialogOpen||_betaOtherDialogDepth!=0;
        var activity=new BetaGuiActivity(BetaWindowVisible(),_windowClosed||_betaCancelled,
            _betaUpdatePreference.Enabled&&!_betaConsentBusy,accountKnown,_partyViewModel.IsBridgeAvailable&&_partyViewModel.StatusKnown&&(!session.SignedIn||_partyViewModel.PartyAvailable),
            _accountViewModel.IsSignedIn==_partyViewModel.StatusSignedIn,_partyViewModel.UpdateIdleKnown,
            activeParty,_audio is not null,_audio?.UpdateAudioIdle==true,userBusy,dialogBusy,
            _betaSession is null||_betaSession==session,TimeSpan.Zero);
        Volatile.Write(ref _betaObservation,new BetaUiObservation(activity,_betaConfirmedPollTimestamp,_betaUpdateBootstrap));
        if(_betaStarted&&(_betaRuntime is not null||_betaWorkRunning)&&!_betaExitAuthorized&&!BetaGuiActivityPolicy.LocallyIdle(ReadBetaGuiSnapshot()))CancelBetaGuiAttempt();
    }
    private BetaUpdateRunSnapshot ReadBetaGuiSnapshot()
    {
        var current=Volatile.Read(ref _betaObservation);
        if(current is null)return new(){Bootstrap=BetaUpdateBootstrapState.ProtectedHelperUnavailable};
        TimeSpan elapsed=current.PollTimestamp==0?TimeSpan.MaxValue:Stopwatch.GetElapsedTime(current.PollTimestamp);
        return BetaGuiActivityPolicy.Project(current.Activity with{SinceConfirmedPoll=elapsed},current.Bootstrap);
    }

    private async Task BetaGuiTickAsync()
    {
        if(!_betaUiInitialized||_windowClosed||_betaFinalizing)return;
        if(_betaExitReceiptTimestamp!=0&&Stopwatch.GetElapsedTime(_betaExitReceiptTimestamp)>=TimeSpan.FromSeconds(35))
        {
            _betaExitReceiptTimestamp=0;
            AutomaticBetaUpdatesStatus.Text="Update cancelled. You can close Squadock normally.";
        }
        PublishBetaGuiSnapshot();
        if(_betaStarted||_betaWorkRunning||_betaCancelled||_betaConsentBusy||
            !BetaGuiActivityPolicy.LocallyIdle(ReadBetaGuiSnapshot()))return;
        _betaStarted=true;_betaWorkRunning=true;_betaSession=CaptureBetaSession();
        _betaAttemptCancellation=new CancellationTokenSource();
        var ct=_betaAttemptCancellation.Token;
        try
        {
            PublishBetaGuiSnapshot();
            byte[] key=CompiledBetaReleaseKeySpki.ToArray();
            AutomaticBetaUpdatesStatus.Text="Checking for a verified beta update…";
            _betaRuntime=await Task.Run(()=>WindowsBetaNormalRuntime.TryCreate(key,ReadBetaGuiSnapshot),ct);
            if(_betaRuntime is null||ct.IsCancellationRequested){CancelBetaGuiAttempt();return;}
            var runtime=_betaRuntime;
            var result=await Task.Run(()=>runtime.Coordinator.CheckAndStageWhenIdleAsync(ct),ct);
            PublishBetaGuiSnapshot();
            if(result==BetaCoordinatorResult.VerifiedCandidate&&!ct.IsCancellationRequested&&BetaGuiActivityPolicy.LocallyIdle(ReadBetaGuiSnapshot()))
            {
                AutomaticBetaUpdatesStatus.Text="Verified beta ready. Installation requires your approval and a safe voluntary exit.";
                InstallVerifiedBetaButton.Visibility=Visibility.Visible;InstallVerifiedBetaButton.IsEnabled=true;
            }
            else
            {
                AutomaticBetaUpdatesStatus.Text=result==BetaCoordinatorResult.NoNewRelease?"No newer verified beta available.":"Verified beta check deferred or cancelled. No installation was started.";
                await DisposeBetaRuntimeAsync();
            }
        }
        catch(Exception){CancelBetaGuiAttempt();await DisposeBetaRuntimeAsync();}
        finally{_betaWorkRunning=false;if(_betaCancelled)await DisposeBetaRuntimeAsync();}
    }

    private void CancelBetaGuiAttempt()
    {
        if(!_betaUiInitialized||!_betaStarted||_betaExitAuthorized)return;
        _betaCancelled=true;
        var old=Volatile.Read(ref _betaObservation);
        if(old is not null)Volatile.Write(ref _betaObservation,old with{Activity=old.Activity with{ClosingOrCancelled=true}});
        try{_betaAttemptCancellation?.Cancel();}catch(ObjectDisposedException){}
        if(!_windowClosed)
        {
            InstallVerifiedBetaButton.IsEnabled=false;InstallVerifiedBetaButton.Visibility=Visibility.Collapsed;
            AutomaticBetaUpdatesStatus.Text="Verified beta update cancelled or deferred. No forced exit or automatic retry.";
        }
        // Active coordinator receives immediate cancellation. Discard candidate
        // or abort lease asynchronously; don't hash protected files on UI thread.
        if(!_betaWorkRunning&&!_betaFinalizing) _=DisposeBetaRuntimeAsync();
    }

    private async Task DisposeBetaRuntimeAsync()
    {
        var runtime=_betaRuntime;_betaRuntime=null;
        if(runtime is not null){try{await Task.Run(async()=>await runtime.DisposeAsync());}catch(Exception){}}
    }

    private async Task<ContentDialogResult> ShowBetaTrackedDialogAsync(ContentDialog dialog)
    {
        _betaOtherDialogDepth++;PublishBetaGuiSnapshot();
        try{return await dialog.ShowAsync();}
        finally{_betaOtherDialogDepth--;PublishBetaGuiSnapshot();}
    }
    private async Task<bool> ConfirmBetaAsync(string title,string text,string button)
    {
        try
        {
            var dialog=new ContentDialog{XamlRoot=Nav.XamlRoot,Title=title,Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap},
                PrimaryButtonText=button,CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
            return await dialog.ShowAsync()==ContentDialogResult.Primary;
        }
        catch(Exception){return false;}
    }

    internal async Task TrackInitialBridgeRefreshAsync()
    {
        _initialBridgeRefreshPending=true;PublishBetaGuiSnapshot();
        try{await Task.WhenAll(_accountViewModel.RefreshAsync(),_partyViewModel.RefreshAsync());}
        catch(Exception){}
        finally{_initialBridgeRefreshPending=false;PublishBetaGuiSnapshot();}
    }

    private bool BetaFinalReadsClear()=>!_initialBridgeRefreshPending&&!_polling&&!_conversationPolling&&!_conversationViewModel.IsBusy&&
        !_friendsViewModel.IsRefreshingFriends&&!_friendsViewModel.IsRefreshingInvitations&&!_partyViewModel.IsBusy&&
        !_operation&&!_localAudioTest&&!_recordConsentOpen&&!_singleInviteDialogOpen&&_betaOtherDialogDepth==0;

    private async void InstallVerifiedBeta_Click(object sender,RoutedEventArgs e)
    {
        var runtime=_betaRuntime;
        if(runtime is null||_betaWorkRunning||_betaCancelled||runtime.Coordinator.State!=BetaCoordinatorState.VerifiedCandidate)return;
        _betaWorkRunning=true;InstallVerifiedBetaButton.IsEnabled=false;
        var ct=_betaAttemptCancellation?.Token??new CancellationToken(true);
        bool receiptAccepted=false;
        try
        {
            if(!await ConfirmBetaAsync("Install verified beta?","The exact downloaded installer has been verified. Windows will request approval; Squadock will remain open until you explicitly approve its safe exit.","Continue to Windows approval")){CancelBetaGuiAttempt();return;}
            PublishBetaGuiSnapshot();
            if(!BetaGuiActivityPolicy.LocallyIdle(ReadBetaGuiSnapshot())){CancelBetaGuiAttempt();return;}
            AutomaticBetaUpdatesStatus.Text="Waiting for normal Windows approval…";
            var handoff=await Task.Run(()=>runtime.Coordinator.HandoffWhenIdleAsync(true,ct),ct);
            if(handoff!=BetaCoordinatorResult.AwaitingExitIntent){CancelBetaGuiAttempt();return;}
            if(!await ConfirmBetaAsync("Exit for verified update?","The protected helper is ready. Exit Squadock only if you are finished with this session. No party or recording will be interrupted; you can open it normally after installation.","Exit and update")){CancelBetaGuiAttempt();return;}
            // Wait briefly for ordinary pending reads, never cancel a send or
            // force a voice/recording operation. Stop scheduling new reads.
            _betaFinalizing=true;_partyTimer.Stop();_conversationTimer.Stop();_controllerTimer.Stop();_approvalTimer.Stop();_betaTimer.Stop();
            Nav.IsEnabled=false;MainRoot.IsHitTestVisible=false;
            var wait=Stopwatch.StartNew();
            while(!BetaFinalReadsClear()&&wait.Elapsed<TimeSpan.FromSeconds(2)&&!ct.IsCancellationRequested)await Task.Delay(50);
            PublishBetaGuiSnapshot();
            if(!BetaFinalReadsClear()||!BetaGuiActivityPolicy.LocallyIdle(ReadBetaGuiSnapshot())){CancelBetaGuiAttempt();return;}
            // From this point a receipt could be transmitted even if the
            // operation later reports failure. Keep the process alive on
            // ambiguous cancellation until the bounded helper exit window.
            _betaExitReceiptTimestamp=Stopwatch.GetTimestamp();
            var exit=await Task.Run(()=>runtime.Coordinator.CompleteVoluntaryExitAsync(true,ct),ct);
            receiptAccepted=exit==BetaCoordinatorResult.VoluntaryExitAllowed;
            _betaExitReceiptTimestamp=Stopwatch.GetTimestamp();
            PublishBetaGuiSnapshot();
            if(!receiptAccepted||!BetaGuiActivityPolicy.LocallyIdle(ReadBetaGuiSnapshot())){CancelBetaGuiAttempt();return;}
            // Keep the live snapshot idle while disposing: generic Dispose
            // otherwise aborts. The final receipt was explicitly sent.
            await DisposeBetaRuntimeAsync();
            PublishBetaGuiSnapshot();
            if(!BetaGuiActivityPolicy.LocallyIdle(ReadBetaGuiSnapshot())||!BetaFinalReadsClear()){CancelBetaGuiAttempt();return;}
            _betaExitAuthorized=true;_reallyClose=true;
            Close(); // ordinary app-owned graceful close, never force terminate
        }
        catch(Exception){CancelBetaGuiAttempt();}
        finally
        {
            _betaWorkRunning=false;
            if(!_betaExitAuthorized)
            {
                CancelBetaGuiAttempt();await DisposeBetaRuntimeAsync();
                // The final operation could have sent a receipt at its last
                // await even if its caller observed cancellation or exception.
                // Measure the conservative hold from after cleanup, not its start.
                if(_betaExitReceiptTimestamp!=0)_betaExitReceiptTimestamp=Stopwatch.GetTimestamp();
                _betaFinalizing=false;
                if(!_windowClosed)
                {
                    Nav.IsEnabled=true;MainRoot.IsHitTestVisible=true;
                    _partyTimer.Start();_conversationTimer.Start();_controllerTimer.Start();_betaTimer.Start();
                    if(_accountViewModel.IsQrSignInActive)_approvalTimer.Start();
                    // If the pipe closed cleanly after receipt but local
                    // state changed, remain open until helper's 30s exit
                    // window expires rather than accidentally authorize exit.
                    if(_betaExitReceiptTimestamp!=0)AutomaticBetaUpdatesStatus.Text="Update cancelled. Waiting for the helper's exit window to expire; Squadock stays open.";
                }
            }
        }
    }
    private bool HandleBetaWindowClosing()
    {
        if(!_betaUiInitialized||_betaExitAuthorized)return false;
        if(_betaFinalizing || (_betaExitReceiptTimestamp!=0&&Stopwatch.GetElapsedTime(_betaExitReceiptTimestamp)<TimeSpan.FromSeconds(35)))
        { CancelBetaGuiAttempt();return true; }
        return false;
    }
    private void CloseBetaGuiLifecycle()
    {
        if(!_betaUiInitialized)return;
        _betaTimer.Stop();
        if(!_betaExitAuthorized)CancelBetaGuiAttempt();
        _=DisposeBetaRuntimeAsync();
    }

    private async Task ChangeProtectedBetaConsentAsync(bool desired)
    {
        if(!_betaUiInitialized||_windowClosed||_betaConsentBusy||_betaUpdateBootstrap!=BetaUpdateBootstrapState.Ready||
            !_betaUpdatePreference.StorageAvailable){RefreshAutomaticBetaUpdatesUi();return;}
        if(desired&&_betaWorkRunning){RefreshAutomaticBetaUpdatesUi();AutomaticBetaUpdatesStatus.Text="Wait for the cancelled update check to finish before enabling again.";return;}
        _betaConsentBusy=true;AutomaticBetaUpdatesCheck.IsEnabled=false;
        // Never set local true before the independently protected write/readback.
        // Opt-out suppresses local staging immediately, even if UAC is denied.
        bool localOff=_betaUpdatePreference.TrySet(false);
        CancelBetaGuiAttempt();PublishBetaGuiSnapshot();
        try
        {
            await DisposeBetaRuntimeAsync();
            byte[] key=CompiledBetaReleaseKeySpki.ToArray();
            if(!localOff){AutomaticBetaUpdatesStatus.Text="Could not safely disable the local preference; update cancelled.";return;}
            var outcome=await Task.Run(()=>WindowsBetaConsentClient.RequestAsync(key,desired,_updateLifetime.Token));
            if(_windowClosed)return;
            bool committed=outcome is BetaConsentOutcome.Committed or BetaConsentOutcome.AlreadySet;
            var protectedState=await Task.Run(()=>ProtectedBetaDiscoveryReader.TryReadEnrollment(key));
            bool verified=committed&&protectedState is not null&&protectedState.State.BetaUpdatesOptedIn==desired;
            if(desired&&verified&&_betaUpdatePreference.TrySet(true))
            {
                _betaCancelled=false;_betaStarted=false;_betaSession=null;
                _betaAttemptCancellation?.Dispose();_betaAttemptCancellation=null;
            }
            RefreshAutomaticBetaUpdatesUi();
            if(!verified)AutomaticBetaUpdatesStatus.Text=desired?"Automatic beta updates remain off; protected opt-in was not confirmed.":"Local beta updates disabled; protected revocation was not confirmed.";
        }
        catch(Exception){if(!_windowClosed)AutomaticBetaUpdatesStatus.Text="Automatic beta updates are locally off. Protected consent was not confirmed.";}
        finally
        {
            _betaConsentBusy=false;
            if(!_windowClosed){AutomaticBetaUpdatesCheck.IsEnabled=_betaUpdateBootstrap==BetaUpdateBootstrapState.Ready;AutomaticBetaUpdatesCheck.IsChecked=_betaUpdatePreference.Enabled;PublishBetaGuiSnapshot();}
        }
    }
}
