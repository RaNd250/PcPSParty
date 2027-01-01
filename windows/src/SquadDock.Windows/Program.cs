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

        // Maintain a process-lifetime marker rather than force-closing active clients.
        // Installer and uninstaller establish their maintenance marker first.
        using var running = new Mutex(false, @"Local\SquadDock.Windows.Running");
        if (MaintenanceActive(@"Global\SquadDock.Windows.Maintenance") ||
            MaintenanceActive(@"Local\SquadDock.Windows.Maintenance"))
            return 2;
        ComWrappersSupport.InitializeComWrappers();
        Application.Start(initializationParams =>
        {
            DispatcherQueueSynchronizationContext context = new(DispatcherQueue.GetForCurrentThread());
            System.Threading.SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    private static bool MaintenanceActive(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out var marker)) return false;
            marker.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Elevated machine setup can create a marker inaccessible to a
            // different standard user. Treat access denial as maintenance,
            // not permission to start while app files are being replaced.
            return true;
        }
    }
}
