// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SquadDock.Core.Models;
using SquadDock.Core.ViewModels;
using SquadDock.Windows.Audio;
using SquadDock.Windows.Desktop;
using Microsoft.UI.Windowing;
using WinRT.Interop;

namespace SquadDock.Windows;

/// <summary>
/// Milestone 2 shell: Account &amp; Login is the default page, Party &amp;
/// Friends is one integrated page (two columns when wide, stacked when
/// narrow), Settings holds the still-disabled Voice &amp; Devices
/// placeholders, and Conversation stays hidden behind
/// <see cref="ConversationTabEnabled"/> until the native bridge gains a
/// text-chat API. Every enabled control is bound, by plain code-behind
/// (no x:Bind/Binding: this project cannot be built or previewed on this
/// contributor's machine, so imperative, fully-typed updates are the safer
/// choice over relying on the XAML binding engine's exact behavior), to one
/// of the 3 bridge-backed view models passed in from App.xaml.cs's
/// composition root. A null bridge (see <see cref="App"/>) leaves every
/// bridge-backed control disabled with a clear status, never a crash.
/// </summary>
public sealed partial class MainWindow : Window
{
    /// <summary>
    /// Single flag gating the Conversation nav item and page: the native
    /// bridge has no text-chat API (native/chiaki-party/squadbridge.h), so
    /// this stays off until a later milestone has something to wire it to.
    /// </summary>
    private const bool ConversationTabEnabled = false;

    private const double TwoColumnWidthThreshold = 620;

    private readonly AccountViewModel _accountViewModel;
    private readonly PartyViewModel _partyViewModel;
    private readonly FriendsViewModel _friendsViewModel;
    private readonly WindowsPartyAudio? _audio;
    private TrayController? _tray;
    private PartyOverlay? _overlay;
    private bool _reallyClose;
    private readonly ControllerEdge _controllerEdge = new();
    private readonly DispatcherTimer _controllerTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _partyTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _operation, _localAudioTest, _polling;
    private DateTimeOffset _friendsDue = DateTimeOffset.MinValue, _invitesDue = DateTimeOffset.MinValue;
    private readonly DispatcherTimer _approvalTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    internal MainWindow(
        AccountViewModel accountViewModel,
        PartyViewModel partyViewModel,
        FriendsViewModel friendsViewModel,
        string? bridgeUnavailableReason, WindowsPartyAudio? audio)
    {
        InitializeComponent();
        _accountViewModel = accountViewModel;
        _partyViewModel = partyViewModel;
        _friendsViewModel = friendsViewModel;
        _audio = audio;
        MicDeviceBox.ItemsSource = WindowsPartyAudio.Devices(true);
        SpeakerDeviceBox.ItemsSource = WindowsPartyAudio.Devices(false);
        MicDeviceBox.SelectedIndex = SpeakerDeviceBox.SelectedIndex = 0;

        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(4) ?? "unknown";
        Title = $"SquadDock {version}";
        ResearchBanner.Title = $"SquadDock {version}";
#if SQUADDOCK_QA_FIXTURE
        Title += " — synthetic QA fixture";
        ResearchBanner.Title += " — synthetic QA fixture";
#endif

        if (bridgeUnavailableReason is not null)
        {
            BridgeUnavailableBanner.IsOpen = true;
            BridgeUnavailableBanner.Message =
                "The native library could not be opened. Party, friends and sign-out controls stay disabled.";
        }

        ConversationNavItem.Visibility = ConversationTabEnabled ? Visibility.Visible : Visibility.Collapsed;

        _accountViewModel.PropertyChanged += (_, _) => UpdateAccountUi();
        _partyViewModel.PropertyChanged += (_, _) => UpdatePartyUi();
        _friendsViewModel.PropertyChanged += (_, _) => UpdateFriendsUi();

        UpdateAccountUi();
        UpdatePartyUi();
        UpdateFriendsUi();

        Nav.SelectedItem = AccountNavItem;
        _approvalTimer.Tick += async (_, _) => await _accountViewModel.PollQrStateAsync();
        _partyTimer.Tick += async (_, _) => await PartyTickAsync();
        _partyTimer.Start();
        _controllerTimer.Tick += (_, _) => PollController();
        _controllerTimer.Start();
        AppWindow.Closing += (_, e) =>
        {
            if (!_reallyClose && _tray?.Available == true)
            {
                e.Cancel = true; AppWindow.Hide();
            }
        };
        Closed += (_, _) =>
        {
            _approvalTimer.Stop(); _partyTimer.Stop(); _controllerTimer.Stop();
            _tray?.Dispose(); _overlay?.Close(); _overlay = null;
        };
    }

