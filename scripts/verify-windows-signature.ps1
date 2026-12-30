<#
.SYNOPSIS
Fail-closed signature and product metadata check for an owned SquadDock PE.
Run on Windows after a verified trusted CI signing request.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$ExpectedThumbprint,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+\.\d+$')][string]$ExpectedVersion
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows Authenticode verification is required.' }
$file = Get-Item -LiteralPath $Path -ErrorAction Stop
if ($file.PSIsContainer -or $file.Extension -ine '.exe') {
    throw 'Expected an owned SquadDock executable.'
}
$signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
if ($signature.Status -ne 'Valid' -or -not $signature.SignerCertificate) {
    throw "Invalid Authenticode signature: $($signature.Status)"
}
if ($signature.SignerCertificate.Thumbprint -ine $ExpectedThumbprint) {
    throw 'Unexpected signing certificate.'
}
if (-not $signature.TimeStamperCertificate) {
    throw 'A trusted timestamp is required.'
}
$info = $file.VersionInfo
if ($info.ProductName -cne 'SquadDock' -or $info.ProductVersion -cne $ExpectedVersion) {
    throw 'Product name/version metadata mismatch.'
}
Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 |
    Select-Object Algorithm, Hash, Path
