// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using SquadDock.Core.Audio;
using SquadDock.Core.Models;
using Xunit;

namespace SquadDock.Core.Tests.Audio;

public sealed class PartyVoiceRecordingTests : IDisposable
{
    private readonly string _documents = Path.Combine(Path.GetTempPath(), "SquadDock-voice-test-" + Guid.NewGuid().ToString("N"));
    private readonly DateTimeOffset _time = new(2027, 1, 1, 12, 34, 56, TimeSpan.Zero);
    public void Dispose() { if (Directory.Exists(_documents)) Directory.Delete(_documents, true); }

    [Fact] public void DeclinedConsentCreatesNothing()
    {
        Assert.Null(PartyVoiceRecording.TryStart(_documents, _time, false, out var error));
        Assert.NotNull(error); Assert.False(Directory.Exists(_documents));
    }
    [Fact] public void MissingKnownFolderFailsClosed()
    {
        Assert.Null(PartyVoiceRecording.TryStart("", _time, true, out var error)); Assert.NotNull(error);
    }
    [Fact] public void WritesExactPcm16Mono48kHeaderAndFramesAndStops()
    {
        using var recording = PartyVoiceRecording.TryStart(_documents, _time, true, out var error)!;
        Assert.Null(error); Assert.NotNull(recording); Assert.True(recording.IsActive);
        Assert.Equal(Path.Combine(_documents, "Sound recordings", "Squadock_20270101_123456_000.wav"), recording.FilePath);
        byte[] frame = [1, 2, 255, 0];
        Assert.True(recording.TryAppend(frame)); frame[0] = 9; // producer owns its buffer
        Assert.False(recording.TryAppend([1])); Assert.True(recording.TryAppend([3, 4]));
        recording.Finish(); recording.Finish();
        Assert.True(recording.IsCompleted); Assert.True(recording.IsFinalized); Assert.False(recording.IsActive);
        Assert.False(recording.TryAppend([5, 6]));
        byte[] wav = File.ReadAllBytes(recording.FilePath);
        Assert.Equal(50, wav.Length); Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(42u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(4,4)));
        Assert.Equal("WAVEfmt ", System.Text.Encoding.ASCII.GetString(wav,8,8));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(20,2)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22,2)));
        Assert.Equal(48000u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(24,4)));
        Assert.Equal(96000u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(28,4)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(34,2)));
        Assert.Equal("data", System.Text.Encoding.ASCII.GetString(wav,36,4));
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(40,4)));
        Assert.Equal(new byte[] {1,2,255,0,3,4}, wav[44..]);
    }
    [Fact] public void SameTimestampNeverOverwritesEarlierRecording()
    {
        using var first = PartyVoiceRecording.TryStart(_documents, _time, true, out _)!;
        Assert.True(first.TryAppend([1,2])); first.Finish(); var before = File.ReadAllBytes(first.FilePath);
        using var second = PartyVoiceRecording.TryStart(_documents, _time, true, out _)!;
        Assert.NotEqual(first.FilePath, second.FilePath); Assert.EndsWith("_001.wav", second.FilePath);
        second.Finish(); Assert.Equal(before, File.ReadAllBytes(first.FilePath));
    }
    [Fact] public void ErrorRequestStopsFutureWritesAndFinalizesAcceptedFrames()
    {
        using var recording = PartyVoiceRecording.TryStart(_documents, _time, true, out _)!;
        Assert.True(recording.TryAppend([1,2])); recording.RequestStop("device failed");
        Assert.False(recording.TryAppend([3,4])); recording.Finish();
        Assert.Equal("device failed", recording.Error); Assert.True(recording.IsFinalized);
    }
    [Fact] public void ConsentScopeRequiresKnownRosterAndStopsOnChange()
    {
        PartyMemberInfo me = new("7", "me", true, false), other = new("9", "friend", false, false);
        Assert.Null(RecordingPartyScope.Create("p", [other])); Assert.Null(RecordingPartyScope.Create("p", [me, me]));
        Assert.Null(RecordingPartyScope.Create(null, [me, other])); Assert.Null(RecordingPartyScope.Create("p", []));
        Assert.Null(RecordingPartyScope.Create("p", [me, other with { AccountId = "unknown" }]));
        Assert.Null(RecordingPartyScope.Create("p", [me, other with { IsYou = true }]));
        var scope = RecordingPartyScope.Create("p", [me, other])!;
        Assert.True(scope.Matches("p", [other with { IsMuted = true }, me]));
        Assert.False(scope.Matches("p2", [me, other])); Assert.False(scope.Matches("p", [me]));
        Assert.False(scope.Matches("p", [me, other, new("10", "new", false, false)]));
    }
}
