// SPDX-License-Identifier: AGPL-3.0-or-later
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;
using SquadDock.Core.ViewModels;

namespace Squadock.Mac;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test-bundle")
        {
            var result = NativeDiagnostics.CheckBundle();
            Console.WriteLine(result.Message);
            return result.Ok ? 0 : 1;
        }
        if (args.Length == 1 && args[0] == "--self-test-audio")
            return Audio.MacPartyAudio.SelfTest();
        if (args.Length == 1 && args[0] == "--self-test-keychain")
            return Storage.KeychainSelfTest.Run();
        if (args.Length == 1 && args[0] == "--self-test")
        {
            using var state = new DesktopState();
            if (state.Account.Identity is not null || state.Party.IsBridgeAvailable ||
                state.Friends.IsBridgeAvailable || state.Conversation.IsAvailable ||
                state.Conversation.CanSend || state.Party.CanInvite ||
                state.Shell.IsSignedIn || state.Shell.PartyAvailable)
                return 1;
            Console.WriteLine("Shared offline account, party, friends and conversation gates verified.");
            return 0;
        }
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("Squadock.Mac is a macOS development client.");
            return 2;
        }
        return AppBuilder.Configure<DesktopApp>().UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class DesktopState : IDisposable
{
    // Do not create a bridge until the full provider and macOS permission
    // gates are implemented and tested. Offline state uses the real shared
    // models, not invented account or social data.
    public MainShellState Shell { get; } = MainShellState.Initial;
    public AccountHeroState Account { get; } = new();
    public PartyViewModel Party { get; } = new(null);
    public FriendsViewModel Friends { get; } = new(null);
    public ConversationViewModel Conversation { get; } = new((ISquadBridge?)null);
    public void Dispose() => Conversation.Dispose();
}

public sealed class DesktopApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new ShellWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
