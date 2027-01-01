// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace SquadDock.Windows;

/// <summary>
/// Custom entry point (DISABLE_XAML_GENERATED_MAIN in the csproj turns off
/// the SDK-generated Main so this one runs instead). `--self-test` is
/// checked before any WinUI/XAML type is touched, so it exits cleanly on a
/// headless CI runner with no interactive desktop or XAML island; only the
/// normal interactive path calls <see cref="Application.Start"/>.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (Array.IndexOf(args, "--self-test-native") >= 0)
        {
            return NativeBridgeSmoke.Run();
        }

        if (Array.IndexOf(args, "--self-test") >= 0)
        {
            return SelfTest.Run();
        }

        ComWrappersSupport.InitializeComWrappers();
        Application.Start(initializationParams =>
        {
            DispatcherQueueSynchronizationContext context = new(DispatcherQueue.GetForCurrentThread());
            System.Threading.SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }
}
