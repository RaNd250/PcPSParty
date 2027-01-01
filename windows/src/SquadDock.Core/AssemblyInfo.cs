// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;

// Restricts the CLR's default native-library probing fallback for every
// P/Invoke declaration in this assembly that does not set an explicit
// DllImportSearchPath (i.e. every sb_* export in
// SquadDock.Core.SquadBridge.SquadBridgeNative) to the application directory
// and OS-designated safe system directories. Without this, when
// SquadBridgeLibraryResolver.Resolve returns IntPtr.Zero (no application-local
// candidate loaded), the CLR would otherwise also probe the current working
// directory and every directory on PATH, which could load an
// attacker-planted DLL with the expected file name. See
// SquadDock.Core.SquadBridge.SquadBridgeLibraryResolver.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.SafeDirectories)]
