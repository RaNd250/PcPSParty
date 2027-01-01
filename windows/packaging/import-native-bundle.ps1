# SPDX-License-Identifier: AGPL-3.0-or-later
# The reviewed pin file contains only immutable, independently verified inputs.
param(
    [Parameter(Mandatory=$true)][string]$PinFile,
    [Parameter(Mandatory=$true)][string]$PublishDirectory
)
$ErrorActionPreference = 'Stop'
$pin = Get-Content -LiteralPath $PinFile -Raw | ConvertFrom-Json
if ($pin.repository -cne 'RaNd250/squadock' -or $pin.repositoryId -ne 1517378011 -or $env:GITHUB_REPOSITORY -cne $pin.repository -or $env:GITHUB_REPOSITORY_ID -cne ([string]$pin.repositoryId)) { throw 'Unexpected repository.' }
$repo = gh api "repos/$($pin.repository)" | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $repo.id -ne $pin.repositoryId -or $repo.full_name -cne $pin.repository) { throw 'Renamed repository identity differs from reviewed pin.' }
foreach ($hash in @($pin.sourceTree, $pin.workflowHead)) { if ($hash -cnotmatch '^[0-9a-f]{40}$') { throw 'Invalid source pin.' } }
if ($pin.archiveSha256 -cnotmatch '^[0-9a-f]{64}$' -or ([string]$pin.artifactId) -notmatch '^[1-9][0-9]*$' -or ([string]$pin.runId) -notmatch '^[1-9][0-9]*$') { throw 'Invalid artifact pin.' }
$tree = git rev-parse HEAD:native/chiaki-party
if ($LASTEXITCODE -ne 0 -or $tree -cne $pin.sourceTree) { throw 'Native source tree differs from reviewed bundle.' }
$run = gh api "repos/$($pin.repository)/actions/runs/$($pin.runId)" | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $run.id -ne $pin.runId -or $run.repository.id -ne $pin.repositoryId -or $run.head_repository.id -ne $pin.repositoryId -or $run.head_sha -cne $pin.workflowHead -or $run.conclusion -cne 'success') { throw 'Reviewed native workflow did not succeed on pinned head.' }
$artifact = gh api "repos/$($pin.repository)/actions/artifacts/$($pin.artifactId)" | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $artifact.id -ne $pin.artifactId -or $artifact.expired -or $artifact.workflow_run.id -ne $pin.runId -or $artifact.workflow_run.repository_id -ne $pin.repositoryId -or $artifact.workflow_run.head_repository_id -ne $pin.repositoryId -or $artifact.workflow_run.head_sha -cne $pin.workflowHead -or $artifact.name -cne $pin.artifactName -or $artifact.digest -cne "sha256:$($pin.archiveSha256)") { throw 'Native artifact metadata differs from reviewed pin, or artifact expired.' }
$zip = Join-Path $env:RUNNER_TEMP 'native-bridge-reviewed.zip'
# curl preserves binary bytes; redirects do not forward auth to another origin.
& curl.exe --fail --silent --show-error --location --max-time 120 --max-filesize 536870912 --header "Authorization: Bearer $env:GH_TOKEN" --output $zip "https://api.github.com/repos/$($pin.repository)/actions/artifacts/$($pin.artifactId)/zip"
if ($LASTEXITCODE -ne 0 -or (Get-Item -LiteralPath $zip).Length -ne $pin.archiveBytes -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant() -cne $pin.archiveSha256) { throw 'Native archive SHA256 mismatch.' }

