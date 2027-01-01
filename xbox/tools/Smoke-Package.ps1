<#
.SYNOPSIS
  MANUAL Windows smoke check for the SquadDock Xbox prototype: generate assets, restore,
  and ATTEMPT to build an UNSIGNED x64 package. Does NOT deploy, sign, upload or contact any service.

.NOTES
  AUTHORED ON LINUX, NEVER EXECUTED. Treat a failure as information about this script or
  your toolchain, not necessarily about the app. A green run proves only that MSBuild
  produced a package on your machine; it says nothing about Xbox hardware, Developer
  Mode, the Store or certification. Run from any directory:  .\xbox\tools\Smoke-Package.ps1
#>
[CmdletBinding()]
param(
  [ValidateSet('Debug', 'Release')]
  [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$xbox = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $xbox 'SquadDock.Xbox.sln'

# 1. Pure-Python checks (no Windows SDK needed).
$python = Get-Command py -ErrorAction SilentlyContinue
if ($python) { $pyArgs = @('-3') } else { $python = Get-Command python -ErrorAction SilentlyContinue; $pyArgs = @() }
if (-not $python) { throw 'Python 3 is required to generate the placeholder assets and run the core tests.' }

& $python.Source @pyArgs (Join-Path $xbox 'tools\generate_assets.py')
if ($LASTEXITCODE -ne 0) { throw 'Asset generation failed.' }
& $python.Source @pyArgs -m unittest discover -s (Join-Path $xbox 'core') -v
if ($LASTEXITCODE -ne 0) { throw 'Python core/guard tests failed.' }

# 2. Optional: C# reducer conformance (needs the .NET SDK).
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
  dotnet run --project (Join-Path $xbox 'tests\SquadDock.Core.Conformance') -- $xbox
  if ($LASTEXITCODE -ne 0) { throw 'C# conformance vectors failed.' }
} else {
  Write-Warning 'dotnet not found: skipping the C# conformance run.'
}

# 3. Locate MSBuild through vswhere (Visual Studio with the UWP workload).
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'vswhere.exe not found: install Visual Studio with the Universal Windows Platform workload.' }
$msbuild = & $vswhere -latest -requires Microsoft.VisualStudio.Workload.Universal -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'MSBuild with the UWP workload not found.' }

# 4. Restore (needs NuGet network access on the BUILD machine only) and build, x64, unsigned.
& $msbuild $solution /t:Restore /p:Configuration=$Configuration /p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }
& $msbuild $solution /t:Build /p:Configuration=$Configuration /p:Platform=x64 `
  /p:GenerateAppxPackageOnBuild=true /p:AppxBundle=Never /p:AppxPackageSigningEnabled=false /p:UapAppxPackageBuildMode=SideloadOnly `
  /p:GenerateAppxPackageOnBuild=true
if ($LASTEXITCODE -ne 0) { throw 'MSBuild failed.' }

Write-Host 'Build finished. Nothing was signed, deployed or uploaded.'
Write-Host 'Next (manual, in Visual Studio): pair the console in Dev Home / Device Portal, select x64 + Remote Machine, deploy.'
