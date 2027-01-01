// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SquadDock.Windows.Controls;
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
        // Supported Windows App SDK window backdrop: translucent blurred desktop when
        // transparency is enabled, system fallback when unsupported or high contrast.
        try { SystemBackdrop = new DesktopAcrylicBackdrop(); } catch (Exception) { }
        var panel = new StackPanel { Padding = new Thickness(12), Spacing = 8 };
        var tint = new SolidColorBrush();
        var backdrop = new Border { Child = panel, Background = tint };
        var opacity = new Slider { Header = "Background tint", Minimum = 0, Maximum = 100, Value = 25, StepFrequency = 5 };
        void UpdateTint()
        {
            bool highContrast = new global::Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            bool dark = panel.ActualTheme == ElementTheme.Dark;
            byte shade = dark ? (byte)0 : (byte)255;
            tint.Color = highContrast ? global::Windows.UI.Color.FromArgb(0, 0, 0, 0) :
                global::Windows.UI.Color.FromArgb((byte)(Math.Clamp(opacity.Value, 0, 100) * 2.55), shade, shade, shade);
        }
        opacity.ValueChanged += (_, _) => UpdateTint();
        panel.ActualThemeChanged += (_, _) => UpdateTint();
        UpdateTint();
        panel.Children.Add(new TextBlock { Text = "Party participants", FontSize = 18 });
        panel.Children.Add(_status); panel.Children.Add(_members);
        var button = new Button { Content = "Mute microphone" }; button.Click += (_, _) => mute(); panel.Children.Add(button);
        panel.Children.Add(opacity);
        Content = new ScrollViewer { Content = backdrop };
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
        foreach (PartyMemberInfo member in members)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Opacity = member.IsTalking && !member.IsMuted ? 1 : 0.78 };
            row.Children.Add(new AvatarView { Initials = member.Initials, AvatarUrl = member.AvatarUrl, Width = 32, Height = 32 });
            row.Children.Add(new TextBlock { Text = member.Summary + " · " + (member.IsTalking && !member.IsMuted ? "Speaking" : member.MicStateLabel), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240, FontWeight = member.IsTalking && !member.IsMuted ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal });
            _members.Children.Add(row);
        }
    }
}
