// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;
using SquadDock.Core.Audio;
using SquadDock.Core.SquadBridge;

namespace Squadock.Mac.Audio;

// Default CoreAudio devices only. Hardware testing and UI composition are
// required before exposing these controls to users. No recording by default.
internal sealed class MacPartyAudio : IDisposable
{
    private readonly CaptureGate _capture;
    private readonly object _gate = new();
    private readonly short[] _frame = new short[CaptureGate.SamplesPerFrame];
    private IntPtr _input, _output;
    private Timer? _timer;
    private bool _live, _muted, _disposed;
    private float _volume = 1f;

    internal MacPartyAudio(ISquadBridge bridge) => _capture = new CaptureGate(bridge);

    internal void SetLive(bool live)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _live = live;
            _capture.SetLive(live);
            if (!live) { StopMic(); StopSpeaker(); }
        }
    }

    internal static Task<bool> RequestMicPermissionAsync(bool userInitiated)
    {
        if (!userInitiated || !OperatingSystem.IsMacOS()) return Task.FromResult(false);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        GCHandle handle = GCHandle.Alloc(completion);
        try { Native.RequestPermission(PermissionComplete, GCHandle.ToIntPtr(handle)); }
        catch { handle.Free(); throw; }
        return completion.Task;
    }
    private static readonly Native.PermissionCallback PermissionComplete = (allowed, ctx) =>
    {
        var handle = GCHandle.FromIntPtr(ctx);
        var completion = (TaskCompletionSource<bool>)handle.Target!;
        handle.Free();
        completion.TrySetResult(allowed == 1);
    };

    internal bool StartMic(bool explicitConsent)
    {
        lock (_gate)
        {
            if (_disposed || !_live || !explicitConsent || _input != IntPtr.Zero ||
                Native.MicAuthorized() != 1 || !_capture.Start()) return false;
            try
            {
                _input = Native.Open(1, 1, out _);
                if (_input == IntPtr.Zero) { _capture.Stop(); return false; }
                _timer = new Timer(_ => DrainInput(), null, 0, 20);
                return true;
            }
            catch { StopMic(); return false; }
        }
    }
    private void DrainInput()
    {
        // Prevent queued timer callbacks from accumulating behind a slow
        // network send. AudioQueue callbacks never call managed networking.
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (!_live || _input == IntPtr.Zero || !_capture.Active) return;
            if (Native.Active(_input) != 1) { StopMic(); return; }
            int count = Native.Read(_input, _frame, (uint)_frame.Length);
            if (count > 0) _capture.Feed(MemoryMarshal.AsBytes(_frame.AsSpan(0, count)));
            if (count < 0 || !_capture.Active) StopMic();
        }
        catch { StopMic(); }
        finally { Array.Clear(_frame); Monitor.Exit(_gate); }
    }

    internal void StopMic()
    {
        lock (_gate)
        {
            _capture.Stop();
            _timer?.Dispose(); _timer = null;
            IntPtr input = _input; _input = IntPtr.Zero;
            if (input != IntPtr.Zero) Native.Close(input);
        }
    }
    internal bool StartSpeaker(bool userInitiated)
    {
        lock (_gate)
        {
            if (_disposed || !_live || !userInitiated || _muted) return false;
            if (_output != IntPtr.Zero) return Native.Active(_output) == 1;
            _output = Native.Open(0, 1, out _);
            if (_output == IntPtr.Zero) return false;
            if (Native.Volume(_output, _volume) != 0) { StopSpeaker(); return false; }
            return true;
        }
    }
    internal void FeedPlayback(ReadOnlyMemory<short> samples)
    {
        lock (_gate)
        {
            if (!_live || _muted || _output == IntPtr.Zero || samples.IsEmpty || samples.Length > 24000) return;
            if (Native.Write(_output, samples.ToArray(), (uint)samples.Length) < 0) StopSpeaker();
        }
    }
    internal void SetSpeakerMuted(bool mute)
    {
        lock (_gate)
        {
            _muted = mute;
            // Discard all queued speech on mute, never replay stale audio.
            // Unmute requires a fresh explicit StartSpeaker.
            if (mute) StopSpeaker();
        }
    }
    internal void SetSpeakerVolume(double percentage)
    {
        if (!double.IsFinite(percentage)) return;
        lock (_gate)
        {
            _volume = (float)(Math.Clamp(percentage, 0, 100) / 100);
            if (_output != IntPtr.Zero && Native.Volume(_output, _volume) != 0) StopSpeaker();
        }
    }
    internal void StopSpeaker()
    {
        lock (_gate)
        {
            IntPtr output = _output; _output = IntPtr.Zero;
            if (output != IntPtr.Zero) Native.Close(output);
        }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            SetLive(false);
            _disposed = true;
        }
    }
    internal static int SelfTest() => Native.SelfTest();

    private static class Native
    {
        private const string Lib = "libsquadock_macos_audio.dylib";
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void PermissionCallback(int result, IntPtr context);
        [DllImport(Lib, EntryPoint = "squadock_request_mic_permission")] internal static extern void RequestPermission(PermissionCallback cb, IntPtr ctx);
        [DllImport(Lib, EntryPoint = "squadock_mic_authorized")] internal static extern int MicAuthorized();
        [DllImport(Lib, EntryPoint = "squadock_audio_open")] internal static extern IntPtr Open(int input, int explicitConsent, out int error);
        [DllImport(Lib, EntryPoint = "squadock_audio_close")] internal static extern void Close(IntPtr state);
        [DllImport(Lib, EntryPoint = "squadock_audio_active")] internal static extern int Active(IntPtr state);
        [DllImport(Lib, EntryPoint = "squadock_audio_read")] internal static extern int Read(IntPtr state, [Out] short[] samples, uint cap);
        [DllImport(Lib, EntryPoint = "squadock_audio_write")] internal static extern int Write(IntPtr state, [In] short[] samples, uint count);
        [DllImport(Lib, EntryPoint = "squadock_audio_volume")] internal static extern int Volume(IntPtr state, float volume);
        [DllImport(Lib, EntryPoint = "squadock_audio_selftest")] internal static extern int SelfTest();
    }
}
