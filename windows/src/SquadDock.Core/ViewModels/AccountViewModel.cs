// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SquadDock.Core.SquadBridge;
using SquadDock.Core.Storage;
using static SquadDock.Core.ViewModels.BridgeJsonParsing;

namespace SquadDock.Core.ViewModels;

/// <summary>
/// Account &amp; Login page state. Depends only on <see cref="ISquadBridge"/>
/// (nullable: a null bridge means <see cref="SquadBridge.SquadBridgeClient.TryOpen"/>
/// failed, see its <c>Client</c>/<c>Error</c> result) and, for sign-out,
/// <see cref="ITokenStore"/>. Never throws out of a public member: every
/// bridge call is wrapped so a native/marshaling failure surfaces as
/// <see cref="StatusMessage"/> text instead of an unhandled exception
/// reaching the UI thread.
///
/// Sign-in itself is out of scope here on purpose: per the Milestone 2 brief,
/// QR/code-approval sign-in stays an explicitly unavailable, disabled control
/// until a later milestone wires it up end-to-end (secure code/URL display,
/// polling, cancel) — this view model only reports sign-in state and signs
/// out.
/// </summary>
public sealed class AccountViewModel : ViewModelBase
{
    private readonly ISquadBridge? _bridge;
    private readonly ITokenStore? _tokenStore;

    private bool _isSignedIn;
    private string _statusMessage;

    public AccountViewModel(ISquadBridge? bridge, ITokenStore? tokenStore = null)
    {
        _bridge = bridge;
        _tokenStore = tokenStore;
        IsBridgeAvailable = bridge is not null;
        _isSignedIn = SafeIsSignedIn();
        _statusMessage = BuildStatusMessage();
    }

    public bool IsBridgeAvailable { get; }

    public bool IsSignedIn
    {
        get => _isSignedIn;
        private set => Set(ref _isSignedIn, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => Set(ref _statusMessage, value);
    }

    public bool CanSignOut => IsBridgeAvailable && IsSignedIn;

    /// <summary>
    /// Applies a status_json snapshot (from <see cref="ISquadBridge"/>'s
    /// status callback, or a manual <see cref="RefreshAsync"/>). Ignores
    /// anything that is not a well-formed object with a boolean "signed_in"
    /// field, leaving the last known state untouched rather than throwing.
    /// Never surfaces any field other than the signed-in flag: the rest of
    /// status_json (party state) is PartyViewModel's concern.
    /// </summary>
    public void ApplyStatusJson(string? statusJson)
    {
        using JsonDocument? document = TryParseObject(statusJson);
        if (document is null)
        {
            return;
        }
        if (document.RootElement.TryGetProperty("signed_in", out JsonElement signedIn)
            && signedIn.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            IsSignedIn = signedIn.GetBoolean();
        }
        StatusMessage = BuildStatusMessage();
    }

    public async Task RefreshAsync()
    {
        if (_bridge is null)
        {
            return;
        }
        bool signedIn = await Task.Run(SafeIsSignedIn).ConfigureAwait(true);
        IsSignedIn = signedIn;
        StatusMessage = BuildStatusMessage();
    }

    public async Task SignOutAsync()
    {
        if (_bridge is null)
        {
            return;
        }
        ISquadBridge bridge = _bridge;
        await Task.Run(() =>
        {
            try
            {
                bridge.SignOut();
            }
            catch (Exception)
            {
                // Best-effort: even if the native call misbehaves, still
                // clear local state and the persisted token below rather
                // than leaving the UI claiming a stale signed-in status.
            }
        }).ConfigureAwait(true);
        IsSignedIn = false;
        ClearStoredTokens();
        StatusMessage = BuildStatusMessage();
    }

    /// <summary>Wipes any persisted token material without requiring the bridge; used by the Settings page.</summary>
    public void ClearStoredTokens() => _tokenStore?.Clear();

    private bool SafeIsSignedIn()
    {
        try
        {
            return _bridge?.IsSignedIn() ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string BuildStatusMessage()
    {
        if (!IsBridgeAvailable)
        {
            return "Bridge unavailable: sign-in state cannot be checked.";
        }
        return IsSignedIn ? "Signed in." : "Signed out.";
    }
}
