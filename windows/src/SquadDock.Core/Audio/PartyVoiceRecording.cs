// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Globalization;
using System.Threading.Channels;
using SquadDock.Core.Models;

namespace SquadDock.Core.Audio;

/// <summary>In-memory consent scope; a different party or participant set requires fresh agreement.</summary>
public sealed class RecordingPartyScope
{
    private readonly string _partyId;
    private readonly string[] _memberIds;
    private RecordingPartyScope(string partyId, string[] ids) { _partyId = partyId; _memberIds = ids; }
    public static RecordingPartyScope? Create(string? partyId, IReadOnlyList<PartyMemberInfo> members)
    {
        if (string.IsNullOrWhiteSpace(partyId) || members.Count == 0 || members.Count(m => m.IsYou) != 1 ||
            members.Any(m => string.IsNullOrWhiteSpace(m.AccountId) || !m.AccountId.All(char.IsAsciiDigit))) return null;
        string[] ids = members.Select(m => m.AccountId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) return null;
        return new RecordingPartyScope(partyId, ids);
    }
    public bool Matches(string? partyId, IReadOnlyList<PartyMemberInfo> members)
    {
        var scope = Create(partyId, members);
        return scope is not null && _partyId == scope._partyId && _memberIds.SequenceEqual(scope._memberIds, StringComparer.Ordinal);
    }
}

/// <summary>Explicitly started, local PCM16 mono 48 kHz WAV writer. It never opens an audio device,
/// sends audio, or accesses the network. The nonblocking producer stops rather than silently dropping frames.</summary>
public sealed class PartyVoiceRecording : IDisposable
{
    public const int SampleRate = 48000;
    public const int MaxFrameBytes = 48000;
    private const uint MaxDataBytes = uint.MaxValue - 37; // even PCM16 length and RIFF size fit uint32
    private readonly object _gate = new();
    private readonly FileStream _stream;
    private readonly Channel<byte[]> _pending = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
    { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly Task _writer;
    private bool _accepting = true;
    private string? _error;
    private volatile bool _completed, _finalized;
    public string FilePath { get; }
    public bool IsActive { get { lock (_gate) return _accepting; } }
    public bool IsCompleted => _completed;
    public bool IsFinalized => _finalized;
    public string? Error { get { lock (_gate) return _error; } }

    private PartyVoiceRecording(string path, FileStream stream)
    {
        FilePath = path; _stream = stream;
        WriteHeader(0);
        _writer = Task.Run(WriteAsync);
    }

    /// <summary>Only a positive consent and a valid Documents known-folder path can create a file.</summary>
    public static PartyVoiceRecording? TryStart(string documentsPath, DateTimeOffset now, bool consentConfirmed, out string? error)
    {
        error = null;
        if (!consentConfirmed) { error = "Recording consent was not confirmed."; return null; }
        if (string.IsNullOrWhiteSpace(documentsPath) || !Path.IsPathFullyQualified(documentsPath))
        { error = "Documents folder unavailable."; return null; }
        try
        {
            string folder = Path.Combine(documentsPath, "Sound recordings");
            Directory.CreateDirectory(folder);
            string stem = "Squadock_" + now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            for (int attempt = 0; attempt < 1000; attempt++)
            {
                string path = Path.Combine(folder, stem + (attempt == 0 ? "" : $"_{attempt:D3}") + ".wav");
                FileStream stream;
                try { stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536, FileOptions.SequentialScan); }
                catch (IOException) when (File.Exists(path)) { continue; }
                try { return new PartyVoiceRecording(path, stream); }
                catch { stream.Dispose(); try { File.Delete(path); } catch { } throw; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { error = "Could not create recording in Documents/Sound recordings."; return null; }
        error = "Could not create a unique recording filename.";
        return null;
    }

    /// <summary>Copies only a complete PCM16 frame into the bounded queue; never waits for disk.</summary>
    public bool TryAppend(ReadOnlySpan<byte> pcm)
    {
        lock (_gate)
        {
            if (!_accepting || pcm.Length == 0 || pcm.Length > MaxFrameBytes || (pcm.Length & 1) != 0) return false;
            if (_pending.Writer.TryWrite(pcm.ToArray())) return true;
            StopLocked("Recording stopped because the disk write queue filled.");
            return false;
        }
    }
    public void RequestStop(string? error = null) { lock (_gate) StopLocked(error); }
    private void StopLocked(string? error)
    {
        if (error is not null && _error is null) _error = error;
        _accepting = false;
        _pending.Writer.TryComplete();
    }
    public void Finish() { RequestStop(); _writer.GetAwaiter().GetResult(); }
    public void Dispose() => Finish();

    private async Task WriteAsync()
    {
        uint bytes = 0;
        try
        {
            await foreach (byte[] pcm in _pending.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (pcm.Length > MaxDataBytes - bytes)
                { RequestStop("Recording reached the WAV size limit."); break; }
                _stream.Write(pcm);
                bytes += (uint)pcm.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        { RequestStop("Recording disk write failed; the file may be incomplete."); }
        finally
        {
            try { WriteHeader(bytes); _stream.SetLength(44L + bytes); _stream.Flush(); _finalized = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            { RequestStop("Could not finalize the recording; the file may be incomplete."); }
            finally { try { _stream.Dispose(); } catch { RequestStop("Could not close the recording file."); } RequestStop(); _completed = true; }
        }
    }
    private void WriteHeader(uint bytes)
    {
        Span<byte> h = stackalloc byte[44];
        "RIFF"u8.CopyTo(h); BinaryPrimitives.WriteUInt32LittleEndian(h[4..], 36 + bytes);
        "WAVEfmt "u8.CopyTo(h[8..]); BinaryPrimitives.WriteUInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(h[20..], 1); BinaryPrimitives.WriteUInt16LittleEndian(h[22..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], SampleRate); BinaryPrimitives.WriteUInt32LittleEndian(h[28..], SampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(h[32..], 2); BinaryPrimitives.WriteUInt16LittleEndian(h[34..], 16);
        "data"u8.CopyTo(h[36..]); BinaryPrimitives.WriteUInt32LittleEndian(h[40..], bytes);
        _stream.Position = 0; _stream.Write(h);
    }
}
