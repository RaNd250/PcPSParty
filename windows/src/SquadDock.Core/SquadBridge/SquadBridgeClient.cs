// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;

namespace SquadDock.Core.SquadBridge;

/// <summary>
/// Safe managed wrapper around the native squadbridge handle. Construct with
/// <see cref="TryOpen"/> (mirrors pcpsparty/squadbridge.py's SquadBridge.try_open:
/// never throws, returns a reason string on failure instead). Status/playback
/// delegates passed to <see cref="TryOpen"/> may be invoked on bridge-owned
/// native threads at any time; callers must not call back into this client
/// from them and must not block.
/// </summary>
public sealed partial class SquadBridgeClient : ISquadBridge, IConversationBridge
{
    private readonly ISquadBridgeNativeApi _native;
    private readonly object _gate = new();

    // Kept alive for the client's lifetime: the CLR creates an unmanaged
    // thunk for each delegate that the native side holds a function pointer
    // to for as long as the bridge is open, so the delegate objects (and the
    // GCHandle pins below, as defence in depth against a delegate being
    // collected between Open returning and the handle field being set) must
    // not become collectible before sb_close runs.
    private readonly SquadBridgeNative.SbStatusFn? _statusTrampoline;
    private readonly SquadBridgeNative.SbPlaybackFn? _playbackTrampoline;
    private GCHandle _statusHandle;
    private GCHandle _playbackHandle;

    private IntPtr _handle;
    private bool _disposed;

    private SquadBridgeClient(IntPtr handle, ISquadBridgeNativeApi native,
        SquadBridgeNative.SbStatusFn? statusTrampoline, SquadBridgeNative.SbPlaybackFn? playbackTrampoline,
        GCHandle statusHandle, GCHandle playbackHandle)
    {
        _handle = handle;
        _native = native;
        _statusTrampoline = statusTrampoline;
        _playbackTrampoline = playbackTrampoline;
        _statusHandle = statusHandle;
        _playbackHandle = playbackHandle;
    }

    /// <summary>
    /// Opens a bridge against the real native library. Either callback may be
    /// omitted. Returns <c>(null, reason)</c> on failure instead of throwing,
    /// so a missing or incompatible native library degrades the caller's UI
    /// rather than crashing it (same contract as the Python binding).
    /// </summary>
    /// <param name="onStatus">status_json (UTF-8, decoded) delivered on a bridge thread.</param>
    /// <param name="onPlayback">PCM samples (copied out of native memory) delivered on a bridge thread.</param>
    public static (SquadBridgeClient? Client, string? Error) TryOpen(
        Action<string>? onStatus = null,
        Action<ReadOnlyMemory<short>>? onPlayback = null)
        => TryOpen(onStatus, onPlayback, new SquadBridgeNativeApi());

