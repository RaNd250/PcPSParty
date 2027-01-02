# SPDX-License-Identifier: AGPL-3.0-or-later
# No release, no production key, no installation of fixture on builder.
param()
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_WORKFLOW -cne 'Squadock disposable interactive fixture' -or
    $env:GITHUB_REF -cne 'refs/heads/feat/windows-verified-beta-update-foundation-20270102') {
    throw 'Only the dedicated draft-branch GitHub-hosted Windows fixture job may generate the ephemeral key.'
}
$repo=(Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$commit=(git -C $repo rev-parse HEAD).Trim()
if ($commit -cne $env:GITHUB_SHA -or $commit -cnotmatch '^[0-9a-f]{40}$') { throw 'Exact checkout required.' }
$root=Join-Path $env:RUNNER_TEMP ('squadock-interactive-'+$env:GITHUB_RUN_ID+'-'+$env:GITHUB_RUN_ATTEMPT)
if (Test-Path -LiteralPath $root) { throw 'Fixture root must be new.' }
New-Item -ItemType Directory -Path $root | Out-Null
$src=Join-Path $root 'interactive-source'
$out=Join-Path $root 'NOT-FOR-DISTRIBUTION'
New-Item -ItemType Directory -Path $src,$out | Out-Null
$archive=Join-Path $root 'source.zip'
# Git archive applies working-tree EOL conversion (including the Windows
# runner's core.autocrlf). Force raw tracked LF/binary archive semantics
# for this command only. The reviewed native members are still verified
# individually against exact committed raw blob IDs below; no normalized
# comparison or mutation of the checkout/native companion bytes.
git -C $repo -c core.autocrlf=false -c core.eol=lf archive --format=zip "--output=$archive" $commit
if($LASTEXITCODE){throw 'Exact source archive failed.'}
Expand-Archive -LiteralPath $archive -DestinationPath $src
Set-Content -LiteralPath (Join-Path $src 'QA-SOURCE-COPY-ONLY') -Value 'isolated fixture source only' -Encoding ascii
# RSA provider memory only. Never export private key, store a secret in env,
# invoke a signing service, upload a private file, or reuse fixture key.
Add-Type -TypeDefinition @'
using System;
using System.Security.Cryptography;
public static class QaFixtureSignature {
    public static bool Verify(byte[] pin, byte[] bytes, byte[] sig) {
        using var key=RSA.Create();key.ImportSubjectPublicKeyInfo(pin,out int read);
        return read==pin.Length&&key.KeySize==3072&&key.VerifyData(bytes,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
    }
}
'@
$rsa=[System.Security.Cryptography.RSA]::Create(3072)
try {
    $pin=$rsa.ExportSubjectPublicKeyInfo()
    $pinPath=Join-Path $out 'public-key.der'
    [IO.File]::WriteAllBytes($pinPath,$pin)
    $fingerprint=(Get-FileHash -LiteralPath $pinPath -Algorithm SHA256).Hash.ToLowerInvariant()
    "NOT FOR DISTRIBUTION; ephemeral fixture SPKI SHA-256: $fingerprint"
    $prepare=Join-Path $src 'windows/tests/InteractiveBetaFixture/prepare-source.py'
    & python.exe $prepare --source $src --spki $pinPath --commit $commit
    if($LASTEXITCODE){throw 'QA-only source preparation failed.'}
    $templateRoot=Join-Path $src 'windows/tests/InteractiveBetaFixture'
    $sourceProof=[ordered]@{source_commit=$commit;lifecycle_transform_sha256=(Get-FileHash (Join-Path $templateRoot 'prepare-lifecycle.py')).Hash.ToLowerInvariant();builder_sha256=(Get-FileHash (Join-Path $templateRoot 'Build-InteractiveFixture.ps1')).Hash.ToLowerInvariant();vm_preparation_sha256=(Get-FileHash (Join-Path $templateRoot 'Prepare-DisposableVm.ps1')).Hash.ToLowerInvariant();transform_sha256=(Get-FileHash $prepare).Hash.ToLowerInvariant();gate_template_sha256=(Get-FileHash (Join-Path $templateRoot 'QaInteractiveFixture.cs.txt')).Hash.ToLowerInvariant();app_template_sha256=(Get-FileHash (Join-Path $templateRoot 'QaInteractiveFixtureApp.cs.txt')).Hash.ToLowerInvariant();key_fingerprint=$fingerprint}
    $sourceProof|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $out 'QA-SOURCE-PROOF.json') -Encoding utf8NoBOM
    Push-Location $src
    try {
        function CopyRuntimeNotices([string]$project,[string]$destination){
            $assets=Get-Content -LiteralPath "$project/obj/project.assets.json" -Raw|ConvertFrom-Json
            foreach($item in $assets.libraries.PSObject.Properties){
                if($item.Value.type -ne 'package' -or !$item.Value.path){continue}
                foreach($folder in $assets.packageFolders.PSObject.Properties.Name){
                    $pkg=Join-Path $folder $item.Value.path
                    if(!(Test-Path -LiteralPath $pkg)){continue}
                    foreach($notice in (Get-ChildItem -LiteralPath $pkg -File|Where-Object {$_.Name -match '^(LICENSE|LICENCE|THIRD.?PARTY.?NOTICES|NOTICE)([._-]|$)'})){
                        $target=Join-Path $destination ('RuntimeNotices/'+$item.Name.Replace('/','-'))
                        New-Item -ItemType Directory -Force -Path $target|Out-Null
                        Copy-Item -LiteralPath $notice.FullName -Destination $target -Force
                    }
                    break
                }
            }
        }
        function CopyExactRuntimeNotice([string]$project,[string]$destination,[string]$depsName){
            $deps=Get-Content -LiteralPath (Join-Path $destination $depsName) -Raw|ConvertFrom-Json
            $runtime=@($deps.libraries.PSObject.Properties.Name|Where-Object {$_ -cmatch '^runtimepack\.Microsoft\.NETCore\.App\.Runtime\.win-x64/[0-9]+\.[0-9]+\.[0-9]+$'})
            if($runtime.Count -ne 1){throw 'Expected one exact resolved self-contained runtime pack.'}
            $runtimeVersion=($runtime[0] -split '/')[1]
            $assets=Get-Content -LiteralPath "$project/obj/project.assets.json" -Raw|ConvertFrom-Json
            $pack=$null
            foreach($folder in $assets.packageFolders.PSObject.Properties.Name){
                $candidate=Join-Path $folder "microsoft.netcore.app.runtime.win-x64/$runtimeVersion"
                if((Test-Path -LiteralPath (Join-Path $candidate 'LICENSE.TXT') -PathType Leaf) -and
                    (Test-Path -LiteralPath (Join-Path $candidate 'THIRD-PARTY-NOTICES.TXT') -PathType Leaf)){$pack=$candidate;break}
            }
            if(!$pack){throw 'Exact resolved runtime license and third-party notices not found.'}
            $noticeDir=Join-Path $destination "RuntimeNotices/microsoft.netcore.app.runtime.win-x64-$runtimeVersion"
            New-Item -ItemType Directory -Force -Path $noticeDir|Out-Null
            Copy-Item -LiteralPath (Join-Path $pack 'LICENSE.TXT'),(Join-Path $pack 'THIRD-PARTY-NOTICES.TXT') -Destination $noticeDir -Force
        }
        # Separate external cleanup host is built BEFORE helper, so the QA
        # normal helper can compile its reviewed manifest hash without cycles.
        $prepareLifecycle=Join-Path $templateRoot 'prepare-lifecycle.py'
        & python.exe $prepareLifecycle --source $src --spki $pinPath --commit $commit --phase host
        if($LASTEXITCODE){throw 'QA lifecycle host trust preparation failed.'}
        $lifecycle=Join-Path $out 'lifecycle'
        $lifecycleProject='windows/tests/Squadock.Lifecycle.Qa'
        dotnet publish "$lifecycleProject/Squadock.Lifecycle.Qa.csproj" -c Release -p:Platform=x64 -r win-x64 --self-contained true -o $lifecycle
        if($LASTEXITCODE){throw 'Separate QA lifecycle host publish failed.'}
        $lifecycleExe=Join-Path $lifecycle 'Squadock.QaLifecycleHost.exe'
        if(!(Test-Path -LiteralPath $lifecycleExe -PathType Leaf)){throw 'Missing exact QA lifecycle host.'}
        & $lifecycleExe --qa-remove-owned-helper-elevated ('Squadock.BetaEnrollment.v2.1.'+('a'*64))
        if($LASTEXITCODE -ne 5){throw 'QA external host must be disabled on builder.'}
        Copy-Item -LiteralPath LICENSE -Destination (Join-Path $lifecycle 'LICENSE')
        Copy-Item -LiteralPath LICENSES/MIT.txt -Destination (Join-Path $lifecycle 'SquadDock-historical-MIT.txt')
        CopyRuntimeNotices $lifecycleProject $lifecycle
        CopyExactRuntimeNotice $lifecycleProject $lifecycle 'Squadock.QaLifecycleHost.deps.json'
        & python.exe scripts/build-payload-inventory.py $lifecycle --kind helper
        if($LASTEXITCODE){throw 'External QA host inventory failed.'}
        $lifecycleInventory=(Get-FileHash -LiteralPath (Join-Path $lifecycle 'HELPER-FILES.SHA256')).Hash.ToLowerInvariant()
        $startLife=[DateTime]::UtcNow.AddMinutes(-1)
        $lifeManifest=[ordered]@{schema=1;scope='squadock-disposable-lifecycle-qa';source_commit=$commit;inventory_sha256=$lifecycleInventory;issued_utc=$startLife.ToString("yyyy-MM-ddTHH:mm:ss'Z'");expires_utc=$startLife.AddDays(6).ToString("yyyy-MM-ddTHH:mm:ss'Z'")}
        $lifeBytes=[Text.Encoding]::ASCII.GetBytes(($lifeManifest|ConvertTo-Json -Compress))
        $lifeSig=$rsa.SignData($lifeBytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)
        if(![QaFixtureSignature]::Verify($pin,$lifeBytes,$lifeSig)){throw 'External host fixture signature verification failed.'}
        [IO.File]::WriteAllBytes((Join-Path $lifecycle 'QA-LIFECYCLE-MANIFEST.json'),$lifeBytes)
        [IO.File]::WriteAllBytes((Join-Path $lifecycle 'QA-LIFECYCLE-MANIFEST.sig'),$lifeSig)
        $lifecycleHash=(Get-FileHash -LiteralPath (Join-Path $lifecycle 'QA-LIFECYCLE-MANIFEST.json')).Hash.ToLowerInvariant()
        Write-Host "External QA lifecycle manifest SHA256: $lifecycleHash"
        & python.exe $prepareLifecycle --source $src --spki $pinPath --commit $commit --phase helper --manifest-sha256 $lifecycleHash
        if($LASTEXITCODE){throw 'QA normal helper must embed exact external manifest digest.'}
        $helper=Join-Path $out 'helper'
        dotnet publish windows/src/Squadock.UpdateHelper/Squadock.UpdateHelper.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:SquadockHelperVersion=2.0.0.0 -o $helper
        if($LASTEXITCODE){throw 'QA helper build failed.'}
        $helperExe=Join-Path $helper 'Squadock.UpdateHelper.exe'
        $info=(Get-Item -LiteralPath $helperExe).VersionInfo
        if($info.ProductName -cne 'Squadock Update Helper' -or $info.FileVersion -cne '2.0.0.0' -or
            $info.FileDescription -cnotmatch 'NOT FOR DISTRIBUTION'){throw 'QA helper metadata mismatch.'}
        $self=& $helperExe --self-test | ConvertFrom-Json
        if($LASTEXITCODE -ne 0 -or !$self.acl -or !$self.journal -or !$self.pipe){throw 'Helper self-test failed.'}
        # Genuine VM owner gate is absent on builder. All actual dispatch
        # modes must refuse even if a command-line correlation looks canonical.
        & $helperExe --apply-verified-beta 1 ('Squadock.BetaUpdate.v2.1.'+('a'*64))
        if($LASTEXITCODE -ne 5){throw 'QA helper dispatch enabled on builder.'}
        & $helperExe --qa-remove-owned-helper
        if($LASTEXITCODE -ne 5){throw 'QA lifecycle dispatcher enabled on builder.'}
        & $helperExe --manual-enrollment
        if($LASTEXITCODE -ne 5){throw 'QA enrollment dispatch enabled on builder.'}
        & $helperExe --manual-repair-elevated ('Squadock.BetaRepair.v2.1.'+('a'*64))
        if($LASTEXITCODE -ne 5){throw 'QA repair dispatch enabled on builder.'}
        @"
Squadock.UpdateHelper — INTERACTIVE QA NOT FOR DISTRIBUTION
Protocol: 2
Version: 2.0.0.0
Commit: $commit
ExecutionEnabled: true
Fixture fingerprint: $fingerprint
Only a separately provisioned disposable VM can execute test dispatch.
"@ | Set-Content -LiteralPath (Join-Path $helper 'HELPER-BUILD-INFO.txt') -Encoding utf8NoBOM
        Copy-Item -LiteralPath LICENSE -Destination (Join-Path $helper 'LICENSE')
        Copy-Item -LiteralPath LICENSES/MIT.txt -Destination (Join-Path $helper 'SquadDock-historical-MIT.txt')
        CopyRuntimeNotices 'windows/src/Squadock.UpdateHelper' $helper
        CopyExactRuntimeNotice 'windows/src/Squadock.UpdateHelper' $helper 'Squadock.UpdateHelper.deps.json'
        & python.exe scripts/build-payload-inventory.py $helper --kind helper
        if($LASTEXITCODE){throw 'QA helper inventory failed.'}
        $helperHash=(Get-FileHash (Join-Path $helper 'HELPER-FILES.SHA256')).Hash.ToLowerInvariant()
        function ImportReviewedNativeForFixture([string]$publish,[string]$slot){
            # Original checked-out repository provides the real git source
            # identity required by the unchanged reviewed importer. The
            # isolated QA archive remains free of .git and credentials.
            if((git -C $repo rev-parse HEAD).Trim() -cne $commit -or $LASTEXITCODE){throw 'Native checkout head changed.'}
            $paths=@('native/chiaki-party','windows/legal/native','windows/packaging/import-native-bundle.ps1','windows/packaging/native-bundle-pin.json')
            git -C $repo diff --exit-code HEAD -- @paths
            if($LASTEXITCODE){throw 'Reviewed native checkout content changed.'}
            $tracked=@(git -C $repo ls-tree -r $commit -- @paths)
            if($LASTEXITCODE -or $tracked.Count -lt 1){throw 'Exact reviewed native tree unavailable.'}
            $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            foreach($row in $tracked){
                if($row -cnotmatch '^100(?:644|755) blob ([0-9a-f]{40})\t([A-Za-z0-9._+/-]+)$'){throw 'Unexpected native reviewed git member.'}
                $expected=$Matches[1];$relative=$Matches[2]
                if(!$seen.Add($relative)){throw 'Duplicate native reviewed git path.'}
                $archivePath=Join-Path $src $relative
                $checkoutPath=Join-Path $repo $relative
                foreach($itemPath in @($archivePath,$checkoutPath)){
                    $item=Get-Item -LiteralPath $itemPath -Force
                    if($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Nonordinary reviewed native path.'}
                }
                # git archive bytes match actual tracked blob with no filters.
                # Original Windows checkout may apply declared EOL conversion;
                # use Git's path-filtered hash for its canonical blob identity.
                $archiveBlob=(git -C $repo hash-object --no-filters -- $archivePath).Trim()
                if($LASTEXITCODE -or $archiveBlob -cne $expected){throw "Native archived bytes differ: $relative"}
                $checkoutBlob=(git -C $repo hash-object "--path=$relative" -- $checkoutPath).Trim()
                if($LASTEXITCODE -or $checkoutBlob -cne $expected){throw "Native checked-out bytes differ: $relative"}
                # Licensing companions are explicitly -text protected by git
                # attributes; enforce exact raw bytes too. Importer rechecks
                # each independently pinned SHA256 before copying.
                if($relative.StartsWith('windows/legal/native/',[StringComparison]::Ordinal) -and
                    (Get-FileHash -LiteralPath $archivePath).Hash -cne (Get-FileHash -LiteralPath $checkoutPath).Hash){throw 'Native companion raw bytes differ.'}
            }
            foreach($directory in @('native/chiaki-party','windows/legal/native')){
                $archiveMembers=@(Get-ChildItem -LiteralPath (Join-Path $src $directory) -File -Recurse -Force)
                $count=@($seen|Where-Object {$_.StartsWith($directory+'/',[StringComparison]::Ordinal)}).Count
                if($archiveMembers.Count -ne $count){throw 'Unexpected archived native tree members.'}
            }
            $pinPath=Join-Path $src 'windows/packaging/native-bundle-pin.json'
            $nativePin=Get-Content -LiteralPath $pinPath -Raw|ConvertFrom-Json
            $tree=(git -C $repo rev-parse 'HEAD:native/chiaki-party').Trim()
            if($LASTEXITCODE -or $tree -cne $nativePin.sourceTree){throw 'Reviewed native source tree hash differs.'}
            $priorTemp=$env:RUNNER_TEMP
            $nativeTemp=Join-Path $root ('native-'+$slot)
            New-Item -ItemType Directory -Path $nativeTemp|Out-Null
            Push-Location $repo
            try {
                $env:RUNNER_TEMP=$nativeTemp
                & (Join-Path $repo 'windows/packaging/import-native-bundle.ps1') -PinFile $pinPath -PublishDirectory $publish
            } finally {
                $env:RUNNER_TEMP=$priorTemp
                Pop-Location
            }
            if((Get-FileHash -LiteralPath (Join-Path $publish 'BRIDGE-PIN.json')).Hash -cne (Get-FileHash -LiteralPath $pinPath).Hash){throw 'Copied native pin bytes differ.'}
            Write-Host "Verified exact archived native source tree $tree for fixture $slot."
        }
        $versions=@([ordered]@{slot='A';version='2099.1.1.0';release=900000000000001L;serial=1L},[ordered]@{slot='B';version='2099.1.2.0';release=900000000000002L;serial=2L})
        foreach($row in $versions){
            $slot=$row.slot;$version=$row.version
            $publish=Join-Path $root ('payload-'+$slot)
            $dest=Join-Path $out $slot
            New-Item -ItemType Directory -Path $dest|Out-Null
            # Clean only the isolated archive's app/Core obj/bin to ensure
            # version B is an independent actual compile, not reused output.
            foreach($project in @('windows/src/SquadDock.Windows','windows/src/SquadDock.Core')){
                foreach($directory in @('obj','bin')){
                    $path=Join-Path $src "$project/$directory"
                    if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path -Recurse -Force}
                }
            }
            dotnet publish windows/src/SquadDock.Windows/SquadDock.Windows.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:WindowsPackageType=None "-p:Version=$version" -o $publish
            if($LASTEXITCODE){throw "QA app $slot publish failed."}
            $exe=Join-Path $publish 'Squadock.Windows.exe'
            $meta=(Get-Item -LiteralPath $exe).VersionInfo
            if($meta.ProductName -cne 'Squadock' -or $meta.FileVersion -cne $version -or $meta.ProductVersion -cne $version -or
                $meta.FileDescription -cnotmatch 'NOT FOR DISTRIBUTION'){throw "QA app $slot metadata mismatch."}
            @"
Squadock.Windows — INTERACTIVE QA NOT FOR DISTRIBUTION
Version: $version
Commit: $commit
Fixture fingerprint: $fingerprint
Synthetic local fixture; no real release/tag. Explicit offline VM test UI only.
"@ | Set-Content -LiteralPath (Join-Path $publish 'BUILD-INFO.txt') -Encoding utf8NoBOM
            ImportReviewedNativeForFixture $publish $slot
            Copy-Item -LiteralPath THIRD_PARTY_NOTICES.md,windows/legal/NAudio-LICENSE.txt,LICENSE,CHANGELOG.md,windows/legal/InnoSetup-LICENSE.txt -Destination $publish
            Copy-Item -LiteralPath LICENSES/MIT.txt -Destination (Join-Path $publish 'SquadDock-historical-MIT.txt')
            Copy-Item -LiteralPath docs/privacy.md -Destination (Join-Path $publish 'PRIVACY.md')
            CopyRuntimeNotices 'windows/src/SquadDock.Windows' $publish
            CopyExactRuntimeNotice 'windows/src/SquadDock.Windows' $publish 'Squadock.Windows.deps.json'
            foreach($arg in @('--self-test','--self-test-native')){
                $log=Join-Path $root ($slot+$arg+'.json')
                $proc=Start-Process -FilePath $exe -ArgumentList $arg -Wait -PassThru -NoNewWindow -RedirectStandardOutput $log
                if($proc.ExitCode -ne 0){throw "Offline actual app $slot $arg failed."}
                Copy-Item -LiteralPath $log -Destination $dest
            }
            $blocked=Start-Process -FilePath $exe -ArgumentList '--qa-local-update' -Wait -PassThru
            if($blocked.ExitCode -ne 5){throw 'QA app dispatch enabled on builder.'}
            & python.exe scripts/build-payload-inventory.py $publish
            if($LASTEXITCODE){throw 'App fixture inventory failed.'}
            Copy-Item -LiteralPath (Join-Path $publish 'PACKAGE-FILES.SHA256'),(Join-Path $publish 'BUILD-INFO.txt') -Destination $dest
            $closure=(Get-FileHash (Join-Path $publish 'PACKAGE-FILES.SHA256')).Hash.ToLowerInvariant()
            # Existing pinned Inno 6.7.4 installer script, isolated tool cache
            # per fixture. Actual setup is never executed on builder.
            $oldTemp=$env:RUNNER_TEMP
            $env:RUNNER_TEMP=Join-Path $root ('inno-'+$slot)
            New-Item -ItemType Directory -Path $env:RUNNER_TEMP|Out-Null
            try{ & ./windows/installer/build-installer.ps1 -PublishDirectory $publish -OutputDirectory $dest -Version $version }
            finally{$env:RUNNER_TEMP=$oldTemp}
            $asset="Squadock-$version-Windows-x64-UNSIGNED-BETA-Setup.exe"
            $setup=Join-Path $dest $asset
            $tag="v$version-beta.1"
            $url="https://github.com/RaNd250/squadock/releases/download/$tag/$asset"
            $size=(Get-Item -LiteralPath $setup).Length
            if($size -lt 1 -or $size -gt 536870912){throw 'Fixture installer outside signed bounds.'}
            $hash=(Get-FileHash -LiteralPath $setup).Hash.ToLowerInvariant()
            $start=[DateTime]::UtcNow.AddMinutes(-1)
            $expires=$start.AddDays(14)
            # Canonical schema2 signed identities are synthetic only. No
            # release/tag exists and this URL will never be contacted.
            $manifest=[ordered]@{schema=2;repository='RaNd250/squadock';channel='beta';platform='windows';architecture='x64';version=$version;tag=$tag;release_id=$row.release;serial=$row.serial;source_commit=$commit;issued_utc=$start.ToString("yyyy-MM-ddTHH:mm:ss'Z'");expires_utc=$expires.ToString("yyyy-MM-ddTHH:mm:ss'Z'");asset=$asset;url=$url;size=$size;sha256=$hash;payload_closure_sha256=$closure;helper_protocol=2;helper_bundle_sha256=$helperHash}
            $bytes=[Text.Encoding]::ASCII.GetBytes(($manifest|ConvertTo-Json -Compress))
            $sig=$rsa.SignData($bytes,[System.Security.Cryptography.HashAlgorithmName]::SHA256,[System.Security.Cryptography.RSASignaturePadding]::Pss)
            [IO.File]::WriteAllBytes((Join-Path $dest 'manifest.json'),$bytes)
            [IO.File]::WriteAllBytes((Join-Path $dest 'manifest.sig'),$sig)
            if(![QaFixtureSignature]::Verify($pin,$bytes,$sig)){throw 'Independent public-only fixture verification failed.'}
            [ordered]@{tag=$tag;releaseId=$row.release;sourceCommit=$commit;installer=[ordered]@{name=$asset;url=$url;size=$size}}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $dest 'identity.json') -Encoding utf8NoBOM
            Write-Host "Fixture ${slot}: setup SHA256=$hash, payload inventory SHA256=$closure, helper inventory SHA256=$helperHash"
        }
        Copy-Item -LiteralPath (Join-Path $templateRoot 'README.md'),(Join-Path $templateRoot 'Prepare-DisposableVm.ps1') -Destination $out
        Copy-Item -LiteralPath 'windows/tests/Squadock.Lifecycle.Qa/README.md' -Destination (Join-Path $out 'LIFECYCLE-QA-README.md')
        $ledger=[ordered]@{notice='NOT FOR DISTRIBUTION; synthetic local test identities only';source_commit=$commit;spki_sha256=$fingerprint;helper_inventory_sha256=$helperHash;lifecycle_manifest_sha256=$lifecycleHash;lifecycle_inventory_sha256=$lifecycleInventory}
        $ledger|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $out 'fixture-ledger.json') -Encoding utf8NoBOM
        $sumLines=Get-ChildItem -LiteralPath $out -File -Recurse|ForEach-Object {
            $rel=[IO.Path]::GetRelativePath($out,$_.FullName).Replace('\','/')
            "$((Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant())  $rel"
        }|Sort-Object
        $sumLines|Set-Content -LiteralPath (Join-Path $out 'FIXTURE-SHA256SUMS.txt') -Encoding ascii
        $sumHash=(Get-FileHash -LiteralPath (Join-Path $out 'FIXTURE-SHA256SUMS.txt')).Hash.ToLowerInvariant()
        "Review bundle SHA256 list: $sumHash"
        "fixture_path=$out"|Out-File -LiteralPath $env:GITHUB_OUTPUT -Append -Encoding utf8
    } finally {Pop-Location}
} finally {$rsa.Dispose()}
