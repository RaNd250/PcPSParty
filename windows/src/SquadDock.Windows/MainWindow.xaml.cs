// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SquadDock.Core.Models;

namespace SquadDock.Windows;

/// <summary>
/// Milestone 1 shell: the 4 tabs from PR #22 (feature/responsive-windows-ui-20270101),
/// rendered offline with every control disabled. No squadbridge handle is
/// opened and no PSN call is ever made from this window; see
/// docs/csharp-port.md's feature-parity checklist for what later milestones
/// wire up.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = "SquadDock | Research build — Milestone 1";
        PartyStatusText.Text = MainShellState.Initial.StatusMessage;
        Nav.SelectedItem = PartyNavItem;
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is not NavigationViewItem { Tag: string tag })
        {
            return;
        }

        PartyPanel.Visibility = Visibility.Collapsed;
        ConversationPanel.Visibility = Visibility.Collapsed;
        VoicePanel.Visibility = Visibility.Collapsed;
        FriendsPanel.Visibility = Visibility.Collapsed;

        StackPanel? selected = tag switch
        {
            "Party" => PartyPanel,
            "Conversation" => ConversationPanel,
            "VoiceAndDevices" => VoicePanel,
            "Friends" => FriendsPanel,
            _ => null,
        };
        if (selected is not null)
        {
            selected.Visibility = Visibility.Visible;
        }
    }
}
