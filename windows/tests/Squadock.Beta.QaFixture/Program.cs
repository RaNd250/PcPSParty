// SPDX-License-Identifier: AGPL-3.0-or-later
// Inert loader fixture; no install, app, PSN, registry or user-data action.
// Only the exact production fixed argument sequence activates a fixed child.
using System.Diagnostics;
if (args is ["--inert-child"]) { Thread.Sleep(5000); return 0; }
if (args.Length == 0) { Thread.Sleep(250); return 0; }
string[] expected = ["/SP-", "/SILENT", "/NORESTART", "/NOCLOSEAPPLICATIONS",
    "/NOFORCECLOSEAPPLICATIONS", "/NORESTARTAPPLICATIONS", "/RESTARTEXITCODE=3010"];
if (!args.SequenceEqual(expected,StringComparer.Ordinal)) return 2;
using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
{ UseShellExecute = false, ArgumentList = { "--inert-child" } });
if (child is null) return 3;
Thread.Sleep(1400); // root exits sooner than child, observable job tree
return 0;
