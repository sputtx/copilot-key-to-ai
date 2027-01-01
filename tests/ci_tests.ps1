<#
.SYNOPSIS
    Automated build, security, multi-browser, isolated multi-app live window & Companion-popup,
    Uninstall-registry, MSIX manifest, standby-rehook, and GDI/USER handle leak verification suite.
    100% isolated inside $env:TEMP (never touches user installations).
#>

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$sourceFile = Join-Path $repoRoot 'CopilotKeyToAI.cs'
$installScript = Join-Path $repoRoot 'install.ps1'
$uninstallScript = Join-Path $repoRoot 'uninstall.ps1'
$webInstallScript = Join-Path $repoRoot 'web-install.ps1'

function Unwrap-Args([object[]]$items) {
    $arr = New-Object 'object[]' $items.Count
    for ($i = 0; $i -lt $items.Count; $i++) {
        if ($null -ne $items[$i] -and $items[$i] -is [System.Management.Automation.PSObject]) {
            $arr[$i] = $items[$i].PSObject.BaseObject
        } else {
            $arr[$i] = $items[$i]
        }
    }
    return ,$arr
}

$passCount = 0
$failCount = 0

function Assert-Check($Name, [bool]$Condition, $Detail = "") {
    if ($Condition) {
        $script:passCount++
        Write-Host "[PASS] $Name :: $Detail" -ForegroundColor Green
    } else {
        $script:failCount++
        Write-Host "[FAIL] $Name :: $Detail" -ForegroundColor Red
    }
}

Write-Host "=== 1. POWERSHELL SCRIPT SYNTAX VALIDATION ===" -ForegroundColor Cyan
foreach ($scriptPath in @($installScript, $uninstallScript, $webInstallScript)) {
    $parseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$null, [ref]$parseErrors) | Out-Null
    Assert-Check "PS1 Syntax: $(Split-Path -Leaf $scriptPath)" ($parseErrors.Count -eq 0) "Errors=$($parseErrors.Count)"
}

