<#
.SYNOPSIS
    One-line web installer for Copilot Key to AI (https://github.com/sputtx/copilot-key-to-ai).
    Downloads the readable C# source and installer scripts over HTTPS into a temporary folder,
    compiles locally with Windows' built-in .NET Framework compiler (csc.exe), and cleans up.
#>

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$baseUrl = 'https://raw.githubusercontent.com/sputtx/copilot-key-to-ai/main'
$tempDir = Join-Path $env:TEMP ("CopilotKeyToAI_Setup_" + [Guid]::NewGuid().ToString('N'))
New-Item -Path $tempDir -ItemType Directory -Force | Out-Null

try {
    Write-Host "Downloading Copilot Key to AI from GitHub..." -ForegroundColor Cyan
    foreach ($file in @('CopilotKeyToAI.cs', 'install.ps1', 'uninstall.ps1', 'Uninstall.cmd')) {
        $dest = Join-Path $tempDir $file
        Invoke-WebRequest -Uri "$baseUrl/$file" -OutFile $dest -UseBasicParsing
    }

    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $tempDir 'install.ps1')
    if ($LASTEXITCODE -ne 0) {
        throw "Installer exited with code $LASTEXITCODE."
    }
}
finally {
    Remove-Item -Path $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}
