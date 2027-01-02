// SPDX-License-Identifier: AGPL-3.0-or-later
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Squadock.Mac;

internal sealed class ShellWindow : Window
{
    private readonly DesktopState _state = new();
    private static readonly IBrush Surface = new SolidColorBrush(Color.Parse("#202635"));
    private static readonly IBrush Outline = new SolidColorBrush(Color.Parse("#3B475E"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#7EA6FF"));
    private static readonly IBrush Quiet = new SolidColorBrush(Color.Parse("#B7C1D3"));

    public ShellWindow()
    {
        Title = "Squadock • macOS development";
        Width = 760;
        Height = 660;
        MinWidth = 540;
        MinHeight = 430;
        Background = new SolidColorBrush(Color.Parse("#141A27"));
        Closed += (_, _) => _state.Dispose();

        var content = new DockPanel { LastChildFill = true, Margin = new Thickness(14) };
        var hero = Card(Column(
            Text("Squadock", 24, FontWeight.Bold, Accent),
            Text("Not signed in", 15, FontWeight.SemiBold),
            Text("macOS development build · offline only. PSN, audio and recording are unavailable.", 12, FontWeight.Normal, Quiet)));
        hero.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(hero, Dock.Top);
        content.Children.Add(hero);
        content.Children.Add(new TabControl
        {
            ItemsSource = new[]
            {
                Tab("Account & Login", Account()),
                Tab("Party & Friends", PartyFriends()),
                Tab("Conversation", Conversation()),
                Tab("Settings", Settings())
            },
            SelectedIndex = 0
        });
        Content = content;
    }

    private Control Account() => Column(
        Heading("Account & Login"),
        Card(Column(
            Text("Connect your PlayStation account", 18, FontWeight.SemiBold),
            Text("Native HTTP/WebSocket and protected storage are built. Live sign-in is not enabled in this development build.", 13, FontWeight.Normal, Quiet),
            Text("1. Open approval page"),
            Text("2. Approve sign-in in your browser"),
            Text("3. Return to Squadock"),
            DisabledButtons("Sign in", "Sign out"))));

    private Control PartyFriends() => Column(
        Heading("Party & Friends"),
        Card(Column(
            Text("Current party", 18, FontWeight.SemiBold),
            Text(_state.Party.StatusMessage, 13, FontWeight.Normal, Quiet),
            Text($"Party members ({_state.Party.Members.Count})"),
            Text("No active party", 13, FontWeight.Normal, Quiet),
            DisabledButtons("Create party", "Join", "Leave", "Invite friends", "Show overlay"))),
        Card(Column(
            Text("Voice", 16, FontWeight.SemiBold),
            Text("CoreAudio is available for offline diagnostics; real devices and party voice await validation.", 13, FontWeight.Normal, Quiet),
            DisabledButtons("Enable mic", "Mute", "Speaker", "Record"))),
        Card(Column(
            Text($"Friends ({_state.Friends.Friends.Count})", 16, FontWeight.SemiBold),
            Text(_state.Friends.StatusMessage, 13, FontWeight.Normal, Quiet),
            DisabledButtons("Refresh friends", "Invitations"))));

    private Control Conversation() => Column(
        Heading("Conversation"),
        Card(Column(
            Text("Direct and group conversations", 18, FontWeight.SemiBold),
            Text(_state.Conversation.StatusMessage, 13, FontWeight.Normal, Quiet),
            Text($"Conversations ({_state.Conversation.Conversations.Count})"),
            DisabledButtons("Refresh", "Load earlier messages"))),
        Card(Column(
            Text("No conversation selected", 15, FontWeight.SemiBold),
            new TextBox { Watermark = "Messages unavailable in this build", IsEnabled = false },
            DisabledButtons("Send"))));

    private Control Settings() => Column(
        Heading("Settings"),
        Card(Column(
            Text("Devices and privacy", 18, FontWeight.SemiBold),
            Text("No microphone access is requested; no tokens or personal messages are stored by this frontend.", 13, FontWeight.Normal, Quiet),
            DisabledButtons("Audio devices", "Controller", "Overlay"), DiagnosticsPanel())),
        Card(Column(
            Text("About this build", 16, FontWeight.SemiBold),
            Text("2027.1.10.0 · Apple Silicon development · AGPL-3.0-or-later"),
            Text("No live PlayStation transport, recording or automatic updater. Windows Beta 4 remains separate.", 13, FontWeight.Normal, Quiet))));

    private static Control DiagnosticsPanel()
    {
        var status = Text("Checks local libraries only. Never accesses your account, microphone or chat data.", 12, FontWeight.Normal, Quiet);
        var button = new Button { Content = "Run local diagnostics" };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            status.Text = "Checking native bundle…";
            try
            {
                var result = await Task.Run(NativeDiagnostics.CheckBundle);
                status.Text = result.Message;
            }
            catch { status.Text = "Local diagnostics could not finish."; }
            finally { button.IsEnabled = true; }
        };
        return Column(button, status);
    }

    private static TabItem Tab(string header, Control panel) => new()
    {
        Header = header,
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel
        }
    };
    private static TextBlock Heading(string title) => Text(title, 21, FontWeight.Bold);
    private static TextBlock Text(string text, double size = 14, FontWeight? weight = null, IBrush? color = null) =>
        new() { Text = text, FontSize = size, FontWeight = weight ?? FontWeight.Normal,
            Foreground = color ?? Brushes.White, TextWrapping = TextWrapping.Wrap };
    private static StackPanel Column(params Control[] elements)
    {
        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(2) };
        foreach (var element in elements) stack.Children.Add(element);
        return stack;
    }
    private static Border Card(Control inside) => new()
    {
        Child = inside, Padding = new Thickness(14), Background = Surface,
        BorderBrush = Outline, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10)
    };
    private static WrapPanel DisabledButtons(params string[] labels)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var label in labels) panel.Children.Add(new Button
        {
            Content = label, IsEnabled = false, Margin = new Thickness(0, 0, 8, 8)
        });
        return panel;
    }
}
