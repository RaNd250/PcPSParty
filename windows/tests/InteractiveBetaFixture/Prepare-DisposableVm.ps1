# SPDX-License-Identifier: AGPL-3.0-or-later
# Explicitly authorized disposable VM owner operation, NOT for real installations.
# Stage exact baseline evidence only; helper installation and enrollment are
# separate reviewed ceremonies. No install, recovery, consent, or key rotation here.
param([Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-f]{64}$')][string]$ExpectedFingerprint,
      [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-f]{64}$')][string]$ExpectedSumsSha256, [switch]$VerifyOnly)
$ErrorActionPreference='Stop'
if(!$IsWindows -or ![Environment]::Is64BitProcess -or ![Environment]::UserInteractive){throw 'Use native interactive PowerShell 7 x64 on disposable VM.'}
if([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces().Where({$_.NetworkInterfaceType -ne [Net.NetworkInformation.NetworkInterfaceType]::Loopback -and $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up}).Count){throw 'Disconnect all non-loopback network interfaces; use local hypervisor console only.'}
$owner=[Security.Principal.WindowsIdentity]::GetCurrent()
if($owner.IsSystem -or !([Security.Principal.WindowsPrincipal]::new($owner).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))){throw 'Ordinary same-account elevated PowerShell required.'}
$model=(Get-CimInstance Win32_ComputerSystem -ErrorAction Stop).Model
if($model -cnotin @('Virtual Machine','VMware Virtual Platform','VirtualBox') -and !$model.StartsWith('Standard PC (',[StringComparison]::Ordinal)){throw 'Unrecognized disposable VM model; refuse.'}
$root=Join-Path ([IO.Path]::GetPathRoot([Environment]::SystemDirectory)) 'Squadock-Interactive-QA'
if((Resolve-Path -LiteralPath $PSScriptRoot).Path -cne $root -or ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Extract reviewed fixture at exact ordinary local $root."}
if((Read-Host 'Type DISPOSABLE SNAPSHOT ONLY to confirm the expendable offline VM') -cne 'DISPOSABLE SNAPSHOT ONLY'){throw 'Cancelled.'}
$sumFile=Join-Path $root 'FIXTURE-SHA256SUMS.txt'
$sumInfo=Get-Item -LiteralPath $sumFile -Force
if($sumInfo.PSIsContainer -or ($sumInfo.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $sumInfo.Length -lt 1 -or $sumInfo.Length -gt 2097152){throw 'Checksum list must be an ordinary bounded file.'}
if((Get-FileHash -LiteralPath $sumFile).Hash.ToLowerInvariant() -cne $ExpectedSumsSha256){throw 'Out-of-band fixture checksum-list fingerprint differs.'}
$seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$expectedHashes=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($line in (Get-Content -LiteralPath $sumFile)){
    if($line -cnotmatch '^([0-9a-f]{64})  ([A-Za-z0-9._+/-]+)$'){throw 'Invalid checksum entry.'}
    $digest=$Matches[1];$rel=$Matches[2]
    $parts=$rel.Split('/')
    if($rel.Length -gt 240 -or $parts.Where({$_ -in @('','.','..') -or $_.EndsWith('.') -or $_ -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)'}).Count -or !$seen.Add($rel)){throw 'Unsafe or duplicate fixture path.'}
    $expectedHashes.Add($rel,$digest)
    $path=$root
    foreach($part in $parts){
        $path=Join-Path $path $part
        $node=Get-Item -LiteralPath $path -Force
        if($node.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Fixture reparse path refused.'}
    }
    if($node.PSIsContainer -or (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant() -cne $digest){throw "Fixture bytes mismatch: $rel"}
}
$actual=@(Get-ChildItem -LiteralPath $root -File -Recurse -Force)
if($actual.Count -ne $seen.Count+1){throw 'Unexpected or missing fixture files.'}
$pinPath=Join-Path $root 'public-key.der'
if((Get-FileHash -LiteralPath $pinPath).Hash.ToLowerInvariant() -cne $ExpectedFingerprint){throw 'Out-of-band public key fingerprint differs.'}
$ledger=Get-Content -LiteralPath (Join-Path $root 'fixture-ledger.json') -Raw|ConvertFrom-Json
if($ledger.spki_sha256 -cne $ExpectedFingerprint -or (Get-FileHash -LiteralPath (Join-Path $root 'helper/HELPER-FILES.SHA256')).Hash.ToLowerInvariant() -cne $ledger.helper_inventory_sha256){throw 'Exact helper closure digest differs.'}
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
public static class QaBaseline {
    [StructLayout(LayoutKind.Sequential)] struct SA { public int n;public IntPtr sd;[MarshalAs(UnmanagedType.Bool)]public bool inherit; }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string s,uint revision,out IntPtr sd,out uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool CreateDirectory(string p,ref SA a);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFile(string p,uint access,uint share,ref SA a,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll")]static extern IntPtr LocalFree(IntPtr p);
    static SA Exact(string s){if(!ConvertStringSecurityDescriptorToSecurityDescriptor(s,1,out var sd,out _))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());return new SA{n=Marshal.SizeOf<SA>(),sd=sd};}
    public static bool Verify(byte[] spki,byte[] bytes,byte[] sig){using var key=RSA.Create();key.ImportSubjectPublicKeyInfo(spki,out int used);return used==spki.Length&&key.KeySize==3072&&key.VerifyData(bytes,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);}
    static string HelperAcl(string sid,bool directory){if(!System.Text.RegularExpressions.Regex.IsMatch(sid,@"\AS-1-(?:5-21|12-1)(?:-[0-9]+){4}\z"))throw new InvalidDataException("Invalid owner SID");string flags=directory?"OICI":"";return "O:BAG:BAD:P(A;"+flags+";FA;;;SY)(A;"+flags+";FA;;;BA)(A;"+flags+";FRFX;;;"+sid+")";}
    public static void NewDirectory(string path,string sid=null){var a=Exact(sid==null?"O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)":HelperAcl(sid,true));try{if(!CreateDirectory(path,ref a))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());}finally{LocalFree(a.sd);}}
    public static void CopyNewFile(string source,string path,string sid=null){
        var a=Exact(sid==null?"O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)":HelperAcl(sid,false));
        try{using var handle=CreateFile(path,0x40000000,0,ref a,1,0x00200000,IntPtr.Zero);if(handle.IsInvalid)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());using var output=new FileStream(handle,FileAccess.Write);using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);input.CopyTo(output);output.Flush(true);}
        finally{LocalFree(a.sd);}
    }
}
'@
if((Get-Item -LiteralPath $pinPath).Length -lt 300 -or (Get-Item -LiteralPath $pinPath).Length -gt 2048){throw 'Fixture public key bounds.'}
$pin=[IO.File]::ReadAllBytes($pinPath)
foreach($slot in @('A','B')){
    $folder=Join-Path $root $slot
    $manifestPath=Join-Path $folder 'manifest.json'
    $signaturePath=Join-Path $folder 'manifest.sig'
    if((Get-Item -LiteralPath $manifestPath).Length -gt 8192 -or (Get-Item -LiteralPath $signaturePath).Length -gt 1024){throw 'Signed metadata exceeds bounds.'}
    $bytes=[IO.File]::ReadAllBytes($manifestPath);$sig=[IO.File]::ReadAllBytes($signaturePath)
    if(![QaBaseline]::Verify($pin,$bytes,$sig)){throw 'Fixture signature invalid.'}
    $m=[Text.Encoding]::ASCII.GetString($bytes)|ConvertFrom-Json
    $expected=if($slot -ceq 'A'){'2099.1.1.0'}else{'2099.1.2.0'}
    $asset="Squadock-$expected-Windows-x64-UNSIGNED-BETA-Setup.exe"
    if($m.version -cne $expected -or $m.asset -cne $asset -or $m.source_commit -cne $ledger.source_commit -or
       $m.helper_bundle_sha256 -cne $ledger.helper_inventory_sha256 -or $m.helper_protocol -ne 2 -or
       [DateTimeOffset]::Parse($m.expires_utc) -le [DateTimeOffset]::UtcNow -or
       (Get-Item -LiteralPath (Join-Path $folder $asset)).Length -ne $m.size -or
       (Get-FileHash -LiteralPath (Join-Path $folder $asset)).Hash.ToLowerInvariant() -cne $m.sha256 -or
       (Get-FileHash -LiteralPath (Join-Path $folder 'PACKAGE-FILES.SHA256')).Hash.ToLowerInvariant() -cne $m.payload_closure_sha256){throw 'Fixture signed identity differs.'}
}
# Independently verify external QA cleanup host's exact signed inventory,
# using the same out-of-band public fingerprint. Its manifest is separately
# pinned by the QA normal helper and never trusted from an arbitrary path.
$lifeRoot=Join-Path $root 'lifecycle'
$lifeManifest=Join-Path $lifeRoot 'QA-LIFECYCLE-MANIFEST.json'
$lifeSignature=Join-Path $lifeRoot 'QA-LIFECYCLE-MANIFEST.sig'
$lifeIndex=Join-Path $lifeRoot 'HELPER-FILES.SHA256'
if((Get-Item -LiteralPath $lifeManifest).Length -gt 8192 -or (Get-Item -LiteralPath $lifeSignature).Length -gt 1024 -or
   (Get-FileHash -LiteralPath $lifeManifest).Hash.ToLowerInvariant() -cne $ledger.lifecycle_manifest_sha256 -or
   (Get-FileHash -LiteralPath $lifeIndex).Hash.ToLowerInvariant() -cne $ledger.lifecycle_inventory_sha256){throw 'External QA lifecycle manifest or inventory mismatch.'}
$lifeBytes=[IO.File]::ReadAllBytes($lifeManifest);$lifeSig=[IO.File]::ReadAllBytes($lifeSignature)
if(![QaBaseline]::Verify($pin,$lifeBytes,$lifeSig)){throw 'External QA signed manifest rejected.'}
$life=[Text.Encoding]::ASCII.GetString($lifeBytes)|ConvertFrom-Json
$lifeIssued=[DateTimeOffset]::Parse($life.issued_utc);$lifeExpiry=[DateTimeOffset]::Parse($life.expires_utc)
if($life.schema -ne 1 -or $life.scope -cne 'squadock-disposable-lifecycle-qa' -or
    $life.source_commit -cne $ledger.source_commit -or $life.inventory_sha256 -cne $ledger.lifecycle_inventory_sha256 -or
    $lifeExpiry -le [DateTimeOffset]::UtcNow -or $lifeIssued -gt [DateTimeOffset]::UtcNow -or
    ($lifeExpiry-$lifeIssued) -gt [TimeSpan]::FromDays(7)){throw 'External QA lifecycle signed identity expired or differs.'}
if($VerifyOnly){Write-Host 'All reviewed fixture hashes and signed identities verified; no machine writes.';return}
$pf=[Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
$app=Join-Path $pf 'Squadock/Squadock.Windows.exe'
if(!(Test-Path -LiteralPath $app -PathType Leaf) -or (Get-Item -LiteralPath $app).VersionInfo.FileVersion -cne '2099.1.1.0' -or
    (Get-Item -LiteralPath $app).VersionInfo.FileDescription -cnotmatch 'NOT FOR DISTRIBUTION'){throw 'Install and verify exact fixture A manually first; refuse production app.'}
$baseline=Join-Path $pf 'Squadock-Beta-Bootstrap'
foreach($name in @('Squadock-Beta-Bootstrap','Squadock-Beta-Helper','Squadock-Beta-Journal','Squadock-Beta-Retained','Squadock-QA-LifecycleHost')){
    if(Test-Path -LiteralPath (Join-Path $pf $name)){throw 'Existing protected state or residue; restore clean VM snapshot, never overwrite.'}
}
foreach($key in @('HKLM:\SOFTWARE\SquadockInteractiveQa','HKLM:\SOFTWARE\SquadockBetaUpdateJournal')){
    if(Test-Path -LiteralPath $key){throw 'Existing protected registry state; restore clean VM snapshot.'}
}
[QaBaseline]::NewDirectory($baseline)
foreach($file in @('identity.json','manifest.json','manifest.sig','Squadock-2099.1.1.0-Windows-x64-UNSIGNED-BETA-Setup.exe')){
    $source=Join-Path $root "A/$file";$target=Join-Path $baseline $file
    [QaBaseline]::CopyNewFile($source,$target)
    if((Get-FileHash -LiteralPath $target).Hash.ToLowerInvariant() -cne $expectedHashes['A/'+$file]){throw 'Protected baseline readback differs; restore clean VM snapshot.'}
}
# QA-only separately reviewed manual stage1: exact signed helper inventory
# under protected fixed sibling, with ONLY exact owner read/execute.
# No production adapter claim; actual stage2 re-verifies entire helper.
$helperSource=Join-Path $root 'helper'
$helperTarget=Join-Path $pf 'Squadock-Beta-Helper'
$helperIndex=Join-Path $helperSource 'HELPER-FILES.SHA256'
$ownerSid=$owner.User.Value
$helperMembers=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
$helperMembers.Add('HELPER-FILES.SHA256',$ledger.helper_inventory_sha256)
$prev=''
foreach($line in (Get-Content -LiteralPath $helperIndex)){
    if($line -cnotmatch '^([0-9a-f]{64})  ([A-Za-z0-9._+/-]+)$'){throw 'Invalid signed helper inventory.'}
    $digest=$Matches[1];$rel=$Matches[2]
    if($rel.Split('/').Where({$_ -in @('','.','..')}).Count -or [StringComparer]::Ordinal.Compare($rel,$prev) -le 0){throw 'Noncanonical helper inventory.'}
    $prev=$rel
    if(!$expectedHashes.ContainsKey('helper/'+$rel) -or $expectedHashes['helper/'+$rel] -cne $digest){throw 'Helper fixture differs from signed inventory.'}
    $helperMembers.Add($rel,$digest)
}
if($helperMembers.Count -lt 3 -or $helperMembers.Count -gt 4097 -or !$helperMembers.ContainsKey('Squadock.UpdateHelper.exe') -or !$helperMembers.ContainsKey('HELPER-BUILD-INFO.txt')){throw 'Helper inventory closure invalid.'}
$helperFiles=@(Get-ChildItem -LiteralPath $helperSource -File -Recurse -Force)
if($helperFiles.Count -ne $helperMembers.Count){throw 'Helper bundle exact inventory differs.'}
[QaBaseline]::NewDirectory($helperTarget,$ownerSid)
$created=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$null=$created.Add($helperTarget)
foreach($member in $helperMembers.GetEnumerator()){
    $parts=$member.Key.Split('/')
    $dir=$helperTarget
    for($i=0;$i -lt $parts.Length-1;$i++){
        $dir=Join-Path $dir $parts[$i]
        if($created.Add($dir)){[QaBaseline]::NewDirectory($dir,$ownerSid)}
    }
    $target=Join-Path $dir $parts[-1]
    [QaBaseline]::CopyNewFile((Join-Path $helperSource $member.Key),$target,$ownerSid)
    if((Get-FileHash -LiteralPath $target).Hash.ToLowerInvariant() -cne $member.Value){throw 'Protected helper readback differs. Restore clean snapshot; no execution.'}
}
# QA-only external cleanup capability is staged under a separate sibling,
# never inside the app or helper. Exact reviewed root/owner RX; no overwrite.
$lifeTarget=Join-Path $pf 'Squadock-QA-LifecycleHost'
$lifeMembers=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
$lifeMembers.Add('HELPER-FILES.SHA256',$ledger.lifecycle_inventory_sha256)
$lifeMembers.Add('QA-LIFECYCLE-MANIFEST.json',$ledger.lifecycle_manifest_sha256)
$lifeMembers.Add('QA-LIFECYCLE-MANIFEST.sig',$expectedHashes['lifecycle/QA-LIFECYCLE-MANIFEST.sig'])
$prev=''
foreach($line in (Get-Content -LiteralPath $lifeIndex)){
    if($line -cnotmatch '^([0-9a-f]{64})  ([A-Za-z0-9._+/-]+)$'){throw 'Invalid signed lifecycle inventory.'}
    $digest=$Matches[1];$rel=$Matches[2]
    if($rel.Split('/').Where({$_ -in @('','.','..')}).Count -or [StringComparer]::Ordinal.Compare($rel,$prev) -le 0){throw 'Noncanonical lifecycle inventory.'}
    $prev=$rel
    if(!$expectedHashes.ContainsKey('lifecycle/'+$rel) -or $expectedHashes['lifecycle/'+$rel] -cne $digest){throw 'Lifecycle fixture differs from signed inventory.'}
    $lifeMembers.Add($rel,$digest)
}
if($lifeMembers.Count -lt 4 -or $lifeMembers.Count -gt 4099 -or !$lifeMembers.ContainsKey('Squadock.QaLifecycleHost.exe')){throw 'External lifecycle inventory closure invalid.'}
$lifeFiles=@(Get-ChildItem -LiteralPath $lifeRoot -File -Recurse -Force)
if($lifeFiles.Count -ne $lifeMembers.Count){throw 'External lifecycle bundle exact inventory differs.'}
[QaBaseline]::NewDirectory($lifeTarget,$ownerSid)
$created=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$null=$created.Add($lifeTarget)
foreach($member in $lifeMembers.GetEnumerator()){
    $parts=$member.Key.Split('/')
    $dir=$lifeTarget
    for($i=0;$i -lt $parts.Length-1;$i++){
        $dir=Join-Path $dir $parts[$i]
        if($created.Add($dir)){[QaBaseline]::NewDirectory($dir,$ownerSid)}
    }
    $target=Join-Path $dir $parts[-1]
    [QaBaseline]::CopyNewFile((Join-Path $lifeRoot $member.Key),$target,$ownerSid)
    if((Get-FileHash -LiteralPath $target).Hash.ToLowerInvariant() -cne $member.Value){throw 'Protected external host readback differs; restore clean snapshot.'}
}
$key='HKLM:\SOFTWARE\SquadockInteractiveQa'
New-Item -Path $key|Out-Null
$acl=[Security.AccessControl.RegistrySecurity]::new()
$acl.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;;KR;;;$($owner.User.Value))")
Set-Acl -LiteralPath $key -AclObject $acl
# Commit the per-build marker LAST. All digest values come from the exact
# out-of-band checksum list and signed baseline already verified/read back.
New-ItemProperty -LiteralPath $key -Name SourceCommit -PropertyType String -Value $ledger.source_commit|Out-Null
New-ItemProperty -LiteralPath $key -Name BaselineInstallerSha256 -PropertyType String -Value $expectedHashes['A/Squadock-2099.1.1.0-Windows-x64-UNSIGNED-BETA-Setup.exe']|Out-Null
New-ItemProperty -LiteralPath $key -Name HelperBundleSha256 -PropertyType String -Value $ledger.helper_inventory_sha256|Out-Null
New-ItemProperty -LiteralPath $key -Name LifecycleManifestSha256 -PropertyType String -Value $ledger.lifecycle_manifest_sha256|Out-Null
New-ItemProperty -LiteralPath $key -Name FixtureFingerprint -PropertyType String -Value $ExpectedFingerprint|Out-Null
Write-Host 'Exact baseline, fixture-only fixed helper and separate lifecycle host staged; per-build QA marker installed. No journal/opt-in/enrollment, update or recovery performed. Continue reviewed stage2 enrollment ceremony only.'
