// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;
using static SquadDock.Core.ViewModels.BridgeJsonParsing;

namespace SquadDock.Core.ViewModels;

/// <summary>
/// Party half of the integrated Party &amp; Friends page. Depends only on
/// <see cref="ISquadBridge"/> (nullable: see <see cref="AccountViewModel"/>'s
/// remarks on a failed <see cref="SquadBridge.SquadBridgeClient.TryOpen"/>).
/// Exposes exactly what native/chiaki-party/squadbridge.h actually offers for
/// a party visit: join, leave and microphone mute/enable — there is no
/// separate speaker-mute export in the bridge (only <c>sb_mute</c>/
/// <c>sb_enable_microphone</c> for the local microphone), so this view model
/// has nothing to wire a "mute speaker" control to; see docs/csharp-port.md.
/// Every action method offloads its blocking bridge call to the thread pool
/// and never throws: failures surface as <see cref="StatusMessage"/> text.
/// </summary>
public sealed class PartyViewModel : ViewModelBase
{
    private readonly ISquadBridge? _bridge;

    private bool _partyAvailable;
    private bool _hasParty;
    private bool _isLive;
    private bool _busy;
    private bool _isMicrophoneEnabled;
    private bool _isMicrophoneMuted;
    private string? _partyId;
    private string? _problem;
    private IReadOnlyList<PartyMemberInfo> _members = Array.Empty<PartyMemberInfo>();
    private string _statusMessage;

    public PartyViewModel(ISquadBridge? bridge)
    {
        _bridge = bridge;
        IsBridgeAvailable = bridge is not null;
        _partyAvailable = SafePartyAvailable();
        _statusMessage = IsBridgeAvailable ? "No active party." : "Bridge unavailable: party controls are disabled.";
    }

    public bool IsBridgeAvailable { get; }

    public bool PartyAvailable
    {
        get => _partyAvailable;
        private set => Set(ref _partyAvailable, value);
    }

    public bool IsMicrophoneEnabled
    {
        get => _isMicrophoneEnabled;
        private set => Set(ref _isMicrophoneEnabled, value);
    }

    public bool IsMicrophoneMuted
    {
        get => _isMicrophoneMuted;
        private set => Set(ref _isMicrophoneMuted, value);
    }

    public string? PartyId
    {
        get => _partyId;
        private set => Set(ref _partyId, value);
    }

    public string? Problem
    {
        get => _problem;
        private set => Set(ref _problem, value);
    }

    public bool InParty { get => _hasParty; private set => Set(ref _hasParty, value); }
    public bool IsLive { get => _isLive; private set => Set(ref _isLive, value); }
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }

    public IReadOnlyList<PartyMemberInfo> Members
    {
        get => _members;
        private set => Set(ref _members, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => Set(ref _statusMessage, value);
    }

    /// <summary>Applies a status_json snapshot; ignores a malformed payload. See <see cref="AccountViewModel.ApplyStatusJson"/>.</summary>
    public void ApplyStatusJson(string? statusJson)
    {
        using JsonDocument? document = TryParseObject(statusJson);
        if (document is null)
        {
            return;
        }

        IsMicrophoneEnabled = GetBoolOrDefault(document.RootElement, "microphone_enabled");

        if (!document.RootElement.TryGetProperty("party", out JsonElement partyElement)
            || partyElement.ValueKind != JsonValueKind.Object)
        {
            InParty = false;
            IsLive = false;
            PartyId = null;
            Problem = null;
            IsMicrophoneMuted = false;
            Members = Array.Empty<PartyMemberInfo>();
            return;
        }

        InParty = true;
        IsLive = GetStringOrEmpty(partyElement, "stage") == "live";
        PartyId = TryGetString(partyElement, "party_id", out string partyId) && partyId.Length > 0 ? partyId : null;
        IsMicrophoneMuted = GetBoolOrDefault(partyElement, "microphone_muted", true);
        Problem = partyElement.TryGetProperty("problem", out JsonElement problemElement)
            && problemElement.ValueKind == JsonValueKind.String
                ? problemElement.GetString()
                : null;
        Members = ParseMembers(partyElement);
    }

    public async Task RefreshAsync()
    {
        if (_bridge is null)
        {
            return;
        }
        ISquadBridge bridge = _bridge;
        (bool partyAvailable, string? statusJson) = await Task.Run(() =>
        {
            bool available = SafeCall(bridge.PartyAvailable, false);
            string? json = SafeCall(bridge.StatusJson, null);
            return (available, json);
        }).ConfigureAwait(true);
        PartyAvailable = partyAvailable;
        ApplyStatusJson(statusJson);
    }

    public Task JoinAsync(string partyId, bool bridgeOnly) =>
        RunActionAsync("Join", bridge => bridge.Join(partyId, bridgeOnly));

    public Task CreateAsync() => RunActionAsync("Create party", bridge => bridge.StartParty(true));

    public Task LeaveAsync() => RunActionAsync("Leave", bridge => bridge.Leave());

    public Task<bool> EnableMicrophoneAsync() => RunActionAsync("Enable microphone", bridge => bridge.EnableMicrophone());

    public Task MuteAsync() => RunActionAsync("Mute microphone", bridge => bridge.Mute());

    private async Task<bool> RunActionAsync(string actionName, Func<ISquadBridge, SquadBridgeError> action)
    {
        if (_bridge is null)
        {
            StatusMessage = "Bridge unavailable: party controls are disabled.";
            return false;
        }
        if (IsBusy) return false;
        IsBusy = true;
        ISquadBridge bridge = _bridge;
        try
        {
        SquadBridgeError error = await Task.Run(() => SafeCall(() => action(bridge), SquadBridgeError.Internal))
            .ConfigureAwait(true);
        StatusMessage = error.IsOk() ? $"{actionName} succeeded." : $"{actionName} failed: {error.ToErrorText()}.";

        string? statusJson = await Task.Run(() => SafeCall(bridge.StatusJson, null)).ConfigureAwait(true);
        ApplyStatusJson(statusJson);
        return error.IsOk();
        }
        finally { IsBusy = false; }
    }

    private static IReadOnlyList<PartyMemberInfo> ParseMembers(JsonElement partyElement)
    {
        var members = new List<PartyMemberInfo>();
        if (!partyElement.TryGetProperty("members", out JsonElement membersElement)
            || membersElement.ValueKind != JsonValueKind.Array)
        {
            return members;
        }
        foreach (JsonElement entry in membersElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            if (!TryGetString(entry, "account_id", out string accountId) || accountId.Length == 0)
            {
                continue;
            }
            string onlineId = GetStringOrEmpty(entry, "online_id");
            bool you = GetBoolOrDefault(entry, "you");
            bool muted = GetBoolOrDefault(entry, "muted");
            members.Add(new PartyMemberInfo(accountId, onlineId, you, muted) { IsTalking = GetBoolOrDefault(entry, "talking"), AvatarUrl = SafeAvatarUri(GetStringOrEmpty(entry, "avatar_url")) });
        }
        return members;
    }

    private bool SafePartyAvailable() => SafeCall(() => _bridge?.PartyAvailable() ?? false, false);

    private static T SafeCall<T>(Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}
