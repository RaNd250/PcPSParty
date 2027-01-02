# SPDX-License-Identifier: AGPL-3.0-or-later
# Run only on a fresh GitHub-hosted Windows x64 VM. Never on a developer/user PC.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:SQUADOCK_DISPOSABLE_BETA_QA -cne '1') {
    throw 'Disposable GitHub-hosted runner and explicit SQUADOCK_DISPOSABLE_BETA_QA=1 required.'
}
if (-not [Environment]::Is64BitProcess -or -not [OperatingSystem]::IsWindows()) { throw 'Native x64 Windows required.' }
$principal = [Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Elevated disposable runner required.' }
$fixtureProject = Join-Path $PSScriptRoot '../Squadock.Beta.QaFixture/Squadock.Beta.QaFixture.csproj'
$harnessProject = Join-Path $PSScriptRoot 'Squadock.Beta.Qa.csproj'
$qaOutput = Join-Path $env:RUNNER_TEMP ('squadock-beta-qa-' + [guid]::NewGuid().ToString('N'))
$fixtureOutput = Join-Path $qaOutput 'fixture'
$harnessOutput = Join-Path $qaOutput 'harness'
dotnet publish $fixtureProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $fixtureOutput
if ($LASTEXITCODE -ne 0) { throw 'Inert fixture publish failed.' }
dotnet build $harnessProject -c Release -o $harnessOutput
if ($LASTEXITCODE -ne 0) { throw 'QA harness build failed.' }
Copy-Item -LiteralPath (Join-Path $fixtureOutput 'Squadock.Beta.QaFixture.exe') -Destination (Join-Path $harnessOutput 'Squadock.Beta.QaFixture.exe') -ErrorAction Stop
# Fixed apphost, no external arguments or downloaded executable. No fixture or
# harness output should ever be uploaded as a production release artifact.
& (Join-Path $harnessOutput 'Squadock.Beta.Qa.exe')
if ($LASTEXITCODE -ne 0) { throw "Protected Windows QA failed ($LASTEXITCODE)." }
