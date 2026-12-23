# Build script for AtkBatteryTray (ASCII-only on purpose: PowerShell 5.1 reads
# .ps1 files as ANSI unless a UTF-8 BOM is present, which breaks CJK literals.)
$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'src'
$build = Join-Path $root 'build'
New-Item -ItemType Directory -Force -Path $build | Out-Null

Write-Host 'Building AtkBatteryTray.exe ...' -ForegroundColor Cyan

# --- app icon (.ico) so that Windows notification banners show a real icon ---
& $csc /nologo /codepage:65001 /platform:x64 `
    /out:"$build\MakeIcon.exe" `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    "$src\BatteryIcon.cs" "$src\MakeIcon.cs"
if ($LASTEXITCODE -ne 0) { throw 'MakeIcon build failed' }
& "$build\MakeIcon.exe" "$build\AtkTray.ico"
if ($LASTEXITCODE -ne 0) { throw 'MakeIcon run failed' }

# WinRT references are required by Toast.cs (Windows.UI.Notifications).
$winmd = 'C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.22621.0\Windows.winmd'
$fx = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path $winmd)) { throw "Windows.winmd not found: $winmd" }

& $csc /nologo /codepage:65001 /platform:x64 /target:winexe /optimize+ `
    /out:"$build\AtkBatteryTray.exe" `
    /win32icon:"$build\AtkTray.ico" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Core.dll `
    /reference:"$winmd" `
    /reference:"$fx\System.Runtime.WindowsRuntime.dll" `
    /reference:"$fx\System.Runtime.dll" `
    /reference:"$fx\System.Runtime.InteropServices.WindowsRuntime.dll" `
    "$src\AtkDongle.cs" "$src\AtkModels.cs" "$src\BatteryIcon.cs" "$src\Toast.cs" `
    "$src\AssemblyInfo.cs" "$src\Program.cs"
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

Write-Host 'Building AtkQuery.exe (debug CLI) ...' -ForegroundColor Cyan
& $csc /nologo /codepage:65001 /platform:x64 `
    /out:"$build\AtkQuery.exe" `
    "$src\AtkDongle.cs" "$src\AtkModels.cs" "$src\AtkQuery.cs"
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

Write-Host 'Building ChargeWatch.exe (dual-channel charge probe) ...' -ForegroundColor Cyan
& $csc /nologo /codepage:65001 /platform:x64 /optimize+ `
    /out:"$build\ChargeWatch.exe" `
    "$src\AtkDongle.cs" "$src\AtkModels.cs" "$src\ChargeWatch.cs"
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

Write-Host 'Building IconPreview.exe ...' -ForegroundColor Cyan
& $csc /nologo /codepage:65001 /platform:x64 `
    /out:"$build\IconPreview.exe" `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    "$src\BatteryIcon.cs" "$src\IconPreview.cs"
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

Write-Host 'Building IconVariantsPreview.exe (icon style playground) ...' -ForegroundColor Cyan
& $csc /nologo /codepage:65001 /platform:x64 /optimize+ `
    /out:"$build\IconVariantsPreview.exe" `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    "$src\BatteryIconVariants.cs" "$src\IconVariantsPreview.cs"
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

Write-Host 'Done:' -ForegroundColor Green
Get-ChildItem "$build\*.exe" | Select-Object Name, Length | Format-Table -AutoSize
Write-Host 'Run build\AtkBatteryTray.exe to start the tray app.' -ForegroundColor Green
