// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using SquadDock.Core.SquadBridge;

namespace SquadDock.Core.Audio;

/// <summary>In-memory 48 kHz mono PCM capture framing. No writes or transmission until an explicit start in a live party. Stop and send are serialized so no frames can pass after Stop returns.</summary>
public sealed class CaptureGate
{
    public const int SamplesPerFrame = 960;
    private readonly object _gate = new();
    private readonly ISquadBridge _bridge;
    private readonly short[] _frame = new short[SamplesPerFrame];
    private bool _live, _active;
    private int _count;
    public CaptureGate(ISquadBridge bridge) => _bridge = bridge;
    public bool Active { get { lock (_gate) return _active; } }
    public void SetLive(bool live) { lock (_gate) { _live = live; if (!live) Reset(); } }
    public bool Start() { lock (_gate) { if (!_live || _active) return false; Reset(); _active = true; return true; } }
    public void Stop() { lock (_gate) Reset(); }
    private void Reset() { _active = false; _count = 0; Array.Clear(_frame); }
    public void SendSilence()
    {
        lock (_gate)
        {
            if (!_live || !_active) return;
            try { if (!_bridge.SendMicrophone(new short[SamplesPerFrame]).IsOk()) Reset(); }
            catch (Exception) { Reset(); }
        }
    }
    public void Feed(ReadOnlySpan<byte> pcm)
    {
        lock (_gate)
        {
            if (!_live || !_active || pcm.Length % 2 != 0) return;
            for (int i = 0; i < pcm.Length; i += 2)
            {
                _frame[_count++] = BinaryPrimitives.ReadInt16LittleEndian(pcm[i..]);
                if (_count != SamplesPerFrame) continue;
                try { if (!_bridge.SendMicrophone(_frame).IsOk()) { Reset(); return; } }
                catch (Exception) { Reset(); return; }
                _count = 0;
                Array.Clear(_frame);
            }
        }
    }
}
