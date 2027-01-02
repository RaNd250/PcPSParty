# SPDX-License-Identifier: AGPL-3.0-or-later
# Package the exact, successful Windows QA payload. No signing or installation.
param(
    [Parameter(Mandatory=$true)][string]$PinFile,
    [Parameter(Mandatory=$true)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$pin = Get-Content -LiteralPath $PinFile -Raw | ConvertFrom-Json
if ($pin.repository -cne 'RaNd250/squadock' -or $pin.repositoryId -ne 1517378011 -or $env:GITHUB_REPOSITORY -cne $pin.repository -or $env:GITHUB_REPOSITORY_ID -cne ([string]$pin.repositoryId)) { throw 'Unexpected repository.' }
if ($pin.version -cnotmatch '^[0-9]{4}\.(?:[1-9]|1[0-2])\.(?:0|[1-9][0-9]{0,2})\.0$' -or $pin.workflowHead -cnotmatch '^[0-9a-f]{40}$' -or $pin.archiveSha256 -cnotmatch '^[0-9a-f]{64}$' -or ([string]$pin.artifactId) -notmatch '^[1-9][0-9]*$' -or ([string]$pin.runId) -notmatch '^[1-9][0-9]*$') { throw 'Invalid reviewed input pin.' }
$expectedName = "Squadock-$($pin.version)-Windows-x64-UNSIGNED-QA"
if ($pin.artifactName -cne $expectedName -or $pin.archiveBytes -le 0 -or $pin.archiveBytes -gt 536870912) { throw 'Invalid reviewed artifact name or size.' }
$repo = gh api "repos/$($pin.repository)" | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $repo.id -ne $pin.repositoryId -or $repo.full_name -cne $pin.repository) { throw 'Repository identity differs from reviewed pin.' }
$run = gh api "repos/$($pin.repository)/actions/runs/$($pin.runId)" | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $run.id -ne $pin.runId -or $run.repository.id -ne $pin.repositoryId -or $run.head_repository.id -ne $pin.repositoryId -or $run.head_sha -cne $pin.workflowHead -or $pin.event -cnotin @('push','workflow_dispatch') -or $run.event -cne $pin.event -or $run.conclusion -cne 'success' -or $run.path -cne '.github/workflows/windows-csharp-ci.yml') { throw 'Reviewed Windows workflow did not succeed on pinned head.' }
$artifact = gh api "repos/$($pin.repository)/actions/artifacts/$($pin.artifactId)" | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $artifact.id -ne $pin.artifactId -or $artifact.expired -or $artifact.workflow_run.id -ne $pin.runId -or $artifact.workflow_run.repository_id -ne $pin.repositoryId -or $artifact.workflow_run.head_repository_id -ne $pin.repositoryId -or $artifact.workflow_run.head_sha -cne $pin.workflowHead -or $artifact.name -cne $pin.artifactName -or $artifact.size_in_bytes -ne $pin.archiveBytes -or $artifact.digest -cne "sha256:$($pin.archiveSha256)") { throw 'Windows artifact differs from reviewed pin or expired.' }
$root = Join-Path $env:RUNNER_TEMP ("squadock-msix-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$zip = Join-Path $root 'reviewed-qa.zip'
# curl preserves binary bytes; redirects do not forward auth to another origin.
& curl.exe --fail --silent --show-error --location --max-time 180 --max-filesize 536870912 --header "Authorization: Bearer $env:GH_TOKEN" --output $zip "https://api.github.com/repos/$($pin.repository)/actions/artifacts/$($pin.artifactId)/zip"
if ($LASTEXITCODE -ne 0 -or (Get-Item -LiteralPath $zip).Length -ne $pin.archiveBytes -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant() -cne $pin.archiveSha256) { throw 'Reviewed QA archive digest mismatch.' }
$layout = Join-Path $root 'layout'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
try {
    $paths = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [long]$bytes = 0
    if ($archive.Entries.Count -eq 0 -or $archive.Entries.Count -gt 3000) { throw 'Unexpected QA archive entry count.' }
    foreach ($entry in $archive.Entries) {
        $path = $entry.FullName.Replace('\','/').TrimEnd('/')
        if (!$path -or $path.StartsWith('/') -or $path.Contains(':') -or ($path.Split('/') | Where-Object { !$_.Length -or $_ -eq '.' -or $_ -eq '..' -or $_.EndsWith('.') -or $_.EndsWith(' ') }) -or !$paths.Add($path)) { throw 'Unsafe or duplicate QA archive path.' }
        if ((($entry.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000) { throw 'Unexpected symlink.' }
        $bytes += $entry.Length
        if ($bytes -gt 1073741824) { throw 'QA extraction exceeds size limit.' }
    }
} finally { $archive.Dispose() }
Expand-Archive -LiteralPath $zip -DestinationPath $layout
$exe = Join-Path $layout 'Squadock.Windows.exe'
$info = (Get-Item -LiteralPath $exe).VersionInfo
if ($info.ProductName -cne 'Squadock' -or $info.FileVersion -cne $pin.version -or $info.ProductVersion -cne $pin.version) { throw 'Unexpected Windows executable identity.' }
$build = Get-Content -LiteralPath (Join-Path $layout 'BUILD-INFO.txt')
if ($build -cnotcontains "Commit: $($pin.workflowHead)" -or $build -cnotcontains "Version: $($pin.version)") { throw 'QA bundle provenance differs from pin.' }
foreach ($file in @('LICENSE','PRIVACY.md','BRIDGE-PIN.json','resources.pri','resources.pri.sha256','libsquaddock_party_bridge_shared.dll','THIRD_PARTY_NOTICES.md')) {
    if (!(Test-Path -LiteralPath (Join-Path $layout $file) -PathType Leaf)) { throw "Required QA payload file missing: $file" }
}

# Preserve all original bytes; only add manifest and Store tile assets.
$payload = @(Get-ChildItem -LiteralPath $layout -Recurse -File -Force)
$hashes = [ordered]@{}
foreach ($file in $payload) {
    $path = $file.FullName.Substring($layout.Length+1)
    $hashes[$path] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
}
foreach ($file in @('AppxManifest.xml','Assets\MsixStoreLogo.png','Assets\MsixSquare44.png','Assets\MsixSquare150.png')) {
    if (Test-Path -LiteralPath (Join-Path $layout $file)) { throw "MSIX layout collision: $file" }
}
[xml]$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'AppxManifest.template.xml') -Raw
$manifest.Package.Identity.Version = $pin.version
$manifest.Save((Join-Path $layout 'AppxManifest.xml'))

# Derive required tile sizes from the reviewed project icon, not an external image.
Add-Type -AssemblyName System.Drawing
$iconPath = Join-Path $PSScriptRoot '..\..\assets\icons\squaddock-512.png'
$image = [System.Drawing.Image]::FromFile((Resolve-Path -LiteralPath $iconPath).Path)
try {
    foreach ($tile in ([ordered]@{'MsixStoreLogo.png'=50;'MsixSquare44.png'=44;'MsixSquare150.png'=150}).GetEnumerator()) {
        $side = [int]$tile.Value
        $bitmap = [System.Drawing.Bitmap]::new($side,$side,[System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try {
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            try {
                $graphics.Clear([System.Drawing.Color]::Transparent)
                $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $graphics.DrawImage($image,0,0,$side,$side)
            } finally { $graphics.Dispose() }
            $bitmap.Save((Join-Path $layout ("Assets\" + $tile.Key)),[System.Drawing.Imaging.ImageFormat]::Png)
        } finally { $bitmap.Dispose() }
    }
} finally { $image.Dispose() }

$kits = Join-Path "${env:ProgramFiles(x86)}" 'Windows Kits\10\bin'
$tool = Get-ChildItem -LiteralPath $kits -Directory | Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } | Sort-Object { [Version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'x64\makeappx.exe' } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$tool) { throw 'No x64 Windows SDK MakeAppx.exe found.' }
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Output directory must be fresh.' }
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$name = "Squadock-$($pin.version)-Windows-x64-UNSIGNED-MSIX-QA.msix"
$package = Join-Path $OutputDirectory $name
& $tool pack /d $layout /p $package /h SHA256
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $package -PathType Leaf)) { throw 'MakeAppx validation/pack failed.' }

# Verify package has block map, no signature, correct manifest/payload, and
# independently run the exact recovered entrypoint's offline checks.
$packed = [System.IO.Compression.ZipFile]::OpenRead($package)
try {
    if ($null -eq $packed.GetEntry('AppxBlockMap.xml') -or $null -eq $packed.GetEntry('AppxManifest.xml') -or $null -ne $packed.GetEntry('AppxSignature.p7x')) { throw 'Unexpected package content/signature.' }
} finally { $packed.Dispose() }
$unpacked = Join-Path $root 'unpacked'
& $tool unpack /p $package /d $unpacked
if ($LASTEXITCODE -ne 0) { throw 'MSIX unpack failed.' }
foreach ($path in $hashes.Keys) {
    $recovered = Join-Path $unpacked $path
    if (!(Test-Path -LiteralPath $recovered -PathType Leaf) -or (Get-FileHash -LiteralPath $recovered -Algorithm SHA256).Hash -cne $hashes[$path]) { throw "Pack/unpack changed QA payload: $path" }
}
[xml]$actual = Get-Content -LiteralPath (Join-Path $unpacked 'AppxManifest.xml') -Raw
if ($actual.Package.Identity.Name -cne 'Squadock.Preview' -or $actual.Package.Identity.Publisher -cne 'CN=Squadock MSIX QA' -or $actual.Package.Identity.Version -cne $pin.version -or $actual.Package.Identity.ProcessorArchitecture -cne 'x64' -or $actual.Package.Applications.Application.Executable -cne 'Squadock.Windows.exe') { throw 'Invalid recovered MSIX identity/entrypoint.' }
foreach ($mode in @('--self-test','--self-test-native')) {
    $out = Join-Path $root ($mode.TrimStart('-') + '.json')
    $proc = Start-Process -FilePath (Join-Path $unpacked 'Squadock.Windows.exe') -ArgumentList $mode -Wait -PassThru -NoNewWindow -RedirectStandardOutput $out
    Get-Content -LiteralPath $out
    if ($proc.ExitCode -ne 0) { throw "Recovered QA entrypoint $mode failed." }
}
$hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $name" | Set-Content -LiteralPath (Join-Path $OutputDirectory 'SHA256SUMS.txt') -Encoding ascii
@"
UNSIGNED MSIX DEVELOPMENT QA — NOT A RELEASE OR STORE SUBMISSION.
Version: $($pin.version)
Exact successful Windows workflow: $($pin.runId)
Exact QA artifact: $($pin.artifactId) / $($pin.archiveSha256)
Preserved payload files: $($hashes.Count)
Validation: Windows SDK MakeAppx pack and unpack; original payload SHA256 parity; extracted headless/native offline self-tests.
No signing, package registration/activation, Store certification or live PSN testing was performed.
"@ | Set-Content -LiteralPath (Join-Path $OutputDirectory 'MSIX-QA.txt') -Encoding utf8
Write-Host "PASS: unsigned MSIX QA $name; $($hashes.Count) exact recovered payload files; SHA256 $hash"
