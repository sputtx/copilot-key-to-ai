<#
.SYNOPSIS
    Compiles and installs CopilotKeyToAI locally for the current Windows user (no admin rights required).
#>

$ErrorActionPreference = 'Stop'

# Clear Mark-of-the-Web if user downloaded repository as a .zip archive
Get-ChildItem -Path $PSScriptRoot -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue

$sourceFile = Join-Path $PSScriptRoot 'CopilotKeyToAI.cs'
if (-not (Test-Path $sourceFile)) {
    throw "Could not find CopilotKeyToAI.cs next to install.ps1."
}

$cscCandidates = @(
    "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "$env:SystemRoot\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) {
    throw "Could not find .NET Framework csc.exe on this machine."
}

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\CopilotKeyToAI'
$targetExe  = Join-Path $installDir 'CopilotKeyToAI.exe'
$targetSrc  = Join-Path $installDir 'CopilotKeyToAI.cs'

New-Item -Path $installDir -ItemType Directory -Force | Out-Null

# Stop any previous instance cleanly
Get-Process -Name 'CopilotKeyToAI' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

Write-Host "Compiling CopilotKeyToAI.exe locally..." -ForegroundColor Cyan
& $csc /nologo /target:winexe /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.dll /out:$targetExe $sourceFile
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE."
}

Copy-Item -Path $sourceFile -Destination $targetSrc -Force
foreach ($helper in @('uninstall.ps1', 'Uninstall.cmd')) {
    $helperPath = Join-Path $PSScriptRoot $helper
    if (Test-Path $helperPath) {
        Copy-Item -Path $helperPath -Destination (Join-Path $installDir $helper) -Force
    }
}

# Register autostart for current user (no UAC required)
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
Set-ItemProperty -Path $runKey -Name 'CopilotKeyToAI' -Value "`"$targetExe`""

# Start detached via Explorer so it lives quietly in the system tray
Start-Process -FilePath 'explorer.exe' -ArgumentList "`"$targetExe`""

$proc = $null
for ($i = 0; $i -lt 15; $i++) {
    Start-Sleep -Milliseconds 300
    $proc = Get-Process -Name 'CopilotKeyToAI' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($proc) { break }
}
if ($proc) {
    $sizeKb = [math]::Round((Get-Item $targetExe).Length / 1KB, 1)
    Write-Host "`nInstalled and running in your system tray! (PID: $($proc.Id), Size: $sizeKb KB)" -ForegroundColor Green
    Write-Host "Location : $targetExe"
    Write-Host "Autostart: Enabled for current user"
    Write-Host "`nClick the sparkle icon in the '^' tray arrow to pick your AI app, or press your Copilot key!" -ForegroundColor Green
} else {
    Write-Warning "Installed to $targetExe, but the background process was not detected. Try launching it manually."
}