    /// <summary>Test-only entry point: injects a fake native function table instead of the real DLL.</summary>
    internal static (SquadBridgeClient? Client, string? Error) TryOpen(
        Action<string>? onStatus,
        Action<ReadOnlyMemory<short>>? onPlayback,
        ISquadBridgeNativeApi nativeApi)
    {
        ISquadBridgeNativeApi native = nativeApi ?? throw new ArgumentNullException(nameof(nativeApi));
        SquadBridgeNative.SbStatusFn? statusTrampoline = null;
        SquadBridgeNative.SbPlaybackFn? playbackTrampoline = null;
        GCHandle statusHandle = default;
        GCHandle playbackHandle = default;

        if (onStatus is not null)
        {
            // This trampoline is invoked by native code on a bridge-owned thread:
            // an exception escaping here would cross back into native code and
            // crash the process, so a throwing subscriber must never propagate.
            statusTrampoline = (statusJsonUtf8, _) =>
            {
                try
                {
                    onStatus(statusJsonUtf8 == IntPtr.Zero
                        ? string.Empty
                        : Marshal.PtrToStringUTF8(statusJsonUtf8) ?? string.Empty);
                }
                catch (Exception)
                {
                    // Contained: never let a subscriber's exception cross back into native code.
                }
            };
            statusHandle = GCHandle.Alloc(statusTrampoline);
        }

        if (onPlayback is not null)
        {
            // Same exception boundary as statusTrampoline above.
            playbackTrampoline = (samples, count, _) =>
            {
                try
                {
                    int n = count > (nuint)int.MaxValue ? int.MaxValue : (int)count;
                    if (samples == IntPtr.Zero || n == 0)
                    {
                        onPlayback(ReadOnlyMemory<short>.Empty);
                        return;
                    }
                    // samples is only valid for the duration of this call: copy now.
                    short[] copy = new short[n];
                    Marshal.Copy(samples, copy, 0, n);
                    onPlayback(copy);
                }
                catch (Exception)
                {
                    // Contained: never let a subscriber's exception cross back into native code.
                }
            };
            playbackHandle = GCHandle.Alloc(playbackTrampoline);
        }

        IntPtr handle;
        IntPtr errOut;
        try
        {
            handle = native.Open(statusTrampoline, playbackTrampoline, IntPtr.Zero, out errOut);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // The native library is missing or incompatible: degrade to a
            // (null, reason) result instead of throwing, same contract as
            // pcpsparty/squadbridge.py's SquadBridge.try_open.
            if (statusHandle.IsAllocated) statusHandle.Free();
            if (playbackHandle.IsAllocated) playbackHandle.Free();
            return (null, DescribeNativeLoadFailure(ex));
        }
        catch
        {
            if (statusHandle.IsAllocated) statusHandle.Free();
            if (playbackHandle.IsAllocated) playbackHandle.Free();
            throw;
        }

        if (handle == IntPtr.Zero)
        {
            string? message = errOut == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(errOut);
            if (statusHandle.IsAllocated) statusHandle.Free();
            if (playbackHandle.IsAllocated) playbackHandle.Free();
            return (null, message ?? "bridge refused to open");
        }

        var client = new SquadBridgeClient(handle, native, statusTrampoline, playbackTrampoline,
            statusHandle, playbackHandle);
        return (client, null);
    }

    /// <summary>
    /// A short, sanitized reason for a native load failure: never includes the
    /// raw exception text (which can contain a local file system path).
    /// </summary>
    private static string DescribeNativeLoadFailure(Exception ex) => ex switch
    {
        DllNotFoundException => "native squadbridge library not found",
        EntryPointNotFoundException => "native squadbridge library is missing required exports",
        BadImageFormatException => "native squadbridge library is incompatible (wrong architecture or corrupt)",
        _ => "native squadbridge library failed to load",
    };

    public bool IsClosed
    {
        get { lock (_gate) { return _disposed; } }
    }

    public bool IsSignedIn()
    {
        lock (_gate)
        {
            return !_disposed && _native.IsSignedIn(_handle) != 0;
        }
    }

    public bool PartyAvailable()
    {
        lock (_gate)
        {
            return !_disposed && _native.PartyAvailable(_handle) != 0;
        }
    }

    public SquadBridgeError SignInNpsso(string npsso)
    {
        if (string.IsNullOrEmpty(npsso))
        {
            return SquadBridgeError.InvalidArg;
        }
        lock (_gate)
        {
            InvalidateConversationSessionLocked();
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.SignInNpsso(_handle, npsso).ToSquadBridgeError();
        }
    }

    public void SignOut()
    {
        lock (_gate)
        {
            InvalidateConversationSessionLocked();
            if (_disposed) return;
            _native.SignOut(_handle);
        }
    }

    public SquadBridgeError QrSignInStart(string? deviceName = null)
    {
        lock (_gate)
        {
            InvalidateConversationSessionLocked();
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.QrSignInStart(_handle, deviceName).ToSquadBridgeError();
        }
    }