    public void InitializeTray()
    {
        try
        {
            string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "squaddock.ico");
            if (File.Exists(icon)) AppWindow.SetIcon(icon);
            _tray = new TrayController(WindowNative.GetWindowHandle(this), RestoreFromTray, () => MuteButton_Click(this, null!), ExitFromTray, icon);
        }
        catch (Exception) { _tray = null; }
    }
    private void RestoreFromTray() { AppWindow.Show(); Activate(); }
    private void ExitFromTray() { _reallyClose = true; _audio?.SetLive(false); Close(); }
    private void Overlay_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay is not null) { _overlay.Close(); _overlay = null; OverlayButton.Content = "Show overlay"; return; }
        try
        {
            var overlay = new PartyOverlay(() => MuteButton_Click(this, null!));
            _overlay = overlay;
            overlay.Closed += (_, _) => { _overlay = null; OverlayButton.Content = "Show overlay"; };
            overlay.Activate(); OverlayButton.Content = "Hide overlay"; UpdateControls();
        }
        catch (Exception) { _overlay = null; OverlayButton.Content = "Show overlay"; }
    }
    private void PollController()
    {
        try
        {
            bool pressed = global::Windows.Gaming.Input.Gamepad.Gamepads.Any(g => (g.GetCurrentReading().Buttons & global::Windows.Gaming.Input.GamepadButtons.View) != 0);
            bool live = _accountViewModel.IsSignedIn && _partyViewModel.IsLive;
            if (!_controllerEdge.Update(pressed, ControllerToggle.IsChecked == true, live) || _operation) return;
            if (_audio?.Capturing == true) MuteButton_Click(this, null!);
            else if (EnableMicButton.IsEnabled) EnableMicButton_Click(this, null!);
        }
        catch (Exception) { _controllerEdge.Update(false, false, false); }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is not NavigationViewItem { Tag: string tag })
        {
            return;
        }

        AccountPanel.Visibility = Visibility.Collapsed;
        PartyFriendsPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
        ConversationPanel.Visibility = Visibility.Collapsed;

        UIElement? selected = tag switch
        {
            "Account" => AccountPanel,
            "PartyFriends" => PartyFriendsPanel,
            "Settings" => SettingsPanel,
            "Conversation" when ConversationTabEnabled => ConversationPanel,
            _ => null,
        };
        if (selected is not null)
        {
            selected.Visibility = Visibility.Visible;
        }
    }

    private void PartyFriendsPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool wide = e.NewSize.Width >= TwoColumnWidthThreshold;
        if (wide)
        {
            PartyFriendsColumn1.Width = new GridLength(1, GridUnitType.Star);
            PartyFriendsRow1.Height = new GridLength(0);
            Grid.SetColumn(FriendsGroupPanel, 1);
            Grid.SetRow(FriendsGroupPanel, 0);
        }
        else
        {
            PartyFriendsColumn1.Width = new GridLength(0);
            PartyFriendsRow1.Height = GridLength.Auto;
            Grid.SetColumn(FriendsGroupPanel, 0);
            Grid.SetRow(FriendsGroupPanel, 1);
        }
    }

    private async void StartApproval_Click(object sender, RoutedEventArgs e) => await _accountViewModel.StartQrSignInAsync();
    private async void CancelApproval_Click(object sender, RoutedEventArgs e) => await _accountViewModel.CancelQrSignInAsync();

    private void CopyApprovalCode_Click(object sender, RoutedEventArgs e)
    {
        if (!_accountViewModel.CanOpenQrApprovalUrl || _accountViewModel.QrUserCode is not string code) return;
        try
        {
            var data = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(code); global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            ApprovalStatusText.Text = "Code copied.";
        }
        catch (Exception) { ApprovalStatusText.Text = "Could not copy code."; }
    }

    private async void OpenApproval_Click(object sender, RoutedEventArgs e)
    {
        Uri? uri = _accountViewModel.QrApprovalUrl;
        if (!_accountViewModel.CanOpenQrApprovalUrl || uri is null) return;
        try
        {
            if (!await global::Windows.System.Launcher.LaunchUriAsync(uri))
                ApprovalStatusText.Text = "Could not open your browser.";
        }
        catch (Exception) { ApprovalStatusText.Text = "Could not open your browser."; }
    }

    private async void SignOutButton_Click(object sender, RoutedEventArgs e) { _audio?.SetLive(false); await RunOperation(_accountViewModel.SignOutAsync); _friendsViewModel.Clear(); }

    private async void JoinButton_Click(object sender, RoutedEventArgs e) =>
        await RunOperation(() => _partyViewModel.JoinAsync(PartyIdBox.Text ?? string.Empty, bridgeOnly: true));

    private async void CreateParty_Click(object sender, RoutedEventArgs e) => await RunOperation(_partyViewModel.CreateAsync);
    private async void LeaveButton_Click(object sender, RoutedEventArgs e) { _audio?.SetLive(false); await RunOperation(_partyViewModel.LeaveAsync); }

    private async void EnableMicButton_Click(object sender, RoutedEventArgs e)
    {
        if (_audio is null || !_partyViewModel.IsLive || !_accountViewModel.IsSignedIn) return;
        await RunOperation(async () =>
        {
            if (await _partyViewModel.EnableMicrophoneAsync() && _partyViewModel.IsLive && _accountViewModel.IsSignedIn)
            {
                int device = (MicDeviceBox.SelectedItem as AudioDeviceInfo)?.Id ?? -1;
                if (!_audio.StartMic(device)) { await _partyViewModel.MuteAsync(); AudioStatusText.Text = "Microphone could not start."; }
            }
        });
    }
    private void Silence_Click(object sender, RoutedEventArgs e) { _audio?.SendTestSilence(); UpdateControls(); }
    private async void MuteButton_Click(object sender, RoutedEventArgs e) { _audio?.StopMic(); await RunOperation(_partyViewModel.MuteAsync); }
    private void Speaker_Click(object sender, RoutedEventArgs e)
    {
        if (_audio is null) return;
        if (_audio.SpeakerOn) _audio.StopSpeaker();
        else if (_partyViewModel.IsLive) _audio.StartSpeaker((SpeakerDeviceBox.SelectedItem as AudioDeviceInfo)?.Id ?? -1);
        UpdateControls();
    }
    private void SpeakerMute_Click(object sender, RoutedEventArgs e) { _audio?.ToggleSpeakerMute(); UpdateControls(); }
    private async void MicTest_Click(object sender, RoutedEventArgs e)
    {
        if (_localAudioTest || _audio?.Capturing == true) return;
        _localAudioTest = true; UpdateControls();
        try { var peak = await WindowsPartyAudio.TestMicrophoneAsync((MicDeviceBox.SelectedItem as AudioDeviceInfo)?.Id ?? -1); LocalAudioTestText.Text = $"Local mic peak: {peak:F0}%"; }
        catch (Exception) { LocalAudioTestText.Text = "Local mic test failed."; }
        finally { _localAudioTest = false; UpdateControls(); }
    }
    private async void TestTone_Click(object sender, RoutedEventArgs e)
    {
        if (_localAudioTest || _audio?.SpeakerOn == true) return;
        _localAudioTest = true; UpdateControls();
        try { await WindowsPartyAudio.TestToneAsync((SpeakerDeviceBox.SelectedItem as AudioDeviceInfo)?.Id ?? -1); LocalAudioTestText.Text = "Local tone completed."; }
        catch (Exception) { LocalAudioTestText.Text = "Speaker test failed."; }
        finally { _localAudioTest = false; UpdateControls(); }
    }
    private async Task RunOperation(Func<Task> action)
    {
        if (_operation) return;
        _operation = true; UpdateControls();
        try { await action(); } catch (Exception) { AudioStatusText.Text = "Action failed."; }
        finally { _operation = false; UpdateControls(); }
    }
    private async Task PartyTickAsync()
    {
        // Background reads must not put every control into the user-action busy state.
        if (_polling || _operation || _accountViewModel.IsQrSignInActive || !_accountViewModel.IsBridgeAvailable) return;
        _polling = true;
        try
        {
            await _accountViewModel.RefreshAsync(); await _partyViewModel.RefreshAsync();
            if (!_accountViewModel.IsSignedIn)
            {
                if (_accountViewModel.StatusMessage == "Signed out." && (_friendsViewModel.Friends.Count > 0 || _friendsViewModel.Invitations.Count > 0)) _friendsViewModel.Clear();
                return;
            }
            var now = DateTimeOffset.UtcNow;
            if (!_operation && now >= _friendsDue) { await _friendsViewModel.RefreshFriendsAsync(); _friendsDue = DateTimeOffset.UtcNow.AddSeconds(30); }
            if (!_operation && now >= _invitesDue) { await _friendsViewModel.RefreshInvitationsAsync(); _invitesDue = DateTimeOffset.UtcNow.AddSeconds(10); }
        }
        catch (Exception) { /* View models surface safe status errors; retry later. */ }
        finally { _polling = false; UpdateControls(); }
    }

    private async void RefreshFriendsButton_Click(object sender, RoutedEventArgs e) => await RunOperation(_friendsViewModel.RefreshFriendsAsync);

    private async void RefreshInvitationsButton_Click(object sender, RoutedEventArgs e) => await RunOperation(_friendsViewModel.RefreshInvitationsAsync);

    private async void InviteFriendsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_accountViewModel.IsSignedIn || !_partyViewModel.CanInvite || _partyViewModel.PartyId is not string confirmedParty || _operation) return;
        FriendInfo[] available = _friendsViewModel.Friends.ToArray();
        if (available.Length == 0) { InviteResultText.Text = "Refresh friends before inviting."; return; }
        var list = new ListView { ItemsSource = available, SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 330, ItemTemplate = (DataTemplate)MainRoot.Resources["FriendRowTemplate"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, "Invite friend choices");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(list, "InviteFriendsChoices");
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock { Text = "Select only the friends you want to invite to the current party.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(list);
        var dialog = new ContentDialog { XamlRoot = Nav.XamlRoot, Title = "Invite friends", Content = content, PrimaryButtonText = "Send invitations", CloseButtonText = "Cancel", IsPrimaryButtonEnabled = false };
        list.SelectionChanged += (_, _) => { int count = list.SelectedItems.Count; dialog.IsPrimaryButtonEnabled = count > 0; dialog.PrimaryButtonText = count > 0 ? $"Send {count} invitation(s)" : "Send invitations"; };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        FriendInfo[] selected = list.SelectedItems.OfType<FriendInfo>().ToArray();
        if (_partyViewModel.PartyId != confirmedParty) { InviteResultText.Text = "Party changed; select friends again."; return; }
        await RunOperation(async () =>
        {
            InviteResultText.Text = "Sending selected invitations…";
            await _friendsViewModel.InviteFriendsAsync(selected, _accountViewModel, _partyViewModel);
            InviteResultText.Text = _friendsViewModel.StatusMessage;
        });
    }

    private async void AcceptSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (InvitationsList.SelectedItem is InvitationInfo invitation)
        {
            if (invitation.Joining != "joinable") return;
            if (invitation.Kind == "game")
            {
                var dialog = new ContentDialog { XamlRoot = Nav.XamlRoot, Title = "Join game?", Content = "This sends the selected invitation to your linked console.", PrimaryButtonText = "Join game", CloseButtonText = "Cancel" };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            }
            if (invitation.Kind is "party" or "game")
                await RunOperation(() => _friendsViewModel.AcceptInvitationAsync(invitation));
        }
    }

    private void ClearStoredTokensButton_Click(object sender, RoutedEventArgs e) => _accountViewModel.ClearStoredTokens();

    private void UpdateAccountUi()
    {
        AccountStatusText.Text = _accountViewModel.StatusMessage;
        ApprovalStatusText.Text = _accountViewModel.QrStatusMessage;
        StartApprovalButton.IsEnabled = _accountViewModel.CanStartQrSignIn;
        OpenApprovalButton.IsEnabled = _accountViewModel.CanOpenQrApprovalUrl;
        CancelApprovalButton.IsEnabled = _accountViewModel.CanCancelQrSignIn;
        CopyApprovalCodeButton.IsEnabled = _accountViewModel.CanOpenQrApprovalUrl && _accountViewModel.QrUserCode is not null;
        ApprovalPanel.Visibility = _accountViewModel.IsQrSignInActive ? Visibility.Visible : Visibility.Collapsed;
        ApprovalCodeText.Text = _accountViewModel.QrUserCode ?? string.Empty;
        if (_accountViewModel.IsQrSignInActive) _approvalTimer.Start(); else _approvalTimer.Stop();
        SignOutButton.IsEnabled = _accountViewModel.CanSignOut;
        UpdateControls();
    }

    private void UpdatePartyUi()
    {
        PartyStatusText.Text = _partyViewModel.StatusMessage;
        PartyStatusText.Visibility = string.IsNullOrEmpty(PartyStatusText.Text) ? Visibility.Collapsed : Visibility.Visible;
        PartyStateText.Text = _partyViewModel.StateSummary;
        PartyHeaderText.Text = _partyViewModel.StateSummary;
        PartyIdDisplay.Text = _partyViewModel.PartyId is string id ? $"Party ID: {id}" : "Party ID: not assigned";
        RosterTitleText.Text = $"Party members ({_partyViewModel.Members.Count})";
        RosterEmptyText.Text = _partyViewModel.InParty ? "Waiting for participant details." : "Join a party to see its participants.";
        RosterEmptyText.Visibility = _partyViewModel.Members.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!ReferenceEquals(PartyMembersList.ItemsSource, _partyViewModel.Members))
            PartyMembersList.ItemsSource = _partyViewModel.Members;
        UpdateControls();
    }

    private void UpdateFriendsUi()
    {
        FriendsStatusText.Text = _friendsViewModel.FriendsLoadStatus;
        InvitationsStatusText.Text = _friendsViewModel.InvitationLoadStatus;
        FriendsTitleText.Text = $"Friends ({_friendsViewModel.Friends.Count})";
        InvitationsTitleText.Text = $"Incoming invitations ({_friendsViewModel.Invitations.Count})";
        _partyViewModel.MergeFriendAvatars(_friendsViewModel.Friends);
        if (!ReferenceEquals(FriendsList.ItemsSource, _friendsViewModel.Friends))
            FriendsList.ItemsSource = _friendsViewModel.Friends;
        if (!ReferenceEquals(InvitationsList.ItemsSource, _friendsViewModel.Invitations))
            InvitationsList.ItemsSource = _friendsViewModel.Invitations;
        UpdateControls();
    }
    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateControls();

    private void UpdateControls()
    {
        if (_accountViewModel is null || _partyViewModel is null) return;
        bool signedIn = _accountViewModel.IsBridgeAvailable && _accountViewModel.IsSignedIn;
        bool available = signedIn && _partyViewModel.PartyAvailable && _partyViewModel.StatusKnown;
        ResearchBanner.Message = signedIn ? (_partyViewModel.CanInvite ? "Signed in · party ready for invitations." : "Signed in · " + _partyViewModel.StateSummary) :
            _accountViewModel.StatusMessage.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ? "Account status unavailable — checking bridge." : "Connect your account to manage parties and friends.";
        bool party = available && !_operation && !_accountViewModel.IsQrSignInActive;
        bool live = signedIn && _partyViewModel.IsLive;
        _audio?.SetLive(live);
        if (_partyViewModel.IsMicrophoneMuted && _audio?.Capturing == true) _audio.StopMic();
        SignOutButton.IsEnabled = signedIn && !_operation;
        StartApprovalButton.IsEnabled = _accountViewModel.CanStartQrSignIn && !_operation;
        PartyIdBox.IsEnabled = JoinButton.IsEnabled = party && !_partyViewModel.InParty && !_partyViewModel.AwaitingParty;
        CreatePartyButton.IsEnabled = party && !_partyViewModel.InParty && !_partyViewModel.AwaitingParty;
        LeaveButton.IsEnabled = party && _partyViewModel.InParty;
        bool capture = _audio?.Capturing == true;
        bool speaker = _audio?.SpeakerOn == true;
        MuteButton.IsEnabled = party && live && (capture || !_partyViewModel.IsMicrophoneMuted);
        SilenceButton.IsEnabled = party && live && capture;
        EnableMicButton.IsEnabled = party && live && !capture && !_localAudioTest && _audio is not null;
        SpeakerButton.IsEnabled = party && live && !_localAudioTest && _audio is not null;
        SpeakerButton.Content = speaker ? "Party speaker: on" : "Party speaker: off";
        SpeakerMuteButton.IsEnabled = party && live && _audio is not null;
        SpeakerMuteButton.Content = _audio?.SpeakerMuted == true ? "Speaker mute: on" : "Speaker mute: off";
        AudioStatusText.Text = $"Capture {(capture ? "on" : "off")} · Speaker {(speaker ? "on" : "off")}";
        _tray?.SetMicState(capture);
        _overlay?.Render(_partyViewModel.Members, capture, speaker);
        MicDeviceBox.IsEnabled = !capture && !_localAudioTest;
        SpeakerDeviceBox.IsEnabled = !speaker && !_localAudioTest;
        MicTestButton.IsEnabled = !capture && !_localAudioTest;
        TestToneButton.IsEnabled = !speaker && !_localAudioTest;
        RefreshFriendsButton.IsEnabled = signedIn && !_operation && !_friendsViewModel.IsRefreshingFriends;
        RefreshInvitationsButton.IsEnabled = signedIn && !_operation && !_friendsViewModel.IsRefreshingInvitations;
        InviteFriendsButton.IsEnabled = party && _partyViewModel.CanInvite && _friendsViewModel.Friends.Count > 0;
        InviteHintText.Text = !_partyViewModel.StatusKnown ? "Waiting for confirmed party status." : !_partyViewModel.CanInvite ? "Create or join a party and wait for its ID." : _friendsViewModel.Friends.Count == 0 ? "Refresh friends to invite someone." : "Choose one or more friends, then send the invitations.";
        AcceptSelectedButton.IsEnabled = signedIn && !_operation && InvitationsList.SelectedItem is InvitationInfo { Joining: "joinable" } invitation && (invitation.Kind == "game" || (party && !_partyViewModel.InParty && invitation.Kind == "party"));
    }
}