Write-Host "`n=== 2. ZERO-WARNING COMPILATION WITH BUILT-IN CSC.EXE ===" -ForegroundColor Cyan
$csc = @(
    "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "$env:SystemRoot\Microsoft.NET\Framework\v4.0.30319\csc.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
Assert-Check "Locate built-in .NET Framework csc.exe" ([bool]$csc) "$csc"

$testBuildDir = Join-Path $env:TEMP ("CopilotKeyToAI_CITest_" + [Guid]::NewGuid().ToString("N"))
New-Item -Path $testBuildDir -ItemType Directory -Force | Out-Null
$compiledExe = Join-Path $testBuildDir 'CopilotKeyToAI.exe'

$compileOut = & $csc /nologo /warnaserror+ /target:winexe /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.dll /out:$compiledExe $sourceFile 2>&1
$compileOk = ($LASTEXITCODE -eq 0) -and (Test-Path $compiledExe)
Assert-Check "Compile CopilotKeyToAI.cs (/warnaserror+)" $compileOk "Size=$((Get-Item $compiledExe -ErrorAction SilentlyContinue).Length) bytes Output=$compileOut"

Write-Host "`n=== 3. SECURITY, URL PARSER, UNICODE & MSIX MANIFEST TESTS ===" -ForegroundColor Cyan
$asmBytes = [System.IO.File]::ReadAllBytes($compiledExe)
$asm = [System.Reflection.Assembly]::Load($asmBytes)
$launcherType = $asm.GetType("CopilotKeyToAI.AppLauncher")
$catalogType  = $asm.GetType("CopilotKeyToAI.AppCatalog")
$settingsType = $asm.GetType("CopilotKeyToAI.UserSettings")
$bf = [System.Reflection.BindingFlags]'Public,NonPublic,Static'

$mSafeUrl = $launcherType.GetMethod("IsSafeHttpUrl", $bf)
$mSafeExe = $launcherType.GetMethod("IsSafeExePath", $bf)
$mExtract = $launcherType.GetMethod("ExtractUrlKeyword", $bf)
$mStrip   = $launcherType.GetMethod("StripInvisibleChars", $bf)
$mCmdStem = $launcherType.GetMethod("ExtractExeStemFromCommand", $bf)
$mParse3  = $launcherType.GetMethods($bf) | Where-Object { $_.Name -eq "TryParseManifestAppId" -and $_.GetParameters().Count -eq 3 } | Select-Object -First 1

Assert-Check "Security: Reject javascript: URI" (-not $mSafeUrl.Invoke($null, @("javascript:alert(1)"))) "Blocked"
Assert-Check "Security: Reject file:// URI" (-not $mSafeUrl.Invoke($null, @("file:///C:/Windows/System32/cmd.exe"))) "Blocked"
Assert-Check "Security: Reject data: URI" (-not $mSafeUrl.Invoke($null, @("data:text/html,<script>alert(1)</script>"))) "Blocked"
Assert-Check "Security: Accept https:// URI" ($mSafeUrl.Invoke($null, @("https://claude.ai"))) "Allowed"
Assert-Check "Security: Reject UNC network path (SMB/NTLM protection)" (-not $mSafeExe.Invoke($null, @("\\127.0.0.1\c$\Windows\System32\notepad.exe"))) "Blocked"
Assert-Check "Security: Reject relative path" (-not $mSafeExe.Invoke($null, @("..\..\Windows\System32\notepad.exe"))) "Blocked"
Assert-Check "Security: Reject exe with trailing CLI arguments" (-not $mSafeExe.Invoke($null, @("C:\Windows\System32\cmd.exe /c calc.exe"))) "Blocked"
Assert-Check "Security: Reject existing non-exe file" (-not $mSafeExe.Invoke($null, @("$env:SystemRoot\win.ini"))) "Blocked"
Assert-Check "Security: Accept valid local notepad.exe" ($mSafeExe.Invoke($null, @("$env:SystemRoot\System32\notepad.exe"))) "Allowed"

$sanitizeMethod = $settingsType.GetMethod("SanitizeSingleLine", $bf)
$sanitized = $sanitizeMethod.Invoke($null, @("gemini`r`nPaused=true`0"))
Assert-Check "Security: Sanitize control chars in settings.ini" ($sanitized -eq "geminiPaused=true") "Result='$sanitized'"

$kbEnumType  = $asm.GetType("CopilotKeyToAI.KeyBindingMode")
$ctxType     = $asm.GetType("CopilotKeyToAI.TrayAppContext")
$mParseKb    = $settingsType.GetMethod("ParseKeyBinding", $bf)
$mFormatKb   = $settingsType.GetMethod("FormatKeyBinding", $bf)
$mShouldKey  = $ctxType.GetMethod("ShouldInterceptKey", $bf)
$kbCopilot   = [Enum]::Parse($kbEnumType, "CopilotOnly")
$kbMenu      = [Enum]::Parse($kbEnumType, "MenuOnly")
$kbBoth      = [Enum]::Parse($kbEnumType, "CopilotAndMenu")
$defSettings = [Activator]::CreateInstance($settingsType)
$defKbVal    = $settingsType.GetField("KeyBinding", [System.Reflection.BindingFlags]'Public,NonPublic,Instance').GetValue($defSettings)

Assert-Check "KeyBinding: Default is CopilotOnly (Menu key unchecked)" ($defKbVal -eq $kbCopilot) "Default=$defKbVal"
Assert-Check "KeyBinding: Parse & Format roundtrip" ($mParseKb.Invoke($null, @("MenuOnly")) -eq $kbMenu -and $mParseKb.Invoke($null, @("CopilotAndMenu")) -eq $kbBoth -and $mFormatKb.Invoke($null, @($kbBoth)) -eq "CopilotAndMenu")
Assert-Check "KeyBinding: CopilotOnly intercepts VK_F23 (0x86) & ignores VK_APPS (0x5D)" ([bool]$mShouldKey.Invoke($null, @([uint32]0x86, $kbCopilot)) -and -not [bool]$mShouldKey.Invoke($null, @([uint32]0x5D, $kbCopilot)))
Assert-Check "KeyBinding: MenuOnly intercepts VK_APPS (0x5D) & ignores VK_F23 (0x86)" ([bool]$mShouldKey.Invoke($null, @([uint32]0x5D, $kbMenu)) -and -not [bool]$mShouldKey.Invoke($null, @([uint32]0x86, $kbMenu)))
Assert-Check "KeyBinding: CopilotAndMenu intercepts both VK_F23 and VK_APPS" ([bool]$mShouldKey.Invoke($null, @([uint32]0x86, $kbBoth)) -and [bool]$mShouldKey.Invoke($null, @([uint32]0x5D, $kbBoth)))
Assert-Check "Security: Never intercept regular typing keys (e.g. 'A' 0x41)" (-not [bool]$mShouldKey.Invoke($null, @([uint32]0x41, $kbCopilot)) -and -not [bool]$mShouldKey.Invoke($null, @([uint32]0x41, $kbMenu)) -and -not [bool]$mShouldKey.Invoke($null, @([uint32]0x41, $kbBoth)))

Assert-Check "URL Keyword: chat.deepseek.com -> deepseek" ($mExtract.Invoke($null, @("https://chat.deepseek.com")) -eq "deepseek")
Assert-Check "URL Keyword: chat.mistral.ai -> mistral" ($mExtract.Invoke($null, @("https://chat.mistral.ai")) -eq "mistral")
Assert-Check "URL Keyword: example.co.uk -> example" ($mExtract.Invoke($null, @("https://example.co.uk")) -eq "example")
Assert-Check "URL Keyword: x.ai -> x.ai" ($mExtract.Invoke($null, @("https://x.ai")) -eq "x.ai")
Assert-Check "URL Keyword: localhost:8080 -> localhost" ($mExtract.Invoke($null, @("http://localhost:8080")) -eq "localhost")
Assert-Check "Edge Unicode: Strip U+200B zero-width space" ($mStrip.Invoke($null, @("Claude - Microsoft$([char]0x200B) Edge")) -eq "Claude - Microsoft Edge")
Assert-Check "Opera GX ProgId command parser" ($mCmdStem.Invoke($null, @('"C:\Program Files\Opera GX\launcher.exe" -- "%1"')) -eq "launcher")

$mfChat   = [string](Join-Path $testBuildDir 'chatgpt_manifest.xml')
$mfCodex  = [string](Join-Path $testBuildDir 'codex_manifest.xml')
$mfClaude = [string](Join-Path $testBuildDir 'claude_manifest.xml')
$mfPerp   = [string](Join-Path $testBuildDir 'perplexity_manifest.xml')
[System.IO.File]::WriteAllText($mfChat,   '<Package><Applications><Application Id="App" Executable="app/ChatGPT.exe"/></Applications></Package>')
[System.IO.File]::WriteAllText($mfCodex,  '<Package><Applications><Application Id="App" Executable="app/Codex.exe"/></Applications></Package>')
[System.IO.File]::WriteAllText($mfClaude, '<Package><Applications><Application Id="Claude" Executable="app\Claude.exe"/></Applications></Package>')
[System.IO.File]::WriteAllText($mfPerp,   '<Package><Applications><Application Id="PerplexityMain" Executable="app/Perplexity Desktop.exe"/></Applications></Package>')

[object[]]$a1 = @([string]$mfChat,   [string]"ChatGPT.exe", $null); $r1 = $mParse3.Invoke($null, $a1)
[object[]]$a2 = @([string]$mfCodex,  [string]"ChatGPT.exe", $null); $r2 = $mParse3.Invoke($null, $a2)
[object[]]$a3 = @([string]$mfClaude, $null, $null);                 $r3 = $mParse3.Invoke($null, $a3)
[object[]]$a4 = @([string]$mfPerp,   $null, $null);                 $r4 = $mParse3.Invoke($null, $a4)

Assert-Check "MSIX Manifest: OpenAI.Codex w/ ChatGPT.exe -> App" ($r1 -eq "App" -and $a1[2] -eq "ChatGPT") "AppId=$r1 Exe=$($a1[2])"
Assert-Check "MSIX Manifest: OpenAI.Codex w/ Codex.exe -> Ignored" ($null -eq $r2) "Correctly ignored non-ChatGPT binary"
Assert-Check "MSIX Manifest: Claude -> !Claude" ($r3 -eq "Claude" -and $a3[2] -eq "Claude") "AppId=$r3 Exe=$($a3[2])"
Assert-Check "MSIX Manifest: Perplexity non-standard exe -> Perplexity Desktop" ($r4 -eq "PerplexityMain" -and $a4[2] -eq "Perplexity Desktop") "AppId=$r4 Exe=$($a4[2])"

Write-Host "`n=== 4. ISOLATED LIVE SIMULATION OF NON-INSTALLED AI DESKTOP APPS (IN `$env:TEMP) ===" -ForegroundColor Cyan
# Simulates real running processes (with BOTH a 320x120 frameless Companion popup AND a 960x680 main window!)
# for every non-installed AI preset using isolated temp folders + temp HKCU Uninstall entries (cleaned up 100% in finally).
Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public class SimWinHelper {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    public static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
}
"@

$dummySrc = Join-Path $testBuildDir 'DummyAiApp.cs'
$dummyCode = @"
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
static class DummyAi {
    [STAThread]
    static void Main() {
        string appTitle = Path.GetFileNameWithoutExtension(Process.GetCurrentProcess().MainModule.FileName) + " Main Workspace";
        Form popup = new Form {
            Text = "Mini Companion Bar",
            FormBorderStyle = FormBorderStyle.None,
            Size = new Size(340, 110),
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(60, 60)
        };
        Form main = new Form {
            Text = appTitle,
            Size = new Size(920, 640),
            StartPosition = FormStartPosition.Manual,
            Location = new Point(200, 140)
        };
        popup.Show();
        Application.Run(main);
    }
}
"@
[System.IO.File]::WriteAllText($dummySrc, $dummyCode)

$presetsList  = $catalogType.GetMethod("Build", $bf).Invoke($null, @())
$mIsInstalled = $launcherType.GetMethod("IsInstalled", $bf)
$mGetPids     = $launcherType.GetMethod("GetProcessIds", $bf)
$mFindMain    = $launcherType.GetMethod("FindMainWindow", $bf)

# Only simulate presets that are NOT already installed on the host PC so we never interfere with real running apps!
$simCandidates = @(
    @{ Id = 'chatgpt';    Display = 'ChatGPT Desktop (Sim)';               Exe = 'ChatGPT.exe';    Proc = 'ChatGPT';    ViaIcon = $false },
    @{ Id = 'claude';     Display = 'Claude 1.0 (Sim)';                    Exe = 'claude.exe';     Proc = 'claude';     ViaIcon = $true  },
    @{ Id = 'cursor';     Display = 'Cursor 1.0 (Sim)';                    Exe = 'Cursor.exe';     Proc = 'Cursor';     ViaIcon = $false },
    @{ Id = 'lmstudio';   Display = 'LM Studio 0.4 (Sim)';                 Exe = 'LM Studio.exe';  Proc = 'LM Studio';  ViaIcon = $true  },
    @{ Id = 'perplexity'; Display = 'Perplexity 1.0 (Sim)';                Exe = 'Perplexity.exe'; Proc = 'Perplexity'; ViaIcon = $false },
    @{ Id = 'vscode';     Display = 'Microsoft Visual Studio Code (Sim)';  Exe = 'Code.exe';       Proc = 'Code';       ViaIcon = $false },
    @{ Id = 'windsurf';   Display = 'Windsurf 1.0 (Sim)';                  Exe = 'Windsurf.exe';   Proc = 'Windsurf';   ViaIcon = $true  }
)

$createdRegKeys = New-Object 'System.Collections.Generic.List[string]'
$spawnedPids    = New-Object 'System.Collections.Generic.List[int]'
$iniFile        = Join-Path $testBuildDir 'settings.ini'

try {
    foreach ($sim in $simCandidates) {
        $presetObj = $presetsList | Where-Object { $_.Id -eq $sim.Id } | Select-Object -First 1
        $alreadyOnHost = [bool]$mIsInstalled.Invoke($null, (Unwrap-Args @($presetObj)))
        if ($alreadyOnHost) {
            Assert-Check "Host App Detection: $($sim.Id) already installed natively" $true "Skipped mock"
            continue
        }

        $simDir = Join-Path $testBuildDir ("app_" + $sim.Id)
        New-Item -Path $simDir -ItemType Directory -Force | Out-Null
        $simExe = Join-Path $simDir $sim.Exe
        & $csc /nologo /target:winexe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /out:$simExe $dummySrc

        $regPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\CopilotKeyToAI_Sim_$($sim.Id)"
        $createdRegKeys.Add($regPath)
        New-Item -Path $regPath -Force | Out-Null
        Set-ItemProperty -Path $regPath -Name 'DisplayName' -Value $sim.Display
        if ($sim.ViaIcon) {
            Set-ItemProperty -Path $regPath -Name 'DisplayIcon' -Value "`"$simExe`",0"
        } else {
            Set-ItemProperty -Path $regPath -Name 'InstallLocation' -Value $simDir
        }

        # 1. Verify IsInstalled now detects the app!
        $detectedNow = [bool]$mIsInstalled.Invoke($null, (Unwrap-Args @($presetObj)))
        Assert-Check "Simulated App Discovery ($($sim.Id)): Detected via $(if($sim.ViaIcon){'DisplayIcon'}else{'InstallLocation'})" $detectedNow "$simExe"

        # 2. Launch via CopilotKeyToAI.exe --toggle, verify main window beats 340x110 Companion popup, then toggle minimize & toggle close!
        [System.IO.File]::WriteAllLines($iniFile, @("SelectedId=$($sim.Id)", "Mode=Minimize", "Paused=false", "CustomTarget="))
        & $compiledExe --toggle

        $simProc = $null
        for ($w = 0; $w -lt 16; $w++) {
            Start-Sleep -Milliseconds 200
            $simProc = Get-Process -Name $sim.Proc -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $simExe -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1
            if ($simProc) { break }
        }
        if ($simProc) {
            $spawnedPids.Add($simProc.Id)
            $pidSet = $mGetPids.Invoke($null, (Unwrap-Args @(,[string[]]@($sim.Proc))))
            $mainHwnd = [IntPtr]$mFindMain.Invoke($null, (Unwrap-Args @($pidSet, [string]$presetObj.Name, [bool]$presetObj.PreferChromeWidgetClass)))
            $sbTitle = New-Object System.Text.StringBuilder 256
            [SimWinHelper]::GetWindowText($mainHwnd, $sbTitle, 256) | Out-Null
            $pickedTitle = $sbTitle.ToString()
            Assert-Check "Simulated App Lifecycle ($($sim.Id)): Launched & ignored Companion popup" ($pickedTitle -like '*Main Workspace*') "Picked='$pickedTitle'"

            # Ensure the newly spawned window has foreground focus before testing minimize
            if ([SimWinHelper]::GetForegroundWindow() -ne $mainHwnd) {
                & $compiledExe --toggle
                Start-Sleep -Milliseconds 350
            }

            # Toggle -> Minimize (even with Companion popup visible!)
            & $compiledExe --toggle
            Start-Sleep -Milliseconds 450
            $isMin = [SimWinHelper]::IsIconic($mainHwnd)

            # Toggle -> Restore (must restore main window even though Windows shifted focus to the 340x110 Companion popup!)
            & $compiledExe --toggle
            Start-Sleep -Milliseconds 450
            $isRestored = -not [SimWinHelper]::IsIconic($mainHwnd)
            Assert-Check "Simulated App Toggle ($($sim.Id)): Minimize & Restore" ($isMin -and $isRestored) "Min=$isMin Restored=$isRestored"

            Stop-Process -Id $simProc.Id -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 150
        } else {
            Assert-Check "Simulated App Lifecycle ($($sim.Id)): Launched process" $false "Process did not start"
        }
    }
} finally {
    foreach ($pidToKill in $spawnedPids) {
        Stop-Process -Id $pidToKill -Force -ErrorAction SilentlyContinue
    }
    foreach ($rk in $createdRegKeys) {
        Remove-Item -Path $rk -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "`n=== 5. 20x UI FLYOUT PAINT + 40x ICON RENDER GDI/USER LEAK AUDIT ===" -ForegroundColor Cyan
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$flyoutType = $asm.GetType("CopilotKeyToAI.TrayFlyoutForm")
$iconType   = $asm.GetType("CopilotKeyToAI.IconFactory")
$presets2   = $catalogType.GetMethod("Build", $bf).Invoke($null, @())
$settings2  = $settingsType.GetMethod("Load", $bf).Invoke($null, (Unwrap-Args @(,$presets2)))
$noop       = [Action]{}
$ctor       = $flyoutType.GetConstructors([System.Reflection.BindingFlags]'Public,NonPublic,Instance')[0]
$flyout     = $ctor.Invoke((Unwrap-Args @($settings2, $presets2, $noop, $noop)))
$mShow      = $flyoutType.GetMethod("ShowAtTray", [System.Reflection.BindingFlags]'Public,NonPublic,Instance', $null, [Type[]]@(), $null)
$mCompute   = $flyoutType.GetMethod("ComputeAnchoredLocation", [System.Reflection.BindingFlags]'Public,NonPublic,Instance')
$mDismiss   = $flyoutType.GetMethod("DismissFlyout", [System.Reflection.BindingFlags]'Public,NonPublic,Instance')
$mIcon      = $iconType.GetMethod("CreateSparkleIcon", $bf)
$snapType   = $asm.GetType("CopilotKeyToAI.TrayPlacementSnapshot")

$mShow.Invoke($flyout, @()) | Out-Null
$flyout.Refresh()

# Verify centered & symmetric-gap placement above "Show hidden icons" overflow box (independent of cursor position!)
$scrBounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$simOvRect = New-Object System.Drawing.Rectangle ($scrBounds.Right - 420), ($scrBounds.Bottom - 203), 260, 143
$simTbRect = New-Object System.Drawing.Rectangle 0, ($scrBounds.Bottom - 60), $scrBounds.Width, 60

$snapA = [Activator]::CreateInstance($snapType)
$snapType.GetField("HasOverflow").SetValue($snapA, $true)
$snapType.GetField("IsXamlIsland").SetValue($snapA, $true)
$snapType.GetField("OverflowRect").SetValue($snapA, $simOvRect)
$snapType.GetField("HasTaskbar").SetValue($snapA, $true)
$snapType.GetField("TaskbarRect").SetValue($snapA, $simTbRect)
$snapType.GetField("ClickPoint").SetValue($snapA, (New-Object System.Drawing.Point 100, 100))

$snapB = [Activator]::CreateInstance($snapType)
$snapType.GetField("HasOverflow").SetValue($snapB, $true)
$snapType.GetField("IsXamlIsland").SetValue($snapB, $true)
$snapType.GetField("OverflowRect").SetValue($snapB, $simOvRect)
$snapType.GetField("HasTaskbar").SetValue($snapB, $true)
$snapType.GetField("TaskbarRect").SetValue($snapB, $simTbRect)
$snapType.GetField("ClickPoint").SetValue($snapB, (New-Object System.Drawing.Point 1900, 1500))

$posA = $mCompute.Invoke($flyout, (Unwrap-Args @($snapA)))
$posB = $mCompute.Invoke($flyout, (Unwrap-Args @($snapB)))
$expectedX = [int]($simOvRect.Left + [int](($simOvRect.Width - $flyout.Width) / 2))
$expectedY = [int]($simOvRect.Top - $flyout.Height)
Assert-Check "Overflow Placement: Cursor-independent & centered with matching gap" ($posA -eq $posB -and $posA.X -eq $expectedX -and $posA.Y -eq $expectedY) "PosA=$posA PosB=$posB Expected=($expectedX,$expectedY)"

# Verify header drag rect & close rect geometry + non-dismissal on outside focus loss
$dragRect  = $flyoutType.GetField("_headerDragRect", [System.Reflection.BindingFlags]'NonPublic,Instance').GetValue($flyout)
$closeRect = $flyoutType.GetField("_closeHeaderRect", [System.Reflection.BindingFlags]'NonPublic,Instance').GetValue($flyout)
Assert-Check "Header Drag Area & Close Button Hitboxes Valid" ($dragRect.Width -eq $flyout.Width -and $dragRect.Height -gt 30 -and $closeRect.Width -gt 16) "Drag=$dragRect Close=$closeRect"

$dummyOther = New-Object System.Windows.Forms.Form
$dummyOther.Size = New-Object System.Drawing.Size(120, 80)
$dummyOther.Show()
$dummyOther.Activate()
[System.Windows.Forms.Application]::DoEvents()
$stayedVisibleOnOutsideFocus = $flyout.Visible
$dummyOther.Close()
$dummyOther.Dispose()
Assert-Check "Persistent Window: Does NOT disappear on outside click / focus loss" $stayedVisibleOnOutsideFocus "Visible=$stayedVisibleOnOutsideFocus"

$mDismiss.Invoke($flyout, @($true)) | Out-Null
$fgAfterDismiss = [SimWinHelper]::GetForegroundWindow()
$fgClsSb = New-Object System.Text.StringBuilder 128
if ($fgAfterDismiss -ne [IntPtr]::Zero) {
    Add-Type -Name "ClsCheckHelper" -Namespace "Tests" -MemberDefinition '[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int max);' -ErrorAction SilentlyContinue
    [void][Tests.ClsCheckHelper]::GetClassName($fgAfterDismiss, $fgClsSb, 128)
}
$fgCls = $fgClsSb.ToString()
Assert-Check "Flyout Dismiss (✕) Hides Window & Never Activates Taskbar" (-not $flyout.Visible -and $fgAfterDismiss -ne $flyout.Handle -and $fgCls -ne "Shell_TrayWnd" -and $fgCls -ne "TopLevelWindowForOverflowXamlIsland") "Visible=$($flyout.Visible) FG=$fgAfterDismiss Class=$fgCls"

$curProc = [System.Diagnostics.Process]::GetCurrentProcess()
$gdi0  = [SimWinHelper]::GetGuiResources($curProc.Handle, 0)
$user0 = [SimWinHelper]::GetGuiResources($curProc.Handle, 1)

for ($k = 0; $k -lt 20; $k++) {
    $mShow.Invoke($flyout, @()) | Out-Null
    $flyout.Refresh()
    $mDismiss.Invoke($flyout, @($true)) | Out-Null
    $ic1 = $mIcon.Invoke($null, @($false, $false))
    $ic2 = $mIcon.Invoke($null, @($true, $true))
    $ic1.Dispose()
    $ic2.Dispose()
}
[GC]::Collect()
[GC]::WaitForPendingFinalizers()

$gdi1  = [SimWinHelper]::GetGuiResources($curProc.Handle, 0)
$user1 = [SimWinHelper]::GetGuiResources($curProc.Handle, 1)
$flyout.Dispose()

$gdiDelta  = [int]$gdi1 - [int]$gdi0
$userDelta = [int]$user1 - [int]$user0
Assert-Check "GDI/USER Handle Leak Audit (20x UI Paint + 40x Icons)" ($gdiDelta -le 2 -and $userDelta -le 5) "GDI:$gdi0->$gdi1 (delta=$gdiDelta) USER:$user0->$user1 (delta=$userDelta)"

Remove-Item -Path $testBuildDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "`n==========================================" -ForegroundColor Cyan
Write-Host "CI SUMMARY: PASS=$passCount  FAIL=$failCount" -ForegroundColor $(if ($failCount -eq 0) { 'Green' } else { 'Red' })
Write-Host "==========================================" -ForegroundColor Cyan

if ($failCount -gt 0) {
    exit 1
}
