// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SquadDock.Core.Models;

namespace SquadDock.Windows.Desktop;

/// <summary>A regular always-on-top companion window, not a game hook. No private game process access.</summary>
internal sealed class PartyOverlay : Window
{
    private readonly StackPanel _members = new() { Spacing = 6 };
    private string[] _previousRoster = Array.Empty<string>();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    public PartyOverlay(Action mute)
    {
        Title = "SquadDock Party";
        var panel = new StackPanel { Padding = new Thickness(12), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "Party participants", FontSize = 18 });
        panel.Children.Add(_status); panel.Children.Add(_members);
        var button = new Button { Content = "Mute microphone" }; button.Click += (_, _) => mute(); panel.Children.Add(button);
        Content = new ScrollViewer { Content = panel };
        if (AppWindow.Presenter is OverlappedPresenter presenter) { presenter.IsAlwaysOnTop = true; presenter.IsMaximizable = false; }
        AppWindow.Resize(new global::Windows.Graphics.SizeInt32(320, 420));
    }
    public void Render(IReadOnlyList<PartyMemberInfo> members, bool capture, bool speaker)
    {
        _status.Text = $"Microphone {(capture ? "ON" : "off")} · Speaker {(speaker ? "on" : "off")}";
        string[] roster = members.Select(member => member.Summary + (string.IsNullOrEmpty(member.ActivityLabel) ? "" : " · " + member.ActivityLabel)).ToArray();
        if (roster.SequenceEqual(_previousRoster)) return;
        _previousRoster = roster;
        _members.Children.Clear();
        foreach (string member in roster) _members.Children.Add(new TextBlock { Text = member, TextWrapping = TextWrapping.Wrap });
    }
}
