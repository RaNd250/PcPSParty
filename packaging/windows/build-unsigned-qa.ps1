<#
Build unsigned Windows x64 portable QA directory. No install, upload,
signing, external browser, PSN, microphone, or release operation.
Requires isolated CPython 3.14.11 with hash-pinned build tools.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    # Prebuilt research party bridge bundle (bridge DLL + its full runtime
    # closure incl. libjuice.dll), produced by the MSYS2 CI job from pinned
    # sources. Copied verbatim into bridge/ beside the executable.
    [Parameter(Mandatory)][string]$BridgeBundle)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows x64 is required.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw 'Choose a new output directory; no overwrite.' }
$bridgeSrc = [IO.Path]::GetFullPath($BridgeBundle)
if (-not (Test-Path -LiteralPath $bridgeSrc -PathType Container)) { throw 'Bridge bundle directory missing.' }
# MinGW prefixes the shared library with "lib"; accept either spelling.
$bridgeNames = @('squaddock_party_bridge_shared.dll', 'libsquaddock_party_bridge_shared.dll')
if (-not ($bridgeNames | Where-Object { Test-Path -LiteralPath (Join-Path $bridgeSrc $_) -PathType Leaf })) {
    throw 'Bridge bundle lacks squaddock_party_bridge_shared.dll.'
}
if (-not (Test-Path -LiteralPath (Join-Path $bridgeSrc 'libjuice.dll') -PathType Leaf)) {
    throw 'Bridge bundle lacks libjuice.dll (party voice ICE).'
}
New-Item -ItemType Directory -Path $out | Out-Null
$runtimeCode = @'
import json, pathlib, platform, sys, tkinter, PyInstaller
r = tkinter.Tk()
r.withdraw()
try:
    print(json.dumps({"python": platform.python_version(),
          "machine": platform.machine(), "tcl": r.tk.call("info", "patchlevel"),
          "tk": r.tk.call("package", "provide", "Tk"), "pyinstaller": PyInstaller.__version__,
          "pythonLicense": str(pathlib.Path(sys.base_prefix) / "LICENSE.txt")}))
finally:
    r.update_idletasks()
    r.destroy()