$dest = Join-Path $env:RUNNER_TEMP 'native-bridge-reviewed'
if (Test-Path -LiteralPath $dest) { throw 'Reviewed extraction directory already exists.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
try {
    $paths = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [long]$bytes = 0
    if ($archive.Entries.Count -eq 0 -or $archive.Entries.Count -gt 3000) { throw 'Invalid native archive entry count.' }
    foreach ($entry in $archive.Entries) {
        $path = $entry.FullName.Replace('\','/')
        $clean = $path.TrimEnd('/')
        if (!$clean -or $clean.StartsWith('/') -or $clean.Contains(':') -or ($clean.Split('/') | Where-Object { !$_.Length -or $_.EndsWith('.') -or $_.EndsWith(' ') }) -or !$paths.Add($clean)) { throw 'Unsafe/duplicate native archive path.' }
        if ((($entry.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000) { throw 'Unexpected symlink in native archive.' }
        $bytes += $entry.Length
        if ($bytes -gt 536870912) { throw 'Native extraction size exceeded.' }
    }
} finally { $archive.Dispose() }
Expand-Archive -LiteralPath $zip -DestinationPath $dest
$bridge = @(Get-ChildItem -LiteralPath $dest -Recurse -File -Filter 'libsquaddock_party_bridge_shared.dll')
if ($bridge.Count -ne 1) { throw 'Expected one native bridge library.' }
$root = $bridge[0].DirectoryName
if ($root -cne (Resolve-Path -LiteralPath $dest).Path) { throw 'Unexpected nested native bundle layout.' }
$expected = @($pin.dlls)
$expectedRootFiles = @($expected) + @('BUNDLE-INFO.txt','SHA256SUMS.txt','PACKAGE-PROVENANCE.txt','THIRD_PARTY_NOTICES.md')
$rootFiles = @(Get-ChildItem -LiteralPath $root -File | ForEach-Object Name)
if (@(Compare-Object ($expectedRootFiles | Sort-Object) ($rootFiles | Sort-Object) -CaseSensitive).Count -ne 0) { throw 'Unexpected top-level native bundle file.' }
$rootDirectories = @(Get-ChildItem -LiteralPath $root -Directory | ForEach-Object Name)
if ($rootDirectories.Count -ne 1 -or $rootDirectories[0] -cne 'licenses') { throw 'Unexpected native bundle directory.' }
$info = Get-Content -LiteralPath (Join-Path $root 'BUNDLE-INFO.txt')
if ($info -cnotcontains "SquadDock commit: $($pin.workflowHead)" -or $info -cnotcontains "Native source tree: $($pin.sourceTree)") { throw 'Native provenance text disagrees with pin.' }
$provenance = Get-Content -LiteralPath (Join-Path $root 'PACKAGE-PROVENANCE.txt')
$missing = @($provenance | ForEach-Object {
    $m = [regex]::Match($_, '^NOTICE: no installed package-specific license text for ([A-Za-z0-9._+-]+);')
    if ($m.Success) { $m.Groups[1].Value }
    elseif ($_ -match '^NOTICE: no installed package-specific license text') { throw 'Unexpected missing-license marker.' }
})
$allMissingMarkers = @($provenance | Where-Object { $_ -match '^NOTICE: no installed package-specific license text' })
if ($allMissingMarkers.Count -ne 1 -or $allMissingMarkers[0] -cne $pin.reviewedLicenses.soleMissingMarker) { throw 'Unexpected native license marker; re-audit required.' }
$supplements = @($pin.supplementaryLicenses)
$reviewedPackages = @($supplements | ForEach-Object package | Sort-Object -Unique)
if (($missing.Count -eq 0) -ne ($reviewedPackages.Count -eq 0) -or ($missing.Count -gt 0 -and $reviewedPackages.Count -gt 0 -and @(Compare-Object @($missing | Sort-Object -Unique) @($reviewedPackages) -CaseSensitive).Count -ne 0)) { throw 'Native license audit incomplete; missing package-specific notices must have exact verified companions.' }
$actual = @(Get-ChildItem -LiteralPath $root -File -Filter '*.dll' | ForEach-Object Name)
if ($expected.Count -eq 0 -or @(Compare-Object ($expected | Sort-Object) ($actual | Sort-Object) -CaseSensitive).Count -ne 0) { throw 'Wrong native DLL closure.' }
$sums = @{}
foreach ($line in Get-Content -LiteralPath (Join-Path $root 'SHA256SUMS.txt')) {
    $match = [regex]::Match($line, '^([0-9a-f]{64})[ 	]+\*?\./([A-Za-z0-9_.+-]+\.dll)$')
    if (!$match.Success) { throw 'Invalid native DLL manifest entry.' }
    $name = $match.Groups[2].Value
    if ($sums.ContainsKey($name)) { throw 'Duplicate native DLL hash.' }
    $sums[$name] = $match.Groups[1].Value
}
if ($sums.Count -ne $expected.Count -or ($sums['libsquaddock_party_bridge_shared.dll'] -cne $pin.bridgeSha256 -or $sums['libidn2-0.dll'] -cne $pin.reviewedLicenses.libidn2DllSha256)) { throw 'Native DLL manifest or bridge digest mismatch.' }
foreach ($name in $expected) {
    if ($name -cnotmatch '^[A-Za-z0-9_.+-]+\.dll$' -or !$sums.ContainsKey($name)) { throw 'Unexpected native filename.' }
    $src = Join-Path $root $name
    if ((Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash.ToLowerInvariant() -cne $sums[$name]) { throw "Native DLL hash failed: $name" }
    $target = Join-Path $PublishDirectory $name
    if (Test-Path -LiteralPath $target) { throw "Native DLL collision: $name" }
    Copy-Item -LiteralPath $src -Destination $target
}
foreach ($name in @('BUNDLE-INFO.txt','SHA256SUMS.txt','PACKAGE-PROVENANCE.txt')) {
    if (!(Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)) { throw "Native bundle metadata missing: $name" }
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination (Join-Path $PublishDirectory "BRIDGE-$name")
}
$licenseSource = Join-Path $root 'licenses'
if (!(Test-Path -LiteralPath $licenseSource -PathType Container)) { throw 'Native licenses missing.' }
$licenseTarget = Join-Path $PublishDirectory 'BridgeNotices'
if (Test-Path -LiteralPath $licenseTarget) { throw 'Native license destination already exists.' }
# Copy reviewed native notices only, never DLLs or experimental executables from the notice tree.
$originalLicenseFiles = @(Get-ChildItem -LiteralPath $licenseSource -Recurse -File)
if ($originalLicenseFiles.Count -ne $pin.reviewedLicenses.nativeArchiveLicenseFiles) { throw 'Original native notices count changed.' }
foreach ($file in $originalLicenseFiles) {
    if ($file.Extension -in @('.exe','.dll','.ps1','.bat','.cmd','.msi','.sys')) { throw 'Executable file in native notice tree.' }
}
Copy-Item -LiteralPath $licenseSource -Destination $licenseTarget -Recurse
foreach ($entry in $supplements) {
    if ($entry.package -cnotmatch '^[A-Za-z0-9._+-]+$' -or $entry.file -cnotmatch '^windows/legal/native/[A-Za-z0-9._+-]+/[A-Za-z0-9._+-]+$' -or $entry.sha256 -cnotmatch '^[0-9a-f]{64}$' -or $entry.source -cnotmatch '^https://') { throw 'Invalid reviewed license companion.' }
    $source = (Resolve-Path -LiteralPath $entry.file).Path
    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant() -cne $entry.sha256) { throw 'License companion digest mismatch.' }
    $targetDir = Join-Path $licenseTarget "reviewed-companions/$($entry.package)"
    New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
    $target = Join-Path $targetDir ([IO.Path]::GetFileName($source))
    if (Test-Path -LiteralPath $target) { throw 'Duplicate license companion.' }
    Copy-Item -LiteralPath $source -Destination $target
}
Copy-Item -LiteralPath $PinFile -Destination (Join-Path $PublishDirectory 'BRIDGE-PIN.json')
Write-Host "Verified native artifact $($pin.artifactId), exact $($expected.Count) DLL closure and source licenses."
