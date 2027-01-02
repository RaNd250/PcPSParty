// SPDX-License-Identifier: AGPL-3.0-or-later
// Inert loader fixture; intentionally ignores installer arguments and writes nothing.
// Self-contained native apphost is published only on disposable QA runners.
using System.Diagnostics;
if (args is ["--inert-child"]) { Thread.Sleep(1500); return 0; }
if (args.Contains("--qa-inert-tree", StringComparer.Ordinal))
{
    using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
    { UseShellExecute = false, ArgumentList = { "--inert-child" } });
    return child is null ? 3 : 0;
}
Thread.Sleep(250);
return 0;
