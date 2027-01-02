// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED conservative machine persistence adapter. Opens only the
/// fixed, independently pre-enrolled state directory/lock/HKLM anchor. Does not
/// provision, repair, compact, delete, enroll a key, launch a process or request
/// elevation. A crash between journal append and anchor write blocks use.</summary>
internal sealed class ProtectedBetaJournalStore : IProtectedBetaJournalStore, IDisposable
{
    private const string DirectoryName = "Squadock-Beta-Journal", LockName = "writer.v1.lock";
    internal const string RegistryPath = @"SOFTWARE\SquadockBetaUpdateJournal", AnchorValue = "AnchorV2";
    private readonly string _directory;
    private readonly List<SafeFileHandle> _directoryHandles;
    private readonly SafeFileHandle _lockHandle;
    private readonly RegistryKey _software, _anchorKey;
    private readonly object _gate = new();
    private bool _disposed;

    private ProtectedBetaJournalStore(string directory, List<SafeFileHandle> directoryHandles, SafeFileHandle lockHandle,
        RegistryKey software, RegistryKey anchorKey)
    {
        _directory = directory; _directoryHandles = directoryHandles; _lockHandle = lockHandle; _software = software; _anchorKey = anchorKey;
    }

    internal static ProtectedBetaJournalStore OpenExisting()
    {
        if (!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess || !ProtectedBetaStage.IsElevatedAdminOrSystem())
            throw new UnauthorizedAccessException("Protected journal requires trusted elevated native helper.");
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(programFiles) || !Path.IsPathFullyQualified(programFiles) || programFiles.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Native local Program Files could not be verified.");
        programFiles = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programFiles));
        string root = Path.GetPathRoot(programFiles) ?? throw new IOException("Native Program Files root missing.");
        if (string.Equals(root, programFiles, StringComparison.OrdinalIgnoreCase) || new DriveInfo(root).DriveType != DriveType.Fixed)
            throw new IOException("Native Program Files must be on a fixed local drive.");
        var handles = new List<SafeFileHandle>(); SafeFileHandle? lockHandle = null;
        RegistryKey? software = null, anchorKey = null;
        try
        {
            var parents = new Stack<string>();
            for (DirectoryInfo? d = new(programFiles); d is not null; d = d.Parent) parents.Push(d.FullName);
            foreach (string parent in parents) handles.Add(ProtectedBetaStage.OpenPinnedDirectory(parent));
            if (!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(handles[^1])))
                throw new UnauthorizedAccessException("Untrusted Program Files write authority.");
            string directory = Path.Combine(programFiles, DirectoryName);
            handles.Add(ProtectedBetaStage.OpenPinnedDirectory(directory));
            if (!ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(handles[^1])))
                throw new UnauthorizedAccessException("Protected journal directory ACL is not exact.");
            // Fixed pre-created ordinary single-link lock file; exclusive handle
            // synchronizes every cooperating writer for the complete store lifetime.
            lockHandle = ProtectedBetaStage.OpenExclusiveProtectedFile(Path.Combine(directory, LockName));
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            software = machine.OpenSubKey("SOFTWARE", writable: false) ?? throw new IOException("HKLM SOFTWARE unavailable.");
            anchorKey = machine.OpenSubKey(RegistryPath, writable: true) ?? throw new IOException("Protected HKLM anchor not enrolled.");
            VerifyRegistry(software, anchorKey);
            var store = new ProtectedBetaJournalStore(directory, handles, lockHandle, software, anchorKey);
            _ = store.Read(); // missing/torn/replayed data blocks use; no repair
            return store;
        }
        catch
        {
            anchorKey?.Dispose(); software?.Dispose(); lockHandle?.Dispose();
            foreach (var handle in handles.AsEnumerable().Reverse()) handle.Dispose();
            throw;
        }
    }

    public ProtectedJournalSnapshot Read()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(_directoryHandles[^1])))
                throw new UnauthorizedAccessException("Protected journal directory ACL changed.");
            string reader = VerifyRegistry(_software, _anchorKey);
            byte[] anchorBytes = ReadAnchorBytes(); var anchor = ProtectedBetaJournalAnchor.Decode(anchorBytes); anchor.MatchReader(reader);
            var frames = ReadFrames();
            var head = BetaJournalCodec.ReadChain(frames, anchor.Revision, anchor.HeadSha256); anchor.Match(head);
            // Ensure concurrent trusted external maintenance did not replace the anchor.
            if (VerifyRegistry(_software, _anchorKey) != reader || !anchorBytes.AsSpan().SequenceEqual(ReadAnchorBytes())) throw new InvalidDataException("Protected anchor changed during read.");
            return new(frames, anchor.Revision, anchor.HeadSha256);
        }
    }

    public bool TryAppendAndAdvanceAnchor(long expectedRevision, string expectedHeadSha256,
        ReadOnlyMemory<byte> exactFrame, long newRevision, string newHeadSha256)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var current = Read();
            if (current.AnchoredRevision != expectedRevision || current.AnchoredHeadSha256 != expectedHeadSha256 ||
                newRevision != checked(expectedRevision + 1) || current.Frames.Count >= BetaJournalCodec.MaxFrames ||
                exactFrame.Length is < 1 or > BetaJournalCodec.MaxFrameBytes) return false;
            byte[] bytes = exactFrame.ToArray();
            // Revalidate the exact serialized successor, revision and serial floor
            // before any filesystem/registry mutation; reject caller claims.
            var proposed = BetaJournalCodec.ReadChain([.. current.Frames, bytes], newRevision, newHeadSha256);
            byte[] anchor = ProtectedBetaJournalAnchor.From(proposed).Encode();
            string path = FramePath(newRevision);
            // Never replace an existing frame. On disk-full/interruption leave any
            // torn residue visible, never delete it to restore an older prefix.
            using (var handle = ProtectedBetaStage.CreateProtectedFile(path))
            {
                ProtectedBetaStage.VerifyProtectedFile(handle, path);
                using var output = new FileStream(handle, FileAccess.ReadWrite, 65536, isAsync: true);
                output.Write(bytes); output.Flush(flushToDisk: true); output.Position = 0;
                if (output.Length != bytes.Length) throw new IOException("Protected journal frame length mismatch.");
                byte[] readback = new byte[bytes.Length]; output.ReadExactly(readback);
                if (!readback.AsSpan().SequenceEqual(bytes)) throw new IOException("Protected journal frame readback mismatch.");
                ProtectedBetaStage.VerifyProtectedFile(handle, path);
            }
            // Independently confirm the full on-disk successor before moving the
            // anchor. Neither a missing/torn frame nor a changed anchor is repaired.
            var beforeAnchor = ProtectedBetaJournalAnchor.Decode(ReadAnchorBytes());
            beforeAnchor.MatchReader(VerifyRegistry(_software, _anchorKey));
            beforeAnchor.Match(BetaJournalCodec.ReadChain(current.Frames, expectedRevision, expectedHeadSha256));
            var actual = BetaJournalCodec.ReadChain(ReadFrames(), newRevision, newHeadSha256);
            if (actual != proposed) throw new InvalidDataException("Protected journal successor did not persist exactly.");
            ProtectedBetaJournalAnchor.Decode(anchor).MatchReader(VerifyRegistry(_software, _anchorKey));
            // One bounded REG_BINARY replacement includes revision, digest,
            // serial floor and installation/key binding. Flush and read it back.
            _anchorKey.SetValue(AnchorValue, anchor, RegistryValueKind.Binary);
            int flushed = RegFlushKey(_anchorKey.Handle);
            if (flushed != 0) throw new Win32Exception(flushed, "Protected HKLM anchor flush failed.");
            if (!ReadAnchorBytes().AsSpan().SequenceEqual(anchor)) throw new IOException("Protected HKLM anchor readback mismatch.");
            var committed = Read();
            var confirmed = BetaJournalCodec.ReadChain(committed.Frames, committed.AnchoredRevision, committed.AnchoredHeadSha256);
            if (confirmed != proposed) throw new InvalidDataException("Protected journal append did not durably confirm exact successor.");
            return true; // no installation or recovery operation occurs here
        }
    }

    private string FramePath(long revision)
    {
        if (revision is < 0 or >= BetaJournalCodec.MaxFrames) throw new InvalidDataException("Protected journal revision exceeds bounds.");
        return Path.Combine(_directory, $"frame-{revision:D6}.json");
    }

    private IReadOnlyList<ReadOnlyMemory<byte>> ReadFrames()
    {
        var names = new List<string>(); bool sawLock = false;
        foreach (string path in Directory.EnumerateFileSystemEntries(_directory))
        {
            string name = Path.GetFileName(path);
            if (name == LockName) { if (sawLock) throw new InvalidDataException("Duplicate protected journal lock."); sawLock = true; continue; }
            if (names.Count >= BetaJournalCodec.MaxFrames) throw new InvalidDataException("Protected journal exceeds retention bounds.");
            names.Add(name);
        }
        if (!sawLock || names.Count == 0) throw new InvalidDataException("Protected journal is incomplete.");
        names.Sort(StringComparer.Ordinal);
        var frames = new List<ReadOnlyMemory<byte>>(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            string expectedPath = FramePath(i);
            if (names[i] != Path.GetFileName(expectedPath)) throw new InvalidDataException("Unexpected or missing protected journal file.");
            using var handle = ProtectedBetaStage.OpenExclusiveProtectedFile(expectedPath);
            using var file = new FileStream(handle, FileAccess.Read, 65536, isAsync: false);
            if (file.Length is < 1 or > BetaJournalCodec.MaxFrameBytes) throw new InvalidDataException("Protected journal frame size invalid.");
            byte[] bytes = new byte[(int)file.Length]; file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new InvalidDataException("Protected journal frame length changed.");
            frames.Add(bytes);
        }
        return frames;
    }

    private byte[] ReadAnchorBytes() => ReadAnchorBytes(_anchorKey.Handle);

    internal static byte[] ReadAnchorBytes(SafeRegistryHandle key)
    {
        // Query size/type before allocating; never load an unbounded corrupt
        // registry value. A concurrent type/size change fails closed.
        uint size = 0;
        int result = RegQueryValueExW(key, AnchorValue, IntPtr.Zero, out uint type, null, ref size);
        if (result != 0 || type != 3 /* REG_BINARY */ || size is < 1 or > 2048)
            throw new InvalidDataException("Protected HKLM anchor missing or invalid.");
        byte[] bytes = new byte[size]; uint actualSize = size;
        result = RegQueryValueExW(key, AnchorValue, IntPtr.Zero, out type, bytes, ref actualSize);
        if (result != 0 || type != 3 || actualSize != size) throw new InvalidDataException("Protected HKLM anchor changed during read.");
        return bytes;
    }

    internal static string VerifyRegistry(RegistryKey software, RegistryKey anchor)
    {
        VerifyRegistryPath(software.Handle, @"\REGISTRY\MACHINE\SOFTWARE");
        VerifyRegistryPath(anchor.Handle, @"\REGISTRY\MACHINE\" + RegistryPath);
        string? reader = ProtectedBetaStageAcl.AnchorReaderSid(ReadRegistryAcl(anchor.Handle));
        if (!ProtectedBetaStageAcl.IsProtectedRegistryParent(ReadRegistryAcl(software.Handle)) || reader is null)
            throw new UnauthorizedAccessException("Protected HKLM anchor parent/key ACL is not exact or trusted.");
        return reader;
    }

    internal static void VerifyRegistryPath(SafeRegistryHandle handle, string expected)
    {
        // Query actual opened key name, not RegistryKey.Name which can reflect
        // the requested path. Refuse registry symbolic-link redirection.
        const int Capacity = 4096; IntPtr buffer = Marshal.AllocHGlobal(Capacity);
        try
        {
            int status = NtQueryKey(handle, 3 /* KeyNameInformation */, buffer, Capacity, out int returned);
            if (status != 0 || returned is < 6 or > Capacity) throw new IOException("Could not verify protected registry key identity.");
            int length = Marshal.ReadInt32(buffer);
            if (length <= 0 || (length & 1) != 0 || length > returned - 4 ||
                !string.Equals(Marshal.PtrToStringUni(buffer + 4, length / 2), expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Protected registry key redirected to an unexpected path.");
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static RawSecurityDescriptor ReadRegistryAcl(SafeRegistryHandle key)
    {
        uint result = GetSecurityInfo(key, 4 /* SE_REGISTRY_KEY */, 5, out _, out _, out _, out _, out IntPtr descriptor);
        try
        {
            if (result != 0 || descriptor == IntPtr.Zero) throw new Win32Exception((int)result, "Could not verify protected registry ACL.");
            uint size = GetSecurityDescriptorLength(descriptor);
            if (size is < 20 or > 65536) throw new InvalidDataException("Protected registry ACL size invalid.");
            byte[] bytes = new byte[size]; Marshal.Copy(descriptor, bytes, 0, (int)size); return new(bytes, 0);
        }
        finally { if (descriptor != IntPtr.Zero) _ = LocalFree(descriptor); }
    }

    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(ProtectedBetaJournalStore)); }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return; _disposed = true;
            _anchorKey.Dispose(); _software.Dispose(); _lockHandle.Dispose();
            foreach (var handle in _directoryHandles.AsEnumerable().Reverse()) handle.Dispose();
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryKey(SafeRegistryHandle key, int informationClass, IntPtr information, int length, out int resultLength);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeRegistryHandle handle, uint objectType, uint securityInformation, out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(SafeRegistryHandle key, string name, IntPtr reserved, out uint type, [Out] byte[]? data, ref uint size);
    [DllImport("advapi32.dll")]
    private static extern int RegFlushKey(SafeRegistryHandle key);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
