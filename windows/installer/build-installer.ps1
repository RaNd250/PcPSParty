# SPDX-License-Identifier: AGPL-3.0-or-later
param(
    [Parameter(Mandatory=$true)][string]$PublishDirectory,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [Parameter(Mandatory=$true)][string]$Version
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^[2-9][0-9]{3}\.(?:[1-9]|1[0-2])\.(?:0|[1-9][0-9]{0,2})\.0$') { throw 'Invalid canonical app version.' }
$publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
$out = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$pin = Get-Content -LiteralPath (Join-Path $publish 'BRIDGE-PIN.json') -Raw | ConvertFrom-Json
$required = @('SquadDock.Windows.exe','resources.pri','resources.pri.sha256','BUILD-INFO.txt','BRIDGE-BUNDLE-INFO.txt','BRIDGE-SHA256SUMS.txt','BRIDGE-PACKAGE-PROVENANCE.txt','BRIDGE-PIN.json','THIRD_PARTY_NOTICES.md','NAudio-LICENSE.txt','LICENSE','SquadDock-historical-MIT.txt','CHANGELOG.md','PRIVACY.md','InnoSetup-LICENSE.txt','Assets\squaddock.ico') + @($pin.dlls)
foreach ($rel in $required) { if (!(Test-Path -LiteralPath (Join-Path $publish $rel) -PathType Leaf)) { throw "Required published file missing: $rel" } }
if (!(Test-Path -LiteralPath (Join-Path $publish 'BridgeNotices') -PathType Container)) { throw 'Native license directory missing.' }
$unexpected = @(Get-ChildItem -LiteralPath $publish -File -Recurse | Where-Object { $_.Name -match '(?i)(QaFixture|SquadDock\.Core\.Tests|testhost|\.wav$|\.zip$)' })
if ($unexpected.Count -ne 0) { throw 'Unexpected fixture, test, audio or archive file in normal publish directory.' }
$exe = Join-Path $publish 'SquadDock.Windows.exe'
$info = (Get-Item -LiteralPath $exe).VersionInfo
if ($info.ProductName -cne 'SquadDock' -or $info.FileVersion -cne $Version -or $info.ProductVersion -cne $Version) { throw 'Published executable version mismatch.' }
if ((Get-AuthenticodeSignature -LiteralPath $exe).Status -ne 'NotSigned') { throw 'Unsigned beta packaging only; signed release has a separate gate.' }

# Official immutable Inno Setup 6.7.4 release (verified signed tag c2913c9).
# SHA-256 from official GitHub Releases asset metadata, checked before executing.
$compilerPackage = Join-Path $env:RUNNER_TEMP 'innosetup-6.7.4-verified.exe'
$compilerRoot = Join-Path $env:RUNNER_TEMP 'squaddock-inno-6.7.4'
Invoke-WebRequest -Uri 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe' -OutFile $compilerPackage
if ((Get-FileHash -LiteralPath $compilerPackage -Algorithm SHA256).Hash.ToLowerInvariant() -cne 'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c') {
    throw 'Inno compiler package SHA-256 mismatch.'
}
$process = Start-Process -FilePath $compilerPackage -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/CURRENTUSER',('/DIR="' + $compilerRoot + '"')) -PassThru -Wait
if ($process.ExitCode -ne 0) { throw "Pinned Inno compiler install failed: $($process.ExitCode)" }
$compiler = Join-Path $compilerRoot 'ISCC.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'Pinned compiler not found.' }
# The official ISCC resource may have a non-release file-version string.
# Its signed-tag Projects/ISCC.dpr emits the actual loaded engine version
# as "Compiler engine version: ..."; require that exact release identity.
Write-Host "Compiler executable PE metadata: $((Get-Item -LiteralPath $compiler).VersionInfo.FileVersion)"
$compilerLog = & $compiler "/DAppVersion=$Version" "/DPublishDir=$publish" "/DOutputDir=$out" (Join-Path $PSScriptRoot 'SquadDock.iss') 2>&1
$compilerExit = $LASTEXITCODE
$compilerLog | ForEach-Object { Write-Host $_ }
if ($compilerExit -ne 0) { throw 'Installer compiler failed.' }
if (!($compilerLog | Where-Object { [string]$_ -match '^Compiler engine version:.*\b6\.7\.4(?=[^0-9.]|$)' })) {
    throw 'Unexpected compiler engine version; refusing installer artifact.'
}
$setupName = "SquadDock-$Version-Windows-x64-UNSIGNED-BETA-Setup.exe"
$setup = Join-Path $out $setupName
if (!(Test-Path -LiteralPath $setup -PathType Leaf)) { throw 'Versioned installer missing.' }
if ((Get-AuthenticodeSignature -LiteralPath $setup).Status -ne 'NotSigned') { throw 'Unexpected installer signature status in unsigned beta lane.' }
$setupInfo = (Get-Item -LiteralPath $setup).VersionInfo
$fixedFileVersion = @($setupInfo.FileMajorPart,$setupInfo.FileMinorPart,$setupInfo.FileBuildPart,$setupInfo.FilePrivatePart) -join '.'
$fixedProductVersion = @($setupInfo.ProductMajorPart,$setupInfo.ProductMinorPart,$setupInfo.ProductBuildPart,$setupInfo.ProductPrivatePart) -join '.'
Write-Host "Installer metadata: file=$fixedFileVersion (text $($setupInfo.FileVersion)); product=$fixedProductVersion (text $($setupInfo.ProductVersion))"
# Inno pads its version-resource text slots with trailing ASCII spaces.
# Require the exact intended value after removing only that padding.
$setupNameText = ([string]$setupInfo.ProductName).TrimEnd(' ')
$setupFileText = ([string]$setupInfo.FileVersion).TrimEnd(' ')
$setupProductText = ([string]$setupInfo.ProductVersion).TrimEnd(' ')
Write-Host "Installer product name: '$setupNameText'"
if ($fixedFileVersion -cne $Version -or $fixedProductVersion -cne $Version -or
    $setupFileText -cne $Version -or $setupProductText -cne $Version -or $setupNameText -cne 'SquadDock') {
    throw 'Installer fixed PE or normalized text version/product mismatch.'
}
$sha = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
"$sha  $setupName" | Set-Content -LiteralPath "$setup.sha256" -Encoding ascii
Write-Host "Built unsigned beta setup version $Version, SHA-256 $sha"
