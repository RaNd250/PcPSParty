// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SquadDock.Core.SquadBridge;

namespace SquadDock.Core.Storage;

public enum DiagnosticOperation { Debug, Bridge, AccountState, PartyState, LocalAction, UiAction, PartyPoll, ApprovalBrowser, ApprovalClipboard, MicrophoneTest, SpeakerTest, UpdateCheck }
public enum DiagnosticOutcome { Started, Succeeded, Failed, Enabled, Disabled, Available, Unavailable, SignedIn, SignedOut, StatusUnknown, Idle, Joining, Connecting, Live, Leaving, Left, Requested, On, Off, Cancelled, Unknown }
public enum DiagnosticLevel { Debug, Info, Warning, Error }
public enum DiagnosticError { None, Timeout, Cancelled, AccessDenied, Io, Network, InvalidData, Unsupported, Unexpected, OperationRejected }

/// <summary>Local diagnostic JSON-lines writer. Only typed fields can cross its
/// boundary; exception text, arbitrary payloads, identifiers and audio are excluded.</summary>
public sealed class LocalDiagnostics
{
    public const long MaxActiveBytes = 10L * 1024 * 1024;
    public const int MaxArchives = 3;
    private readonly string? _directory;
    private readonly long _limit;
    private readonly object _gate = new();
    private bool _enabled, _storageAvailable = true;
    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    public LocalDiagnostics(string? directory) : this(directory, MaxActiveBytes) { }
    internal LocalDiagnostics(string? directory, long limit)
    {
        if (limit < 256 || limit > MaxActiveBytes) throw new ArgumentOutOfRangeException(nameof(limit));
        _directory = directory;
        _storageAvailable = directory is not null;
        _limit = limit;
    }
    public bool Enabled { get { lock (_gate) return _enabled; } }
    public bool StorageAvailable { get { lock (_gate) return _storageAvailable; } }
    private string Active => Path.Combine(_directory!, "diagnostics.jsonl");
    private string LockPath => Path.Combine(_directory!, "writer.lock");

    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_enabled == enabled) return;
            if (enabled)
            {
                _enabled = true;
                Write(DiagnosticOperation.Debug, DiagnosticOutcome.Enabled);
            }
            else
            {
                Write(DiagnosticOperation.Debug, DiagnosticOutcome.Disabled);
                _enabled = false;
            }
        }
    }

    public static DiagnosticError Classify(Exception error) => error switch
    {
        TimeoutException => DiagnosticError.Timeout,
        OperationCanceledException => DiagnosticError.Cancelled,
        UnauthorizedAccessException => DiagnosticError.AccessDenied,
        InvalidDataException or JsonException => DiagnosticError.InvalidData,
        HttpRequestException => DiagnosticError.Network,
        IOException => DiagnosticError.Io,
        NotSupportedException => DiagnosticError.Unsupported,
        _ => DiagnosticError.Unexpected
    };

    private sealed record Entry(DateTimeOffset Timestamp, DiagnosticLevel Level, DiagnosticOperation Operation,
        DiagnosticOutcome Outcome, DiagnosticError Error, HistoryAction? Action, HistoryResult? ActionResult, SquadBridgeError? BridgeCode);

    public void WriteAction(HistoryAction action, HistoryResult result)
    {
        if (!Enum.IsDefined(action) || !Enum.IsDefined(result)) return;
        Write(DiagnosticOperation.LocalAction,
            result == HistoryResult.Failed ? DiagnosticOutcome.Failed : DiagnosticOutcome.Requested,
            result == HistoryResult.Failed ? DiagnosticError.OperationRejected : DiagnosticError.None,
            action, result);
    }

    public void Write(DiagnosticOperation operation, DiagnosticOutcome outcome, DiagnosticError error = DiagnosticError.None,
        HistoryAction? action = null, HistoryResult? actionResult = null, SquadBridgeError? bridgeCode = null)
    {
        lock (_gate)
        {
            if (_directory is null || !_enabled || !Enum.IsDefined(operation) || !Enum.IsDefined(outcome) || !Enum.IsDefined(error) ||
                (action.HasValue && !Enum.IsDefined(action.Value)) || (actionResult.HasValue && !Enum.IsDefined(actionResult.Value)) ||
                (bridgeCode.HasValue && !Enum.IsDefined(bridgeCode.Value))) return;
            try
            {
                var level = outcome == DiagnosticOutcome.Failed ? DiagnosticLevel.Error :
                    outcome is DiagnosticOutcome.Unavailable or DiagnosticOutcome.StatusUnknown ? DiagnosticLevel.Warning :
                    operation is DiagnosticOperation.Bridge or DiagnosticOperation.Debug or DiagnosticOperation.LocalAction ? DiagnosticLevel.Info : DiagnosticLevel.Debug;
                var entry = new Entry(DateTimeOffset.UtcNow, level, operation, outcome, error, action, actionResult, bridgeCode);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions);
                if (bytes.Length + 1 > _limit) { _storageAvailable = false; return; }
                Directory.CreateDirectory(_directory!);
                // Across windows/processes, only one writer may own the directory lock.
                using var fileLock = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                CleanupTemps();
                PruneArchives(MaxArchives);
                long length = File.Exists(Active) ? new FileInfo(Active).Length : 0;
                // Do not read/compress unexpectedly large external files, or append beyond the cap.
                if (length > _limit) { _storageAvailable = false; return; }
                if (length > 0 && length + bytes.Length + 1 > _limit) Rotate();
                using var output = new FileStream(Active, FileMode.Append, FileAccess.Write, FileShare.Read);
                output.Write(bytes); output.WriteByte((byte)'\n');
                _storageAvailable = true;
            }
            catch (Exception) { _storageAvailable = false; }
        }
    }

    private IEnumerable<FileInfo> Archives() => new DirectoryInfo(_directory!).EnumerateFiles("diagnostics-*.zip")
        .Where(f => Regex.IsMatch(f.Name, @"\Adiagnostics-[0-9]{21}-[0-9a-f]{32}\.zip\z"))
        .OrderBy(f => f.Name, StringComparer.Ordinal);

    private void PruneArchives(int keep)
    {
        var existing = Archives().ToArray();
        foreach (var old in existing.Take(Math.Max(0, existing.Length - keep))) old.Delete();
    }

    private void CleanupTemps()
    {
        foreach (var temp in Directory.EnumerateFiles(_directory!, "diagnostics-*.zip.tmp"))
            if (Regex.IsMatch(Path.GetFileName(temp), @"\Adiagnostics-[0-9]{21}-[0-9a-f]{32}\.zip\.tmp\z"))
                File.Delete(temp);
    }

    private void Rotate()
    {
        string final = Path.Combine(_directory!, $"diagnostics-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}.zip");
        string temp = final + ".tmp";
        // Complete and close compressed data first; retain original if ZIP creation failed.
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(Active, "diagnostics.jsonl", CompressionLevel.Fastest);
            }
            PruneArchives(MaxArchives - 1);
            File.Move(temp, final);
            File.Delete(Active);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public bool Clear()
    {
        lock (_gate)
        {
            if (_directory is null) return false;
            try
            {
                if (!Directory.Exists(_directory)) { _storageAvailable = true; return true; }
                using var fileLock = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                File.Delete(Active);
                PruneArchives(0);
                CleanupTemps();
                _storageAvailable = true;
                return true;
            }
            catch (Exception) { _storageAvailable = false; return false; }
        }
    }
}
