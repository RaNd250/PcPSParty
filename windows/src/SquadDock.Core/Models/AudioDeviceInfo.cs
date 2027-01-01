// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>
/// One capture or render device for the Voice &amp; Devices tab, matching
/// pcpsparty/party_audio.py's enumerate_mic_devices/enumerate_speaker_devices
/// shape (an id plus a display name; "System default" is id -1 there).
/// NAudio/WASAPI enumeration in SquadDock.Windows will populate this;
/// SquadDock.Core only defines the shape so view-state and tests do not
/// depend on NAudio or any Windows-only audio API.
/// </summary>
/// <param name="Id">Backend device index/id; -1 represents "System default".</param>
/// <param name="Name">Display name shown in the device picker.</param>
/// <param name="IsDefault">True for the "System default" placeholder entry.</param>
public sealed record AudioDeviceInfo(int Id, string Name, bool IsDefault);
