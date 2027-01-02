// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using System.Globalization;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>QA-only exact external host closure. Fixed reviewed tool root;
/// no path supplied by command line, pipe, environment or registry. All files
/// are pinned before the normal launcher runs UAC and throughout removal.</summary>
internal sealed class QaLifecycleClosure:IDisposable
{
    internal const string RootName="Squadock-QA-LifecycleHost",ExeName="Squadock.QaLifecycleHost.exe";
    internal const string ManifestName="QA-LIFECYCLE-MANIFEST.json",SignatureName="QA-LIFECYCLE-MANIFEST.sig",IndexName="HELPER-FILES.SHA256";
    internal const string Scope="squadock-disposable-lifecycle-qa";
    internal string Root{get;} internal string Image=>Path.Combine(Root,ExeName);
    internal string ManifestSha256{get;private set;}="";
    private sealed record HeldDir(string Path,SafeFileHandle Handle,ProtectedBetaStage.NativeFileId Id,bool Protected);
    private sealed record HeldFile(string Relative,string Path,FileStream Stream,ProtectedBetaStage.NativeFileId Id);
    private readonly List<HeldDir> _dirs=new();
    private readonly Dictionary<string,HeldFile> _files=new(StringComparer.Ordinal);
    private readonly Dictionary<string,HashSet<string>> _names=new(StringComparer.Ordinal);
    private bool _disposed;
    private QaLifecycleClosure(string root)=>Root=root;
    internal static string Digest(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    internal static bool IsDigest(string? text)=>text is {Length:64}&&text.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static byte[] CompiledPin()
    {
        if(string.IsNullOrEmpty(QaLifecycleTrust.PublicSpkiBase64)||QaLifecycleTrust.SourceCommit.Length!=40||
            !QaLifecycleTrust.SourceCommit.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')||
            QaLifecycleTrust.SourceCommit.All(c=>c=='0'))throw new UnauthorizedAccessException("QA lifecycle trust not compiled.");
        var pin=Convert.FromBase64String(QaLifecycleTrust.PublicSpkiBase64);
        if(BetaUpdateBootstrapPolicy.Evaluate(pin,false,false)!=BetaUpdateBootstrapState.ProtectedHelperUnavailable)
            throw new UnauthorizedAccessException("QA lifecycle compiled SPKI invalid.");
        return pin;
    }
    internal static QaLifecycleClosure Probe(bool requireExactManifestPin,CancellationToken ct=default)
    {
        byte[] pin=CompiledPin();
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitOperatingSystem||!Environment.Is64BitProcess||
            (requireExactManifestPin&&!IsDigest(QaLifecycleTrust.ExpectedHostManifestSha256)))
            throw new UnauthorizedAccessException("Reviewed disposable lifecycle host trust unavailable.");
        string program=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
        if(string.IsNullOrWhiteSpace(program)||!Path.IsPathFullyQualified(program)||program.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("Native Program Files unavailable.");
        program=Path.TrimEndingDirectorySeparator(Path.GetFullPath(program));string drive=Path.GetPathRoot(program)??"";
        if(drive.Length==0||string.Equals(program,drive,StringComparison.OrdinalIgnoreCase)||new DriveInfo(drive).DriveType!=DriveType.Fixed)throw new IOException("Fixed native Program Files required.");
        var result=new QaLifecycleClosure(Path.Combine(program,RootName));
        try
        {
            var parents=new Stack<string>();for(DirectoryInfo? d=new(program);d is not null;d=d.Parent)parents.Push(d.FullName);
            foreach(string part in parents)result.AddDir(part,string.Equals(part,program,StringComparison.OrdinalIgnoreCase));
            result.AddDir(result.Root,true);
            byte[] manifest=result.ReadMeta(ManifestName,8192),signature=result.ReadMeta(SignatureName,1024),index=result.ReadMeta(IndexName,ManagedPayloadInventory.MaxBytes);
            result.ManifestSha256=Digest(manifest);
            if(requireExactManifestPin&&result.ManifestSha256!=QaLifecycleTrust.ExpectedHostManifestSha256)throw new CryptographicException("Reviewed host manifest digest differs.");
            using(var rsa=RSA.Create())
            {
                rsa.ImportSubjectPublicKeyInfo(pin,out int used);
                if(used!=pin.Length||signature.Length!=rsa.KeySize/8||!rsa.VerifyData(manifest,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pss))
                    throw new CryptographicException("QA lifecycle signed manifest untrusted.");
            }
            string expectedIndex=ParseManifest(manifest);
            var expected=ManagedPayloadInventory.ParseVerified(index,expectedIndex,ManagedInventoryKind.Helper);
            if(expected.Any(x=>x.RelativePath is ManifestName or SignatureName)||!expected.Any(x=>x.RelativePath==ExeName))
                throw new InvalidDataException("QA lifecycle exact file inventory invalid.");
            var dirs=new HashSet<string>(StringComparer.Ordinal);
            foreach(var e in expected)
            {
                int pos=e.RelativePath.LastIndexOf('/');
                while(pos>=0){string name=e.RelativePath[..pos];dirs.Add(name);pos=name.LastIndexOf('/');}
            }
            if(dirs.Count>InstalledPayloadProbePolicy.MaxDirectories)throw new InvalidDataException("QA lifecycle directory count exceeds bounds.");
            foreach(string dir in dirs.OrderBy(x=>x.Count(c=>c=='/')).ThenBy(x=>x,StringComparer.Ordinal))result.AddDir(result.PathFor(dir),true);
            long total=0;
            foreach(var e in expected)
            {
                ct.ThrowIfCancellationRequested();var file=result.Open(e.RelativePath);
                if(file.Stream.Length<0||file.Stream.Length>InstalledPayloadProbePolicy.MaxFileBytes||file.Stream.Length>InstalledPayloadProbePolicy.MaxTotalBytes-total)
                    throw new InvalidDataException("QA lifecycle closure size exceeds bounds.");
                total+=file.Stream.Length;
                if(ProtectedInstalledClosure.HashFile(file.Stream,ct)!=e.Sha256)throw new CryptographicException("QA lifecycle payload differs.");
            }
            if(!ProtectedInstalledClosure.IsExecutable(result._files[ExeName].Stream,true))throw new InvalidDataException("QA external host must be x64 executable.");
            foreach(var d in result._dirs.Where(d=>d.Path==result.Root||d.Path.StartsWith(result.Root+Path.DirectorySeparatorChar,StringComparison.Ordinal)))
            {
                var wanted=result._dirs.Where(x=>string.Equals(Path.GetDirectoryName(x.Path),d.Path,StringComparison.Ordinal)).Select(x=>Path.GetFileName(x.Path))
                    .Concat(result._files.Values.Where(x=>string.Equals(Path.GetDirectoryName(x.Path),d.Path,StringComparison.Ordinal)).Select(x=>Path.GetFileName(x.Path)));
                result._names.Add(d.Path,wanted.ToHashSet(StringComparer.Ordinal));
            }
            result.Verify();return result;
        }
        catch{result.Dispose();throw;}
    }
    private static string ParseManifest(byte[] bytes)
    {
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=2});var root=doc.RootElement;
        string[] fields=["schema","scope","source_commit","inventory_sha256","issued_utc","expires_utc"];
        if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Select(x=>x.Name).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(fields.OrderBy(x=>x,StringComparer.Ordinal))==false||
            root.GetProperty("schema").GetInt32()!=1||root.GetProperty("scope").GetString()!=Scope||
            root.GetProperty("source_commit").GetString()!=QaLifecycleTrust.SourceCommit)
            throw new InvalidDataException("QA lifecycle manifest schema/source invalid.");
        string digest=root.GetProperty("inventory_sha256").GetString()??"";
        string issue=root.GetProperty("issued_utc").GetString()??"",expiry=root.GetProperty("expires_utc").GetString()??"";
        const string format="yyyy-MM-dd'T'HH:mm:ss'Z'";
        if(!IsDigest(digest)||!DateTimeOffset.TryParseExact(issue,format,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var issued)||
            !DateTimeOffset.TryParseExact(expiry,format,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var expires)||
            issued>DateTimeOffset.UtcNow||expires<=DateTimeOffset.UtcNow||expires-issued>TimeSpan.FromDays(7)||expires<=issued)
            throw new InvalidDataException("QA lifecycle manifest digest/expiry invalid.");
        return digest;
    }
    private string PathFor(string relative)
    {
        if(!ManagedPayloadInventory.SafeRelativePath(relative))throw new InvalidDataException("QA lifecycle path invalid.");
        string path=Path.Combine(Root,relative.Replace('/',Path.DirectorySeparatorChar));
        if(!Path.GetFullPath(path).StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("QA lifecycle path escaped root.");
        return path;
    }
    private void AddDir(string path,bool protectedPath)
    {
        var h=ProtectedBetaStage.OpenPinnedDirectory(path);
        try{if(protectedPath&&!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(h)))throw new UnauthorizedAccessException("QA lifecycle directory writable by untrusted principal.");_dirs.Add(new(path,h,ProtectedBetaStage.ReadIdentity(h),protectedPath));}
        catch{h.Dispose();throw;}
    }
    private HeldFile Open(string relative)
    {
        string path=PathFor(relative);var h=ProtectedBetaStage.OpenInstalledReadFile(path);
        try{var file=new HeldFile(relative,path,new FileStream(h,FileAccess.Read,65536,false),ProtectedBetaStage.ReadIdentity(h));_files.Add(relative,file);return file;}
        catch{h.Dispose();throw;}
    }
    private byte[] ReadMeta(string relative,int max)=>ProtectedInstalledClosure.ReadBounded(Open(relative).Stream,max);
    internal void Verify()
    {
        if(_disposed)throw new ObjectDisposedException(nameof(QaLifecycleClosure));
        foreach(var d in _dirs)
        {
            ProtectedBetaStage.VerifyDirectoryIdentity(d.Handle,d.Path,d.Id);
            if(d.Protected&&!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(d.Handle)))throw new UnauthorizedAccessException("QA lifecycle directory ACL changed.");
        }
        foreach(var file in _files.Values)
        {
            ProtectedBetaStage.VerifyInstalledReadFile(file.Stream.SafeFileHandle,file.Path);
            if(!ProtectedBetaStage.ReadIdentity(file.Stream.SafeFileHandle).Equals(file.Id))throw new UnauthorizedAccessException("QA lifecycle payload identity changed.");
        }
        foreach(var (folder,wanted) in _names)
        {
            var actual=new HashSet<string>(StringComparer.Ordinal);
            foreach(var path in Directory.EnumerateFileSystemEntries(folder))
                if(actual.Count>=wanted.Count||!actual.Add(Path.GetFileName(path)))throw new InvalidDataException("QA lifecycle foreign entries.");
            if(!actual.SetEquals(wanted))throw new InvalidDataException("QA lifecycle missing entries.");
        }
    }
    public void Dispose(){if(_disposed)return;_disposed=true;foreach(var f in _files.Values)f.Stream.Dispose();foreach(var d in _dirs.AsEnumerable().Reverse())d.Handle.Dispose();}
}
