# MakeRelease.ps1 -- create a GitHub release and upload a build artifact.
#
# ASCII-only on purpose: PowerShell 5.1 reads .ps1 as ANSI unless the file has a
# UTF-8 BOM, so Chinese literals in here would get mangled. Release notes are
# read from a separate UTF-8 file instead.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\MakeRelease.ps1 `
#       -Tag v1.1.0 -ZipPath ATKBatteryTray-1.1.0.zip
#
# How it authenticates:
#   It asks Git Credential Manager for the credential that `git push` already
#   stored (browser OAuth). The token is used in-memory only and never printed.
#   Requires `git credential-manager get` to work -- note that on this machine
#   `git credential fill` is broken ("refusing to work with credential missing
#   protocol field") while the helper itself works fine.
#
# Note: `gh` is not needed. `winget install GitHub.cli` fails here because
# GitHub Releases downloads time out on this network.

param(
    [string]$Repo      = 'WangTianhe12138/ATK-BatteryTray',
    [string]$Tag       = 'v1.1.0',
    [string]$ZipPath   = 'ATKBatteryTray-1.1.0.zip',
    [string]$NotesPath = ''
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if (-not $ZipPath.Contains('\') -and -not $ZipPath.Contains(':')) { $ZipPath = Join-Path $root $ZipPath }
if ($NotesPath -eq '') { $NotesPath = Join-Path $root 'release-notes.md' }
if (-not (Test-Path $ZipPath)) { throw "zip not found: $ZipPath" }
$assetName = Split-Path -Leaf $ZipPath

# ---- 1. pull the credential Git Credential Manager already stored ----
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = 'git'
$psi.Arguments = 'credential-manager get'
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.UseShellExecute = $false
$proc = [System.Diagnostics.Process]::Start($psi)
$req = [System.Text.Encoding]::ASCII.GetBytes("protocol=https`nhost=github.com`n`n")
$proc.StandardInput.BaseStream.Write($req, 0, $req.Length)
$proc.StandardInput.BaseStream.Flush()
$proc.StandardInput.Close()
$credOut = $proc.StandardOutput.ReadToEnd()
$credErr = $proc.StandardError.ReadToEnd()
$proc.WaitForExit()
if ($proc.ExitCode -ne 0) { throw "git credential-manager get failed: $credErr" }

$token = $null
foreach ($line in ($credOut -split "`r?`n")) {
    if ($line -like 'password=*') { $token = $line.Substring(9) }
}
if (-not $token) { throw 'no credential found in Git Credential Manager' }
Write-Host ("credential found, token length = " + $token.Length)

$apiHeaders = @{
    'Authorization'        = "Bearer $token"
    'User-Agent'           = 'ATK-BatteryTray-release'
    'Accept'               = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2022-11-28'
}

# ---- 2. create the release (the tag is auto-created from the default branch) ----
$notes = if (Test-Path $NotesPath) {
    [System.IO.File]::ReadAllText($NotesPath, [System.Text.Encoding]::UTF8)
} else { '' }

$payload = @{
    tag_name    = $Tag
    name        = $Tag
    body        = $notes
    draft       = $false
    prerelease = $false
} | ConvertTo-Json -Depth 5

$release = Invoke-RestMethod -Method Post `
    -Uri "https://api.github.com/repos/$Repo/releases" `
    -Headers $apiHeaders `
    -Body ([System.Text.Encoding]::UTF8.GetBytes($payload)) `
    -ContentType 'application/json; charset=utf-8'
Write-Host ("release created: id=" + $release.id + "  url=" + $release.html_url)

# ---- 3. upload the artifact ----
$bytes = [System.IO.File]::ReadAllBytes($ZipPath)
$uploadHeaders = @{
    'Authorization' = "Bearer $token"
    'User-Agent'    = 'ATK-BatteryTray-release'
}
$asset = Invoke-RestMethod -Method Post `
    -Uri ("https://uploads.github.com/repos/$Repo/releases/" + $release.id + "/assets?name=" + [uri]::EscapeDataString($assetName)) `
    -Headers $uploadHeaders `
    -Body $bytes `
    -ContentType 'application/zip'
Write-Host ("asset uploaded: " + $asset.name + "  " + $asset.size + " bytes")
Write-Host ("download: " + $asset.browser_download_url)
