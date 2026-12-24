# SetVersion.ps1 -- stamp the version into src\AssemblyInfo.cs
#
# ASCII-only on purpose: PowerShell 5.1 reads .ps1 as ANSI unless the file has a
# UTF-8 BOM, so Chinese literals in here would get mangled.
#
# Used by .github\workflows\release.yml so that tagging v1.2.0 automatically
# produces an exe whose version resource says 1.2.0.
param(
    [Parameter(Mandatory = $true)]
    [string]$Version
)

$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "not a plain 3-part version: $Version" }

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$file = Join-Path $root 'src\AssemblyInfo.cs'
if (-not (Test-Path $file)) { throw "not found: $file" }

$text = [System.IO.File]::ReadAllText($file)
foreach ($attr in @('AssemblyVersion', 'AssemblyFileVersion', 'AssemblyInformationalVersion')) {
    $pattern = '(?m)^\[assembly: ' + $attr + '\("[^"]*"\)\]$'
    $text = [regex]::Replace($text, $pattern, ('[assembly: ' + $attr + '("' + $Version + '")]'))
}
[System.IO.File]::WriteAllText($file, $text, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "stamped version $Version into src\AssemblyInfo.cs"
Select-String -Path $file -Pattern '^\[assembly: Assembly.*Version' | ForEach-Object { '  ' + $_.Line }
