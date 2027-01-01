// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SquadDock.Core.Models;
using SquadDock.Core.ViewModels;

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

    private const double TwoColumnWidthThreshold = 900;

    private readonly AccountViewModel _accountViewModel;
    private readonly PartyViewModel _partyViewModel;
    private readonly FriendsViewModel _friendsViewModel;
    private readonly DispatcherTimer _approvalTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow(
        AccountViewModel accountViewModel,
        PartyViewModel partyViewModel,
        FriendsViewModel friendsViewModel,
        string? bridgeUnavailableReason)
    {
        InitializeComponent();
        _accountViewModel = accountViewModel;
        _partyViewModel = partyViewModel;
        _friendsViewModel = friendsViewModel;

        Title = "SquadDock | Research build — Milestone 2";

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
        Closed += (_, _) => _approvalTimer.Stop();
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

    private async void SignOutButton_Click(object sender, RoutedEventArgs e) => await _accountViewModel.SignOutAsync();

    private async void JoinButton_Click(object sender, RoutedEventArgs e) =>
        await _partyViewModel.JoinAsync(PartyIdBox.Text ?? string.Empty, bridgeOnly: true);

    private async void LeaveButton_Click(object sender, RoutedEventArgs e) => await _partyViewModel.LeaveAsync();

    private async void MuteButton_Click(object sender, RoutedEventArgs e) => await _partyViewModel.MuteAsync();

    private async void RefreshFriendsButton_Click(object sender, RoutedEventArgs e) => await _friendsViewModel.RefreshFriendsAsync();

    private async void RefreshInvitationsButton_Click(object sender, RoutedEventArgs e) => await _friendsViewModel.RefreshInvitationsAsync();

    private async void InviteSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (FriendsList.SelectedItem is FriendInfo friend)
        {
            await _friendsViewModel.InviteFriendAsync(friend);
        }
    }

    private async void AcceptSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (InvitationsList.SelectedItem is InvitationInfo invitation)
        {
            if (invitation.Kind == "party" && invitation.Joining == "joinable")
                await _friendsViewModel.AcceptInvitationAsync(invitation);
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
        ApprovalPanel.Visibility = _accountViewModel.IsQrSignInActive ? Visibility.Visible : Visibility.Collapsed;
        ApprovalCodeText.Text = _accountViewModel.QrUserCode ?? string.Empty;
        if (_accountViewModel.IsQrSignInActive) _approvalTimer.Start(); else _approvalTimer.Stop();
        SignOutButton.IsEnabled = _accountViewModel.CanSignOut;
        UpdateControls();
    }

    private void UpdatePartyUi()
    {
        PartyStatusText.Text = _partyViewModel.StatusMessage;
        if (!ReferenceEquals(PartyMembersList.ItemsSource, _partyViewModel.Members))
            PartyMembersList.ItemsSource = _partyViewModel.Members;
        UpdateControls();
    }

    private void UpdateFriendsUi()
    {
        FriendsStatusText.Text = _friendsViewModel.StatusMessage;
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
        bool party = signedIn && _partyViewModel.PartyAvailable;
        PartyIdBox.IsEnabled = JoinButton.IsEnabled = party && !_partyViewModel.InParty;
        LeaveButton.IsEnabled = party && _partyViewModel.InParty;
        MuteButton.IsEnabled = party && _partyViewModel.InParty && _partyViewModel.IsMicrophoneEnabled;
        EnableMicButton.IsEnabled = false;
        RefreshFriendsButton.IsEnabled = RefreshInvitationsButton.IsEnabled = signedIn;
        InviteSelectedButton.IsEnabled = party && _partyViewModel.InParty && FriendsList.SelectedItem is FriendInfo;
        AcceptSelectedButton.IsEnabled = party && !_partyViewModel.InParty && InvitationsList.SelectedItem is InvitationInfo { Kind: "party", Joining: "joinable" };
    }
}
