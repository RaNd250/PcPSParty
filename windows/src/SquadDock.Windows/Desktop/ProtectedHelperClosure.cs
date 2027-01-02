// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED fixed sibling helper-bundle observation. Reads only the
/// enrolled protected closure; no installer, write, execution or elevation.
/// Keeps ordinary directory/file handles pinned until disposal. Capability
/// metadata remains a claim; authenticated helper readiness is separate.</summary>
internal sealed class ProtectedHelperClosure : IDisposable
{
    private readonly List<SafeFileHandle> _directories;
    private readonly Dictionary<string, OpenFile> _files;
    private sealed record OpenFile(string AbsolutePath, FileStream Stream);
    private bool _disposed;
    internal HelperBuildIdentity Identity { get; }
    internal string ClosureSha256 { get; }
    private ProtectedHelperClosure(List<SafeFileHandle> directories, Dictionary<string, OpenFile> files, HelperBuildIdentity identity, string digest)
    { _directories=directories; _files=files; Identity=identity; ClosureSha256=digest; }

    internal static ProtectedHelperClosure Probe(string expectedProtectedDigest, int expectedProtocol, CancellationToken ct=default)
    {
        if (expectedProtocol != HelperPayloadProbePolicy.Protocol || !Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess ||
            expectedProtectedDigest is null || expectedProtectedDigest.Length != 64 || expectedProtectedDigest.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException("Trusted enrolled helper identity unavailable.");
        string root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
        if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root)||root.StartsWith(@"\\",StringComparison.Ordinal)) throw new IOException("Native local Program Files unavailable.");
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); string drive=Path.GetPathRoot(root)??"";
        if(drive.Length==0||string.Equals(root,drive,StringComparison.OrdinalIgnoreCase)||new DriveInfo(drive).DriveType!=DriveType.Fixed) throw new IOException("Native Program Files must be fixed local.");
        string helper=Path.Combine(root,HelperPayloadProbePolicy.DirectoryName);
        var directories=new List<SafeFileHandle>(); var files=new Dictionary<string,OpenFile>(StringComparer.Ordinal);
        try
        {
            var parents=new Stack<string>(); for(DirectoryInfo? d=new(root);d is not null;d=d.Parent) parents.Push(d.FullName);
            foreach(string parent in parents) directories.Add(ProtectedBetaStage.OpenPinnedDirectory(parent));
            int protectedFrom=directories.Count-1;
            if(!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(directories[^1]))) throw new UnauthorizedAccessException("Program Files has untrusted write authority.");
            ProtectedInstalledClosure.PinInstalledDirectory(helper,directories);
            string indexName=ManagedPayloadInventory.HelperFileName;
            OpenFile index=Open(Path.Combine(helper,indexName),indexName,files);
            byte[] indexBytes=ProtectedInstalledClosure.ReadBounded(index.Stream,ManagedPayloadInventory.MaxBytes);
            var inventory=ManagedPayloadInventory.ParseVerified(indexBytes,expectedProtectedDigest,ManagedInventoryKind.Helper);
            var expectedDirs=HelperPayloadProbePolicy.ExpectedDirectories(inventory);
            var expectedFiles=new HashSet<string>(inventory.Select(x=>x.RelativePath),StringComparer.Ordinal){indexName};
            var seenDirs=new HashSet<string>(StringComparer.Ordinal);var snapshots=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
            var observed=new List<ManagedPayloadEntry>();var work=new Stack<(string Path,string Relative)>();work.Push((helper,""));long total=0;
            while(work.Count>0)
            {
                ct.ThrowIfCancellationRequested();var folder=work.Pop();var names=new HashSet<string>(StringComparer.Ordinal);
                foreach(string path in Directory.EnumerateFileSystemEntries(folder.Path))
                {
                    ct.ThrowIfCancellationRequested();string name=Path.GetFileName(path),relative=folder.Relative.Length==0?name:folder.Relative+"/"+name;
                    if(names.Count>=ManagedPayloadInventory.MaxFiles+InstalledPayloadProbePolicy.MaxDirectories+1||!names.Add(name)||!ManagedPayloadInventory.SafeRelativePath(relative)) throw new InvalidDataException("Invalid helper closure path/count.");
                    var attrs=File.GetAttributes(path);if((attrs&FileAttributes.ReparsePoint)!=0) throw new IOException("Helper closure contains reparse point.");
                    if((attrs&FileAttributes.Directory)!=0)
                    {
                        if(!expectedDirs.Contains(relative)||!seenDirs.Add(relative)||seenDirs.Count>InstalledPayloadProbePolicy.MaxDirectories) throw new InvalidDataException("Unexpected helper directory.");
                        ProtectedInstalledClosure.PinInstalledDirectory(path,directories);work.Push((path,relative));continue;
                    }
                    if(!expectedFiles.Contains(relative)||observed.Count>=ManagedPayloadInventory.MaxFiles+1) throw new InvalidDataException("Unexpected helper file.");
                    OpenFile file=relative==indexName?index:Open(path,relative,files);long size=file.Stream.Length;
                    if(size<0||size>InstalledPayloadProbePolicy.MaxFileBytes||size>InstalledPayloadProbePolicy.MaxTotalBytes-total) throw new InvalidDataException("Helper closure exceeds byte bounds.");
                    total+=size;observed.Add(new(relative,ProtectedInstalledClosure.HashFile(file.Stream,ct)));
                }
                snapshots.Add(folder.Path,names);
            }
            if(!seenDirs.SetEquals(expectedDirs)||files.Count!=observed.Count||!ManagedPayloadInventory.VerifyObserved(inventory,observed,expectedProtectedDigest,kind:ManagedInventoryKind.Helper))
                throw new CryptographicException("Helper closure does not match enrolled inventory.");
            var identity=HelperPayloadProbePolicy.VerifyBuildInfo(ProtectedInstalledClosure.ReadBounded(files[HelperPayloadProbePolicy.BuildInfo].Stream,InstalledPayloadProbePolicy.MaxBuildInfoBytes),expectedProtocol);
            var executable=files[HelperPayloadProbePolicy.Executable];var pe=FileVersionInfo.GetVersionInfo(executable.AbsolutePath);
            HelperPayloadProbePolicy.VerifyPeIdentity(pe.ProductName,pe.FileVersion,pe.ProductVersion,ProtectedInstalledClosure.IsExecutable(executable.Stream,requireX64:true));
            foreach(var handle in directories.Skip(protectedFrom)) if(!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(handle))) throw new UnauthorizedAccessException("Helper ACL changed.");
            foreach(var file in files.Values) ProtectedBetaStage.VerifyInstalledReadFile(file.Stream.SafeFileHandle,file.AbsolutePath);
            foreach(var snapshot in snapshots)
            {
                ct.ThrowIfCancellationRequested();var second=new HashSet<string>(StringComparer.Ordinal);
                foreach(string path in Directory.EnumerateFileSystemEntries(snapshot.Key)) if(second.Count>=snapshot.Value.Count||!second.Add(Path.GetFileName(path))) throw new InvalidDataException("Helper directory changed.");
                if(!second.SetEquals(snapshot.Value)) throw new InvalidDataException("Helper directory changed.");
            }
            ct.ThrowIfCancellationRequested();return new(directories,files,identity,expectedProtectedDigest);
        }
        catch{DisposeHandles(directories,files);throw;}
    }

    private static OpenFile Open(string path,string relative,Dictionary<string,OpenFile> files)
    {
        if(files.ContainsKey(relative)) throw new InvalidDataException("Duplicate helper file.");var handle=ProtectedBetaStage.OpenInstalledReadFile(path);
        try{var value=new OpenFile(path,new FileStream(handle,FileAccess.Read,65536,isAsync:false));files.Add(relative,value);return value;}
        catch{handle.Dispose();throw;}
    }
    private static void DisposeHandles(List<SafeFileHandle> dirs,Dictionary<string,OpenFile> files)
    { foreach(var f in files.Values) f.Stream.Dispose();foreach(var d in dirs.AsEnumerable().Reverse()) d.Dispose(); }
    public void Dispose(){if(_disposed)return;_disposed=true;DisposeHandles(_directories,_files);}
}