    public void QrSignInCancel()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _native.QrSignInCancel(_handle);
        }
    }

    public SquadBridgeJsonResult QrState() => ReadJson(_native.QrStateJson);

    public SquadBridgeError Join(string partyId, bool bridgeOnly)
    {
        if (string.IsNullOrEmpty(partyId))
        {
            return SquadBridgeError.InvalidParty;
        }
        lock (_gate)
        {
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.Join(_handle, partyId, bridgeOnly ? 1 : 0).ToSquadBridgeError();
        }
    }

    public SquadBridgeError Leave()
    {
        lock (_gate)
        {
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.Leave(_handle).ToSquadBridgeError();
        }
    }

    public SquadBridgeError EnableMicrophone()
    {
        lock (_gate)
        {
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.EnableMicrophone(_handle).ToSquadBridgeError();
        }
    }

    public SquadBridgeError Mute()
    {
        lock (_gate)
        {
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.Mute(_handle).ToSquadBridgeError();
        }
    }

    public SquadBridgeError SendMicrophone(ReadOnlySpan<short> samples)
    {
        lock (_gate)
        {
            if (_disposed) return SquadBridgeError.NotOpen;
            // 20 ms at 48 kHz mono, matching SAMPLES_PER_FRAME in squadbridge.py;
            // the native side also validates, this just avoids a pointless call.
            if (samples.Length != 960) return SquadBridgeError.InvalidArg;
            return _native.SendMicrophone(_handle, samples.ToArray(), (nuint)samples.Length).ToSquadBridgeError();
        }
    }

    public string? StatusJson()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            IntPtr raw = _native.StatusJson(_handle);
            if (raw == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(raw);
            }
            finally
            {
                _native.FreeString(raw);
            }
        }
    }

    public SquadBridgeJsonResult FriendsJson() => ReadJson(_native.FriendsJson);

    public SquadBridgeJsonResult InvitationsJson() => ReadJson(_native.InvitationsJson);

    public SquadBridgeError AcceptInvitation(string kind, string sessionId)
    {
        if (string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(sessionId))
        {
            return SquadBridgeError.InvalidArg;
        }
        lock (_gate)
        {
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.AcceptInvitation(_handle, kind, sessionId).ToSquadBridgeError();
        }
    }

    public SquadBridgeError StartParty(bool bridgeOnly)
    {
        lock (_gate)
        {
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.StartParty(_handle, bridgeOnly ? 1 : 0).ToSquadBridgeError();
        }
    }

    public SquadBridgeError InviteFriends(string accountIdsCsv)
    {
        lock (_gate)
        {
            if (_disposed) return SquadBridgeError.NotOpen;
            return _native.InviteFriends(_handle, accountIdsCsv ?? string.Empty).ToSquadBridgeError();
        }
    }

    private delegate int JsonCall(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut);

    private SquadBridgeJsonResult ReadJson(JsonCall call)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return new SquadBridgeJsonResult(null, SquadBridgeError.NotOpen, null);
            }
            int code = call(_handle, out IntPtr jsonOut, out IntPtr errOut);
            SquadBridgeError error = code.ToSquadBridgeError();
            if (error != SquadBridgeError.Ok || jsonOut == IntPtr.Zero)
            {
                string? message = errOut == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(errOut);
                return new SquadBridgeJsonResult(null,
                    error == SquadBridgeError.Ok ? SquadBridgeError.Internal : error, message);
            }
            try
            {
                string json = Marshal.PtrToStringUTF8(jsonOut) ?? string.Empty;
                return new SquadBridgeJsonResult(json, SquadBridgeError.Ok, null);
            }
            finally
            {
                _native.FreeString(jsonOut);
            }
        }
    }

    /// <summary>Idempotent: a second call is a no-op, matching pcpsparty's close().</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            InvalidateConversationSessionLocked();
            if (_disposed) return;
            _disposed = true;
            if (_handle != IntPtr.Zero)
            {
                _native.Close(_handle);
                _handle = IntPtr.Zero;
            }
            if (_statusHandle.IsAllocated) _statusHandle.Free();
            if (_playbackHandle.IsAllocated) _playbackHandle.Free();
        }
    }
}
