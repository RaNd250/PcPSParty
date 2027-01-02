// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;
namespace SquadDock.Windows.Desktop;

/// <summary>Fixed manually provisioned, protected baseline evidence. No path
/// from IPC or chooser; no installer invocation; no trust from descriptor until
/// independently verified metadata and the compiled public key authenticate it.</summary>
internal sealed class ProtectedBootstrapEvidence:IDisposable
{
    internal const string DirectoryName="Squadock-Beta-Bootstrap";
    private sealed record HeldDirectory(string Path,SafeFileHandle Handle,ProtectedBetaStage.NativeFileId Identity);
    private sealed record HeldFile(string Path,FileStream Stream,ProtectedBetaStage.NativeFileId Identity);
    private readonly List<HeldDirectory> _dirs;
    private readonly HeldFile _identity,_manifest,_signature,_installer,_inventory;
    private readonly byte[] _identityBytes;
    internal BetaReleaseIdentity Identity { get; }
    internal byte[] Manifest { get; }
    internal byte[] Signature { get; }
    internal byte[] Inventory { get; }
    internal string InstallerSha256 { get; }
    internal BetaHelperIdentity HelperIdentity { get; }
    internal Stream Installer=>_installer.Stream;
    private ProtectedBootstrapEvidence(List<HeldDirectory> dirs,HeldFile identity,HeldFile manifest,HeldFile signature,HeldFile installer,HeldFile inventory,
        byte[] identityBytes,byte[] manifestBytes,byte[] signatureBytes,byte[] inventoryBytes,BetaReleaseIdentity expected,string installerSha,BetaHelperIdentity helper)
    { _dirs=dirs;_identity=identity;_manifest=manifest;_signature=signature;_installer=installer;_inventory=inventory;_identityBytes=identityBytes;Manifest=manifestBytes;Signature=signatureBytes;Inventory=inventoryBytes;Identity=expected;InstallerSha256=installerSha;HelperIdentity=helper; }
    private static HeldDirectory PinDir(string path){var handle=ProtectedBetaStage.OpenPinnedDirectory(path);try{return new(path,handle,ProtectedBetaStage.ReadIdentity(handle));}catch{handle.Dispose();throw;}}
    private static HeldFile PinFile(string path,bool exactAcl){var h=ProtectedBetaStage.OpenInstalledReadFile(path);try{var id=ProtectedBetaStage.ReadIdentity(h);if(exactAcl)ProtectedBetaStage.VerifyExactFile(h,path,id);return new(path,new FileStream(h,FileAccess.Read,65536,false),id);}catch{h.Dispose();throw;}}
    private static byte[] Read(HeldFile file,int cap,bool exact=true){if(exact)ProtectedBetaStage.VerifyExactFile(file.Stream.SafeFileHandle,file.Path,file.Identity);else {ProtectedBetaStage.VerifyInstalledReadFile(file.Stream.SafeFileHandle,file.Path);if(!ProtectedBetaStage.ReadIdentity(file.Stream.SafeFileHandle).Equals(file.Identity))throw new UnauthorizedAccessException("Held helper inventory identity changed.");}if(file.Stream.Length is <1||file.Stream.Length>cap)throw new InvalidDataException("Protected baseline evidence bounds.");byte[] result=new byte[(int)file.Stream.Length];file.Stream.Position=0;file.Stream.ReadExactly(result);file.Stream.Position=0;return result;}
    private static void Fields(JsonElement item,params string[] exact){if(item.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid baseline descriptor object.");var fields=new HashSet<string>(StringComparer.Ordinal);foreach(var property in item.EnumerateObject())if(!exact.Contains(property.Name,StringComparer.Ordinal)||!fields.Add(property.Name))throw new InvalidDataException("Unexpected baseline descriptor field.");if(fields.Count!=exact.Length)throw new InvalidDataException("Missing baseline descriptor field.");}
    private static BetaReleaseIdentity ParseIdentity(byte[] bytes,string version,string commit)
    {
        using var json=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=4});var root=json.RootElement;Fields(root,"tag","releaseId","sourceCommit","installer");var asset=root.GetProperty("installer");Fields(asset,"name","url","size");
        string name=asset.GetProperty("name").GetString()??"",tag=root.GetProperty("tag").GetString()??"",source=root.GetProperty("sourceCommit").GetString()??"",url=asset.GetProperty("url").GetString()??"";
        long id=root.GetProperty("releaseId").GetInt64(),size=asset.GetProperty("size").GetInt64();
        if(name!=$"Squadock-{version}-Windows-x64-UNSIGNED-BETA-Setup.exe"||!System.Text.RegularExpressions.Regex.IsMatch(tag,@"\Av"+System.Text.RegularExpressions.Regex.Escape(version)+@"-beta\.[1-9][0-9]{0,5}\z")||source!=commit||id<=0||size<=0||size>GitHubUpdate.MaxInstallerBytes||url!=$"https://github.com/{GitHubUpdate.Repository}/releases/download/{tag}/{name}")throw new InvalidDataException("Baseline exact descriptor identity differs.");
        return new(tag,id,source,new(name,new Uri(url),size));
    }
    internal static ProtectedBootstrapEvidence Open(string compiledVersion,string compiledSource,CancellationToken ct=default)
    {
        if(!ProtectedBetaStage.IsElevatedAdminOrSystem()||!Environment.Is64BitOperatingSystem||!Environment.Is64BitProcess)throw new UnauthorizedAccessException("Elevated protected baseline required.");
        string raw=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);if(string.IsNullOrWhiteSpace(raw)||!Path.IsPathFullyQualified(raw))throw new IOException("Native local Program Files unavailable.");string pf=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
        if(!Path.IsPathFullyQualified(pf)||pf.StartsWith(@"\\",StringComparison.Ordinal)||new DriveInfo(Path.GetPathRoot(pf)!).DriveType!=DriveType.Fixed)throw new IOException("Native local Program Files unavailable.");
        var dirs=new List<HeldDirectory>();HeldFile? identity=null,manifest=null,signature=null,installer=null,inventory=null;
        try{
            var stack=new Stack<string>();for(DirectoryInfo? d=new(pf);d is not null;d=d.Parent)stack.Push(d.FullName);foreach(var path in stack)dirs.Add(PinDir(path));
            if(!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(dirs[^1].Handle)))throw new UnauthorizedAccessException("Program Files parent ACL changed.");
            string root=Path.Combine(pf,DirectoryName);dirs.Add(PinDir(root));if(!ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(dirs[^1].Handle)))throw new UnauthorizedAccessException("Bootstrap evidence root ACL differs.");
            identity=PinFile(Path.Combine(root,"identity.json"),true);byte[] identityBytes=Read(identity,4096);var expected=ParseIdentity(identityBytes,compiledVersion,compiledSource);
            manifest=PinFile(Path.Combine(root,"manifest.json"),true);signature=PinFile(Path.Combine(root,"manifest.sig"),true);installer=PinFile(Path.Combine(root,expected.Installer.Name),true);
            byte[] mb=Read(manifest,SignedBetaUpdate.MaxManifestBytes),sb=Read(signature,SignedBetaUpdate.MaxSignatureBytes);
            using var json=JsonDocument.Parse(mb,new JsonDocumentOptions{MaxDepth=4});string sha=json.RootElement.GetProperty("sha256").GetString()??"";string helperSha=json.RootElement.GetProperty("helper_bundle_sha256").GetString()??"";
            var hi=new BetaHelperIdentity(json.RootElement.GetProperty("helper_protocol").GetInt32(),helperSha);
            if(!hi.IsValid||sha.Length!=64||sha.Any(c=>!(c is >= '0' and <= '9' or >= 'a' and <= 'f'))||installer.Stream.Length!=expected.Installer.Size)throw new InvalidDataException("Baseline signed descriptor bounds differ.");
            string helper=Path.Combine(pf,HelperPayloadProbePolicy.DirectoryName);dirs.Add(PinDir(helper));if(!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(dirs[^1].Handle)))throw new UnauthorizedAccessException("Enrolled candidate helper root ACL differs.");
            inventory=PinFile(Path.Combine(helper,ManagedPayloadInventory.HelperFileName),false);byte[] inv=Read(inventory,ManagedPayloadInventory.MaxBytes,false);_=ManagedPayloadInventory.ParseVerified(inv,hi.ClosureSha256,ManagedInventoryKind.Helper);
            var result=new ProtectedBootstrapEvidence(dirs,identity,manifest,signature,installer,inventory,identityBytes,mb,sb,inv,expected,sha,hi);result.VerifyFresh();ct.ThrowIfCancellationRequested();return result;
        }catch{inventory?.Stream.Dispose();installer?.Stream.Dispose();signature?.Stream.Dispose();manifest?.Stream.Dispose();identity?.Stream.Dispose();foreach(var dir in dirs.AsEnumerable().Reverse())dir.Handle.Dispose();throw;}
    }
    internal void VerifyFresh()
    {
        foreach(var dir in _dirs)ProtectedBetaStage.VerifyDirectoryIdentity(dir.Handle,dir.Path,dir.Identity);
        string root=Path.GetDirectoryName(_identity.Path)!;
        var names=new HashSet<string>(Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName)!,StringComparer.Ordinal);
        if(!names.SetEquals(["identity.json","manifest.json","manifest.sig",Identity.Installer.Name])||!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(_dirs[^3].Handle))||!ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(_dirs[^2].Handle))||!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(_dirs[^1].Handle)))throw new UnauthorizedAccessException("Protected baseline closure changed.");
        if(!Read(_identity,4096).AsSpan().SequenceEqual(_identityBytes)||!Read(_manifest,SignedBetaUpdate.MaxManifestBytes).AsSpan().SequenceEqual(Manifest)||!Read(_signature,SignedBetaUpdate.MaxSignatureBytes).AsSpan().SequenceEqual(Signature)||!Read(_inventory,ManagedPayloadInventory.MaxBytes,false).AsSpan().SequenceEqual(Inventory))throw new CryptographicException("Protected baseline metadata changed.");
        ProtectedBetaStage.VerifyExactFile(_installer.Stream.SafeFileHandle,_installer.Path,_installer.Identity);if(_installer.Stream.Length!=Identity.Installer.Size)throw new IOException("Baseline installer length changed.");
    }
    public void Dispose(){_inventory.Stream.Dispose();_installer.Stream.Dispose();_signature.Stream.Dispose();_manifest.Stream.Dispose();_identity.Stream.Dispose();foreach(var dir in _dirs.AsEnumerable().Reverse())dir.Handle.Dispose();}
}
