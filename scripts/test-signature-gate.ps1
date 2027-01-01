$ErrorActionPreference = 'Stop'
$gate = Join-Path $PSScriptRoot 'verify-windows-signature.ps1'
$tokens = $null; $errors = $null
[void][System.Management.Automation.Language.Parser]::ParseFile($gate,[ref]$tokens,[ref]$errors)
if ($errors.Count -gt 0) { throw ($errors | Out-String) }
Write-Host 'PowerShell syntax: valid'
$dir = Join-Path ([System.IO.Path]::GetTempPath()) ('SquadDock-signcheck-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
try {
    $fixture = Join-Path $dir 'SquadDock.exe'
    [IO.File]::WriteAllBytes($fixture, [byte[]](77,90,0,0))
    function Assert-Rejected([scriptblock]$Command, [string]$Label) {
        try { & $Command; $accepted = $true } catch { $accepted = $false }
        if ($accepted) { throw "$Label was accepted" }
        Write-Host "$Label rejected"
    }
    Assert-Rejected { & $gate -Path $fixture -ExpectedThumbprint ('0'*40) -ExpectedVersion '0.1.0.0' } 'Unsigned synthetic fixture'
    Assert-Rejected { & $gate -Path $fixture -ExpectedThumbprint 'bad' -ExpectedVersion '0.1.0.0' } 'Invalid certificate fingerprint'
    Assert-Rejected { & $gate -Path $fixture -ExpectedThumbprint ('0'*40) -ExpectedVersion 'bad' } 'Invalid product version'
    Assert-Rejected { & $gate -Path (Join-Path $dir 'missing.exe') -ExpectedThumbprint ('0'*40) -ExpectedVersion '0.1.0.0' } 'Missing artifact'
} finally { Remove-Item -LiteralPath $dir -Recurse -Force }
