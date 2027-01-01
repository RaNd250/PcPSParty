// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Xaml;

namespace SquadDock.Windows;

/// <summary>
/// Application entry point for the interactive path. The headless
/// <c>--self-test</c> path never reaches this class: see Program.cs.
/// </summary>
public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
