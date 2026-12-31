<#
.SYNOPSIS
    Stops CopilotKeyToAI, removes autostart, and deletes installed files.
#>

$ErrorActionPreference = 'SilentlyContinue'

Write-Host "Stopping CopilotKeyToAI..." -ForegroundColor Cyan
Get-Process -Name 'CopilotKeyToAI' | Stop-Process -Force
Start-Sleep -Milliseconds 300

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Get-ItemProperty -Path $runKey -Name 'CopilotKeyToAI') {
    Remove-ItemProperty -Path $runKey -Name 'CopilotKeyToAI'
    Write-Host "Removed autostart entry." -ForegroundColor Green
}

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\CopilotKeyToAI'
Set-Location $env:TEMP
if (Test-Path $installDir) {
    Remove-Item -Path $installDir -Recurse -Force
    Write-Host "Removed $installDir." -ForegroundColor Green
}

Write-Host "`nCopilotKeyToAI has been completely uninstalled." -ForegroundColor Green