'@
$runtimeJson = & python -c $runtimeCode
if ($LASTEXITCODE -ne 0) { throw 'Runtime inspection failed.' }
$runtime = $runtimeJson | ConvertFrom-Json
if ($runtime.python -cne '3.14.11' -or $runtime.machine -ne 'AMD64' -or
    $runtime.pyinstaller -cne '6.22.3' -or $runtime.tcl -cne '9.0.5' -or $runtime.tk -cne '9.0.5') {
    throw 'Runtime does not match the reviewed Python/Tcl/Tk/PyInstaller versions.'
}
if (-not (Test-Path -LiteralPath $runtime.pythonLicense -PathType Leaf)) {
    throw 'Python distribution license missing.'
}
Push-Location $repo
try {
    $revision = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[0-9a-f]{40}$') { throw 'Source revision missing.' }
    $version = (& python -c "from pcpsparty import APP_VERSION; print(APP_VERSION)").Trim()
    if ($LASTEXITCODE -ne 0 -or $version -cne '2027.1.3.0') { throw 'Unexpected app version.' }
    $dist = Join-Path $out 'dist'
    $work = Join-Path $out 'work'
    $spec = Join-Path $out 'spec'
    $icons = Join-Path $repo 'assets/icons'
    $pyargs = @(
        '-m', 'PyInstaller', '--noconfirm', '--clean', '--noupx', '--onedir', '--windowed',
        '--name', 'SquadDock', '--paths', $repo,
        '--distpath', $dist, '--workpath', $work, '--specpath', $spec,
        '--exclude-module', 'pcpsparty.party_qa',
        '--icon', (Join-Path $icons 'squaddock.ico'),
        '--version-file', (Join-Path $PSScriptRoot 'version-info.txt'),
        '--add-data', "${icons}:assets/icons",
        (Join-Path $PSScriptRoot 'launcher.py')
    )
    & python @pyargs
    if ($LASTEXITCODE -ne 0) { throw 'PyInstaller failed.' }
    $bundle = Join-Path $dist 'SquadDock'
    $exe = Join-Path $bundle 'SquadDock.exe'
    $file = Get-Item -LiteralPath $exe -ErrorAction Stop
    $info = $file.VersionInfo
    if ($info.ProductName -cne 'SquadDock' -or $info.ProductVersion -cne $version -or
        $info.FileVersion -cne $version -or $info.OriginalFilename -cne 'SquadDock.exe') {
        throw 'PE product/version resource mismatch.'
    }
    $sig = Get-AuthenticodeSignature -LiteralPath $exe
    if ($sig.Status -ne 'NotSigned' -or $sig.SignerCertificate) {
        throw "Expected an unsigned QA executable, saw $($sig.Status)"
    }
    $targetLicenses = Join-Path $bundle 'LICENSES'
    New-Item -ItemType Directory -Path $targetLicenses | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $bundle
    Copy-Item -LiteralPath (Join-Path $repo 'THIRD_PARTY_NOTICES.md') -Destination $bundle
    foreach ($name in @('MIT.txt','Tcl-9.0.5.txt','Tk-9.0.5.txt','Pillow-MIT-CMU.txt')) {
        Copy-Item -LiteralPath (Join-Path $repo ('LICENSES/' + $name)) -Destination $targetLicenses
    }
    Copy-Item -LiteralPath $runtime.pythonLicense -Destination (Join-Path $targetLicenses 'Python-3.14.11.txt')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination (Join-Path $bundle 'UNSIGNED-QA-README.md')
    # Research party bridge: the native DLL and its whole runtime closure
    # (peer stack, curl, OpenSSL, Opus, zlib, MinGW runtime) live in one
    # bridge/ folder beside the exe. pcpsparty/squadbridge.py registers that
    # folder with add_dll_directory before loading and, when frozen, searches
    # nothing else on the machine. Research build; not a Sony-sanctioned
    # integration. See THIRD_PARTY_NOTICES.md for the bundled licenses.
    $bridgeDir = Join-Path $bundle 'bridge'
    Copy-Item -LiteralPath $bridgeSrc -Destination $bridgeDir -Recurse
    # Never bundle the separate native audio experiment, SDL2, private
    # credentials, or APKs. Bridge/peer-stack DLLs are allowed only inside
    # the bridge/ folder above; the frozen client refuses any other copy.
    $bridgePrefix = $bridgeDir + [IO.Path]::DirectorySeparatorChar
    foreach ($entry in Get-ChildItem -LiteralPath $bundle -Recurse -File) {
        $inBridge = $entry.FullName.StartsWith($bridgePrefix, [StringComparison]::OrdinalIgnoreCase)
        if ($entry.Name -match '(?i)^(SDL2|squaddock_chiaki_audio).*\.dll$') {
            throw "Unexpected package dependency: $($entry.Name)"
        }
        if ($entry.Name -match '(?i)^(squaddock_party_bridge|libsquaddock_party_bridge|libjuice|opus|libopus).*\.dll$' -and
            -not $inBridge) {
            throw "Bridge/peer-stack DLL outside bridge/ folder: $($entry.Name)"
        }
        if ($entry.Extension -match '(?i)^\.(apk|apks|har|pcap|pfx|p12|pem|key|keystore)$') {
            throw "Unexpected private-file type: $($entry.Name)"
        }
    }
    if (-not ($bridgeNames | Where-Object { Test-Path -LiteralPath (Join-Path $bridgeDir $_) -PathType Leaf })) {
        throw 'Bundled party bridge DLL missing after copy.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $bridgeDir 'libjuice.dll') -PathType Leaf)) {
        throw 'Bundled libjuice.dll missing after copy.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $bundle '_internal/assets/icons/squaddock.ico') -PathType Leaf)) {
        throw 'Bundled project icon missing.'
    }

    # Run actual frozen executable outside source checkout. All flags use
    # no account, browser, microphone or network.
    foreach ($flag in @('--self-test','--self-test-bridge','--self-test-window','--self-test-mic','--self-test-party-audio')) {
        $logFile = Join-Path $out ("frozen" + ($flag -replace '-', '') + ".log")
        $proc = Start-Process -FilePath $exe -ArgumentList $flag -WorkingDirectory $out `
            -RedirectStandardOutput $logFile -RedirectStandardError "$logFile.err" -PassThru
        if (-not $proc.WaitForExit(30000)) {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
            throw "Frozen executable timed out: $flag"
        }
        if ($proc.ExitCode -ne 0) {
            # Surface the reason (e.g. the bridge's load failure message)
            # instead of only the exit code.
            $output = (Get-Content -LiteralPath $logFile -ErrorAction SilentlyContinue) -join "`n"
            $errText = (Get-Content -LiteralPath "$logFile.err" -ErrorAction SilentlyContinue) -join "`n"
            throw "Frozen executable failed: $flag, exit $($proc.ExitCode)`nstdout: $output`nstderr: $errText"
        }
        Write-Host "Frozen SquadDock $flag passed."
    }

    # Unsigned QA must fail the ready-for-release signature gate.
    $rejected = $false
    try {
        & (Join-Path $repo 'scripts/verify-windows-signature.ps1') -Path $exe -ExpectedThumbprint ('0' * 40) -ExpectedVersion $version | Out-Null
    } catch {
        if ($_.Exception.Message -notmatch '^Invalid Authenticode signature:') { throw }
        $rejected = $true
    }
    if (-not $rejected) { throw 'Unsigned QA artifact passed release signature gate upstream.' }
    Write-Host 'Unsigned QA artifact rejected by release signature gate.'

    $metadata = [ordered]@{
        product = $info.ProductName; version = $info.ProductVersion; fileVersion = $info.FileVersion
        sourceRevision = $revision; source = "https://github.com/RaNd250/SquadDock/tree/$revision"
        signature = [string]$sig.Status; python = $runtime.python; tcl = $runtime.tcl; tk = $runtime.tk
        pyinstaller = $runtime.pyinstaller; packaging = 'onedir Windows x64 unsigned QA only'
        partyBridge = 'bundled research build in bridge/ (chiaki-ng-core + peer stack; see THIRD_PARTY_NOTICES.md)'
    }
    $metadata | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $bundle 'QA-BUILD.json') -Encoding utf8
    $bundlePrefix = $bundle.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $lines = foreach ($entry in Get-ChildItem -LiteralPath $bundle -Recurse -File | Sort-Object FullName) {
        $hash = (Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $relative = $entry.FullName.Substring($bundlePrefix.Length).Replace('\','/')
        "$hash  $relative"
    }
    $lines | Set-Content -LiteralPath (Join-Path $bundle 'SHA256SUMS.txt') -Encoding utf8
    Write-Host "Validated PE $($info.ProductName) $($info.ProductVersion), $($sig.Status)."
    $metadata | ConvertTo-Json -Compress
    Get-FileHash -LiteralPath $exe -Algorithm SHA256 | Select-Object Algorithm, Hash
    Write-Host 'Unsigned QA build verified locally; no artifact upload or release.'
} finally { Pop-Location }
