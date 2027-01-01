// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;

namespace SquadDock.Core.Storage;

// Typed allowlist: no arbitrary strings, account/party IDs, names, credentials or message/audio data.
public enum HistoryAction { Login, CancelLogin, SignOut, CreateParty, JoinParty, LeaveParty, InviteFriends, AcceptPartyInvite, AcceptGameInvite, Microphone, MuteMic, Speaker, SpeakerMute, ClearSession }
public enum HistoryResult { Started, Succeeded, Failed, Cancelled, On, Off, Requested }
public sealed record HistoryEntry(DateTimeOffset Timestamp, HistoryAction Action, HistoryResult Result, int? Count)
{
    public string Summary => $"{Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {Action switch
    {
        HistoryAction.CancelLogin => "Cancel sign-in", HistoryAction.SignOut => "Sign out",
        HistoryAction.CreateParty => "Create party", HistoryAction.JoinParty => "Join party",
        HistoryAction.LeaveParty => "Leave party", HistoryAction.InviteFriends => "Invite friends",
        HistoryAction.AcceptPartyInvite => "Accept party invitation", HistoryAction.AcceptGameInvite => "Accept game invitation",
        HistoryAction.MuteMic => "Microphone mute", HistoryAction.SpeakerMute => "Speaker mute",
        HistoryAction.ClearSession => "Clear local session data", _ => Action.ToString()
    }} · {Result}" + (Count is int count ? $" ({count})" : "");
}
public sealed class LocalActionHistory
{
    public const int Limit = 200;
    private const int MaxBytes = 512 * 1024;
    private readonly string? _path;
    private readonly List<HistoryEntry> _entries = new();
    public bool StorageAvailable { get; private set; } = true;
    public IReadOnlyList<HistoryEntry> Entries => _entries.ToArray();
    public LocalActionHistory(string? path)
    {
        _path = path;
        if (path is null) { StorageAvailable = false; return; }
        try
        {
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length > MaxBytes) { StorageAvailable = false; return; }
            var json = JsonSerializer.Deserialize<List<PersistedEntry>>(File.ReadAllText(path)) ?? [];
            foreach (var e in json.Take(Limit))
                if (Enum.IsDefined(e.Action) && Enum.IsDefined(e.Result) && ValidCount(e.Action, e.Count))
                    _entries.Add(new(e.Timestamp, e.Action, e.Result, e.Count));
        }
        catch (Exception) { StorageAvailable = false; }
    }
    private sealed record PersistedEntry(DateTimeOffset Timestamp, HistoryAction Action, HistoryResult Result, int? Count);
    private static bool ValidCount(HistoryAction action, int? count) => count is null ||
        action == HistoryAction.InviteFriends && count is >= 1 and <= 10000;
    public void Add(HistoryAction action, HistoryResult result, int? count = null, DateTimeOffset? now = null)
    {
        if (!Enum.IsDefined(action) || !Enum.IsDefined(result) || !ValidCount(action, count)) return;
        _entries.Insert(0, new(now ?? DateTimeOffset.UtcNow, action, result, count));
        if (_entries.Count > Limit) _entries.RemoveRange(Limit, _entries.Count - Limit);
        Save();
    }
    public void Clear()
    {
        _entries.Clear();
        if (_path is null) { StorageAvailable = false; return; }
        try { File.Delete(_path); StorageAvailable = true; }
        catch (Exception) { StorageAvailable = false; }
    }
    private void Save()
    {
        if (_path is null) { StorageAvailable = false; return; }
        string tmp = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
            File.WriteAllText(tmp, JsonSerializer.Serialize(_entries.Select(e => new PersistedEntry(e.Timestamp,e.Action,e.Result,e.Count))));
            File.Move(tmp, _path, true); StorageAvailable = true;
        }
        catch (Exception) { StorageAvailable = false; try { File.Delete(tmp); } catch (Exception) { } }
    }
}
