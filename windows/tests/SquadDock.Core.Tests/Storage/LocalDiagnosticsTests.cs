// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Text.Json;
using SquadDock.Core.Storage;
using Xunit;

namespace SquadDock.Core.Tests.Storage;

public sealed class LocalDiagnosticsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public void DefaultOffAndNoDataUntilOptIn()
    {
        var log = new LocalDiagnostics(_dir);
        log.Write(DiagnosticOperation.Debug, DiagnosticOutcome.Started);
        Assert.False(log.Enabled);
        Assert.False(Directory.Exists(_dir));
        log.SetEnabled(true);
        log.WriteAction(HistoryAction.Login, HistoryResult.Succeeded);
        log.SetEnabled(false);
        var path = Path.Combine(_dir, "diagnostics.jsonl");
        var before = File.ReadAllText(path);
        log.WriteAction(HistoryAction.Login, HistoryResult.Failed);
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Contains("Login", before);
        Assert.Contains("Disabled", before);
        Assert.True(log.Clear());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void RotationIsBoundedConcurrentAndCompressed()
    {
        const int cap = 600;
        var log = new LocalDiagnostics(_dir, cap);
        log.SetEnabled(true);
        Parallel.For(0, 40, _ => log.WriteAction(HistoryAction.CreateParty, HistoryResult.Succeeded));
        Assert.True(log.StorageAvailable);
        var archives = Directory.GetFiles(_dir, "*.zip");
        Assert.Equal(3, archives.Length);
        Assert.InRange(new FileInfo(Path.Combine(_dir, "diagnostics.jsonl")).Length, 1, cap);
        foreach (var archive in archives)
        {
            using var zip = ZipFile.OpenRead(archive);
            var entry = Assert.Single(zip.Entries);
            Assert.Equal("diagnostics.jsonl", entry.Name);
            Assert.InRange(entry.Length, 1, cap);
            using var reader = new StreamReader(entry.Open());
            string? line;
            while ((line = reader.ReadLine()) != null) { using var valid = JsonDocument.Parse(line); }
        }
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.True(log.Clear());
        Assert.Empty(Directory.GetFiles(_dir, "*.zip"));
    }

    [Fact]
    public void InvalidEnumsAndSecretExceptionTextNeverPersist()
    {
        var log = new LocalDiagnostics(_dir);
        log.SetEnabled(true);
        string secret = "Authorization Bearer fake-secret /Users/name token";
        log.Write(DiagnosticOperation.UiAction, DiagnosticOutcome.Failed, LocalDiagnostics.Classify(new HttpRequestException(secret)));
        log.Write((DiagnosticOperation)5000, DiagnosticOutcome.Failed);
        var lines = File.ReadAllLines(Path.Combine(_dir, "diagnostics.jsonl"));
        Assert.Equal(2, lines.Length);
        Assert.Contains("Network", lines[1]);
        Assert.DoesNotContain(secret, lines[1]);
        Assert.Equal(10L * 1024 * 1024, LocalDiagnostics.MaxActiveBytes);
    }

    [Fact]
    public void WriterLockAndClearDoNotTouchUnrelatedFiles()
    {
        Directory.CreateDirectory(_dir);
        var log = new LocalDiagnostics(_dir);
        log.SetEnabled(true);
        var unrelated = Path.Combine(_dir, "diagnostics-not-ours.zip");
        File.WriteAllText(unrelated, "unrelated");
        using (var locked = new FileStream(Path.Combine(_dir, "writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            log.Write(DiagnosticOperation.UiAction, DiagnosticOutcome.Started);
            Assert.False(log.StorageAvailable);
        }
        log.Write(DiagnosticOperation.UiAction, DiagnosticOutcome.Succeeded);
        Assert.True(log.StorageAvailable);
        Assert.True(log.Clear());
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void OversizeExternalFileFailsClosed()
    {
        Directory.CreateDirectory(_dir);
        var active = Path.Combine(_dir, "diagnostics.jsonl");
        File.WriteAllBytes(active, new byte[700]);
        var log = new LocalDiagnostics(_dir, 600);
        log.SetEnabled(true);
        Assert.False(log.StorageAvailable);
        Assert.Equal(700, new FileInfo(active).Length);
        Assert.Empty(Directory.GetFiles(_dir, "*.zip"));
    }
}
