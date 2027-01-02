// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED read-only installed closure lease. Requires trusted protected
/// journal identity and signed inventory digest from the helper, not IPC. Keeps
/// all ordinary directory and file handles pinned with no delete/write sharing
/// until disposed. No execution, launch authorization or Healthy claim.</summary>
internal sealed class ProtectedInstalledClosure : IDisposable
{
    private const string InstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{8F9DAEA0-04C5-4A3F-9D1A-EE07D87A5A9A}_is1";
    private readonly List<SafeFileHandle> _directories;
    private readonly List<RegistryKey> _registry;
    private readonly Dictionary<string, OpenFile> _files;
    private sealed record OpenFile(string AbsolutePath, FileStream Stream);
    internal JournalObservation Observation { get; }
    private bool _disposed;

    private ProtectedInstalledClosure(List<SafeFileHandle> directories, List<RegistryKey> registry,
        Dictionary<string, OpenFile> files, JournalObservation observation)
    { _directories = directories; _registry = registry; _files = files; Observation = observation; }

    internal static ProtectedInstalledClosure Probe(Guid protectedInstallId, JournalArtifact expected,
        string expectedSignedInventorySha256, CancellationToken ct = default)
    {
        if (protectedInstallId == Guid.Empty || expected.PayloadClosureSha256 != expectedSignedInventorySha256 ||
            !Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess || !ProtectedBetaStage.IsElevatedAdminOrSystem())
            throw new UnauthorizedAccessException("Trusted native protected install identity is required.");
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(programFiles) || !Path.IsPathFullyQualified(programFiles) || programFiles.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Native local Program Files could not be verified.");
        programFiles = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programFiles));
        string drive = Path.GetPathRoot(programFiles) ?? throw new IOException("Native Program Files root missing.");
        if (string.Equals(drive, programFiles, StringComparison.OrdinalIgnoreCase) || new DriveInfo(drive).DriveType != DriveType.Fixed)
            throw new IOException("Native Program Files must be on a fixed local drive.");
        string install = Path.Combine(programFiles, "Squadock");
        var directories = new List<SafeFileHandle>(); var registry = new List<RegistryKey>();
        var files = new Dictionary<string, OpenFile>(StringComparer.Ordinal);
        try
        {
            var parents = new Stack<string>();
            for (DirectoryInfo? d = new(programFiles); d is not null; d = d.Parent) parents.Push(d.FullName);
            foreach (string parent in parents) directories.Add(ProtectedBetaStage.OpenPinnedDirectory(parent));
            int protectedDirectoryStart = directories.Count - 1;
            if (!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(directories[^1])))
                throw new UnauthorizedAccessException("Program Files has untrusted effective write authority.");
            PinInstalledDirectory(install, directories);
            OpenProtectedRegistration(registry);
            string stem = VerifyRegistration(registry, install, expected.Version);
            string inventoryPath = Path.Combine(install, ManagedPayloadInventory.FileName);
            OpenFile inventoryFile = Open(inventoryPath, ManagedPayloadInventory.FileName, files);
            byte[] inventoryBytes = ReadBounded(inventoryFile.Stream, ManagedPayloadInventory.MaxBytes);
            var inventory = ManagedPayloadInventory.ParseVerified(inventoryBytes, expectedSignedInventorySha256);
            var expectedDirectories = InstalledPayloadProbePolicy.ExpectedDirectories(inventory);
            var expectedFiles = new HashSet<string>(inventory.Select(e => e.RelativePath), StringComparer.Ordinal);
            if (expectedFiles.Contains(stem + ".exe") || expectedFiles.Contains(stem + ".dat") || expectedFiles.Contains(stem + ".msg"))
                throw new InvalidDataException("Managed inventory conflicts with independently identified uninstaller files.");
            expectedFiles.Add(ManagedPayloadInventory.FileName);
            expectedFiles.Add(stem + ".exe"); expectedFiles.Add(stem + ".dat"); expectedFiles.Add(stem + ".msg");
            var observed = new List<ManagedPayloadEntry>();
            var seenDirectories = new HashSet<string>(StringComparer.Ordinal);
            var folderSnapshots = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var work = new Stack<(string AbsolutePath, string RelativePath)>(); work.Push((install, ""));
            long totalBytes = 0;
            while (work.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var folder = work.Pop(); var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (string path in Directory.EnumerateFileSystemEntries(folder.AbsolutePath))
                {
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(path), relative = folder.RelativePath.Length == 0 ? name : folder.RelativePath + "/" + name;
                    if (names.Count >= ManagedPayloadInventory.MaxFiles + InstalledPayloadProbePolicy.MaxDirectories + 4 ||
                        !names.Add(name) || !ManagedPayloadInventory.SafeRelativePath(relative)) throw new InvalidDataException("Invalid installed closure path/count.");
                    FileAttributes attrs = File.GetAttributes(path);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) throw new IOException("Installed closure contains a reparse point.");
                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        if (!expectedDirectories.Contains(relative) || !seenDirectories.Add(relative) || seenDirectories.Count > InstalledPayloadProbePolicy.MaxDirectories)
                            throw new InvalidDataException("Unexpected or aliased installed directory.");
                        PinInstalledDirectory(path, directories); work.Push((path, relative)); continue;
                    }
                    if (!expectedFiles.Contains(relative) || observed.Count >= ManagedPayloadInventory.MaxFiles + 4)
                        throw new InvalidDataException("Unexpected installed file or excess closure count.");
                    OpenFile file = relative == ManagedPayloadInventory.FileName ? inventoryFile : Open(path, relative, files);
                    long size = file.Stream.Length;
                    if (size < 0 || size > InstalledPayloadProbePolicy.MaxFileBytes || size > InstalledPayloadProbePolicy.MaxTotalBytes - totalBytes)
                        throw new InvalidDataException("Installed closure exceeds byte bounds.");
                    totalBytes += size;
                    observed.Add(new(relative, HashFile(file.Stream, ct)));
                }
                folderSnapshots.Add(folder.AbsolutePath, names);
            }
            if (!seenDirectories.SetEquals(expectedDirectories) || !ManagedPayloadInventory.VerifyObserved(inventory, observed, expectedSignedInventorySha256, stem))
                throw new CryptographicException("Installed managed payload closure does not match signed inventory.");
            if (files.Count != observed.Count) throw new InvalidDataException("Enumeration did not contain exact pinned inventory.");
            InstalledPayloadProbePolicy.VerifyBuildInfo(ReadBounded(files[InstalledPayloadProbePolicy.BuildInfoName].Stream,
                InstalledPayloadProbePolicy.MaxBuildInfoBytes), expected.Version, expected.SourceCommit);
            OpenFile exe = files[InstalledPayloadProbePolicy.AppName];
            bool nativeX64 = IsExecutable(exe.Stream, requireX64: true);
            // FileVersionInfo has a path API, but the exact ordinary single-link
            // file and every ancestor remain pinned denying write/delete sharing.
            var version = FileVersionInfo.GetVersionInfo(exe.AbsolutePath);
            InstalledPayloadProbePolicy.VerifyPeIdentity(expected.Version, version.ProductName, version.FileVersion, version.ProductVersion, nativeX64);
            if (!IsExecutable(files[stem + ".exe"].Stream, requireX64: false) || files[stem + ".dat"].Stream.Length == 0 ||
                (files.TryGetValue(stem + ".msg", out var message) && message.Stream.Length == 0))
                throw new InvalidDataException("Exact registered Inno uninstaller objects are invalid.");
            // Recheck identity/ACL and names while the no-write/no-delete file
            // handles and ordinary directory handles are retained. The protected
            // maintenance gate is still required by the future caller.
            if (VerifyRegistration(registry, install, expected.Version) != stem) throw new InvalidDataException("Installed registration changed during probe.");
            foreach (var handle in directories.Skip(protectedDirectoryStart))
                if (!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(handle))) throw new UnauthorizedAccessException("Installed directory ACL changed.");
            foreach (var file in files.Values) ProtectedBetaStage.VerifyInstalledReadFile(file.Stream.SafeFileHandle, file.AbsolutePath);
            foreach (var snapshot in folderSnapshots)
            {
                ct.ThrowIfCancellationRequested();
                var second = new HashSet<string>(StringComparer.Ordinal);
                foreach (string path in Directory.EnumerateFileSystemEntries(snapshot.Key))
                    if (second.Count >= snapshot.Value.Count || !second.Add(Path.GetFileName(path))) throw new InvalidDataException("Installed directory contents changed.");
                if (!second.SetEquals(snapshot.Value)) throw new InvalidDataException("Installed directory contents changed.");
            }
            ct.ThrowIfCancellationRequested();
            return new(directories, registry, files, new JournalObservation(protectedInstallId, expected, EntireClosureVerified: true, Healthy: false));
        }
        catch { DisposeHandles(directories, registry, files); throw; }
    }

    internal static void PinInstalledDirectory(string path, List<SafeFileHandle> directories)
    {
        var handle = ProtectedBetaStage.OpenPinnedDirectory(path); directories.Add(handle);
        if (!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(handle))) throw new UnauthorizedAccessException("Installed directory has untrusted write authority.");
    }
    private static OpenFile Open(string path, string relative, Dictionary<string, OpenFile> files)
    {
        if (files.ContainsKey(relative)) throw new InvalidDataException("Duplicate installed file.");
        var handle = ProtectedBetaStage.OpenInstalledReadFile(path);
        try
        {
            var value = new OpenFile(path, new FileStream(handle, FileAccess.Read, 65536, isAsync: false)); files.Add(relative, value); return value;
        }
        catch { handle.Dispose(); throw; }
    }
    internal static byte[] ReadBounded(FileStream file, int maximum)
    {
        if (file.Length is < 1 || file.Length > maximum) throw new InvalidDataException("Installed identity file exceeds bounds.");
        file.Position = 0; byte[] bytes = new byte[(int)file.Length]; file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("Installed identity file changed length."); file.Position = 0; return bytes;
    }
    internal static string HashFile(FileStream file, CancellationToken ct)
    {
        long length = file.Length, remaining = length; file.Position = 0; using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested(); int read = file.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (read <= 0) throw new InvalidDataException("Installed file truncated."); hash.AppendData(buffer.AsSpan(0, read)); remaining -= read;
        }
        if (file.ReadByte() != -1 || file.Length != length) throw new InvalidDataException("Installed file changed length.");
        file.Position = 0; return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
    internal static bool IsExecutable(FileStream file, bool requireX64)
    {
        file.Position = 0;
        try
        {
            using var reader = new PEReader(file, PEStreamOptions.LeaveOpen);
            var headers = reader.PEHeaders;
            return headers.PEHeader is not null && headers.CoffHeader.Characteristics.HasFlag(Characteristics.ExecutableImage) &&
                !headers.CoffHeader.Characteristics.HasFlag(Characteristics.Dll) &&
                (requireX64 ? headers.CoffHeader.Machine == Machine.Amd64 && headers.PEHeader.Magic == PEMagic.PE32Plus :
                    (headers.CoffHeader.Machine == Machine.I386 && headers.PEHeader.Magic == PEMagic.PE32) ||
                    (headers.CoffHeader.Machine == Machine.Amd64 && headers.PEHeader.Magic == PEMagic.PE32Plus));
        }
        catch (BadImageFormatException) { return false; }
        finally { file.Position = 0; }
    }
    internal static void OpenProtectedRegistration(List<RegistryKey> keys)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        string path = "";
        foreach (string segment in InstallKey.Split('\\'))
        {
            path += (path.Length == 0 ? "" : "\\") + segment;
            keys.Add(machine.OpenSubKey(path, writable: false) ?? throw new IOException("Registered native Squadock installation missing."));
        }
        VerifyRegistryHandles(keys);
    }
    private static void VerifyRegistryHandles(List<RegistryKey> keys)
    {
        string[] segments = InstallKey.Split('\\'); string path = "";
        if (keys.Count != segments.Length) throw new InvalidDataException("Invalid installation registration handle count.");
        for (int i = 0; i < keys.Count; i++)
        {
            path += (path.Length == 0 ? "" : "\\") + segments[i];
            ProtectedBetaJournalStore.VerifyRegistryPath(keys[i].Handle, @"\REGISTRY\MACHINE\" + path);
            if (!ProtectedBetaStageAcl.IsProtectedRegistryParent(ProtectedBetaJournalStore.ReadRegistryAcl(keys[i].Handle)))
                throw new UnauthorizedAccessException("Installation registration has untrusted write authority.");
        }
    }
    internal static string VerifyRegistration(List<RegistryKey> keys, string install, string expectedVersion)
    {
        VerifyRegistryHandles(keys);
        var key = keys[^1];
        return InstalledPayloadProbePolicy.VerifyRegistration(install, ReadString(key.Handle, "InstallLocation"),
            ReadString(key.Handle, "UninstallString"), ReadString(key.Handle, "DisplayVersion"), expectedVersion);
    }
    private static string ReadString(SafeRegistryHandle key, string name)
    {
        uint size = 0; int result = RegQueryValueExW(key, name, IntPtr.Zero, out uint type, null, ref size);
        if (result != 0 || type != 1 || size is < 2 or > 2048 || (size & 1) != 0) throw new InvalidDataException("Invalid installation registry string.");
        byte[] bytes = new byte[size]; uint actual = size;
        result = RegQueryValueExW(key, name, IntPtr.Zero, out type, bytes, ref actual);
        if (result != 0 || type != 1 || actual != size) throw new InvalidDataException("Installation registry string changed.");
        string value = new UnicodeEncoding(false, false, true).GetString(bytes);
        if (!value.EndsWith('\0') || value[..^1].Contains('\0')) throw new InvalidDataException("Invalid registry string terminator.");
        return value[..^1];
    }
    private static void DisposeHandles(List<SafeFileHandle> directories, List<RegistryKey> registry, Dictionary<string, OpenFile> files)
    {
        foreach (var file in files.Values) file.Stream.Dispose();
        foreach (var key in registry.AsEnumerable().Reverse()) key.Dispose();
        foreach (var handle in directories.AsEnumerable().Reverse()) handle.Dispose();
    }
    public void Dispose() { if (_disposed) return; _disposed = true; DisposeHandles(_directories, _registry, _files); }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(SafeRegistryHandle key, string name, IntPtr reserved, out uint type, [Out] byte[]? data, ref uint size);
}
