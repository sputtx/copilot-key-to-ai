# Copilot Key to AI (Windows 10/11 System Tray Switcher)

[![Release](https://img.shields.io/github/v/release/sputtx/copilot-key-to-ai?color=0078D6&label=release)](https://github.com/sputtx/copilot-key-to-ai/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6?logo=windows11&logoColor=white)](https://github.com/sputtx/copilot-key-to-ai)
[![Dependencies](https://img.shields.io/badge/dependencies-none-brightgreen)](https://github.com/sputtx/copilot-key-to-ai)
[![Tests](https://img.shields.io/badge/tests-58%20passing-brightgreen)](tests/ci_tests.ps1)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

An ultra-lightweight, zero-dependency **Windows 10 & 11 system tray app** that remaps your keyboard's physical **Copilot key** — or classic **Menu key** (usually right next to `Alt Gr` / `Right Alt` on desktops and pre-2024 laptops) — to toggle your favorite AI assistant, desktop app, web AI, or any custom `.exe` / URL.

<p align="center">
  <img src="assets/preview.png" width="300" alt="Copilot Key to AI — Windows 11 system tray menu" />
</p>

---

## Highlights

- **Foolproof Windows 11 Tray Panel:** Opens centered cleanly above the *"Show hidden icons"* (`^`) tray popup with rounded corners, automatic Dark/Light theme matching, crisp Per-Monitor High-DPI rendering, a draggable header bar, and auto-hide taskbar friendly closing (`✕`).
- **Smart Auto-Detection:**
  - **`Installed apps`** — Automatically lists only the AI desktop apps actually installed on your PC (supports Microsoft Store / MSIX packages, standard `.exe` installers, custom drives like `D:\`, and Scoop).
  - **`Open in browser`** — Any web-capable AI you haven't installed locally works immediately in your default browser — with smart window toggling (focuses or minimizes your active AI browser window instead of spamming duplicate tabs, and **never alters your window size or maximized/snapped state**).
  - **`Custom App (.exe) / URL…`** — Bind the Copilot key to *any* local `.exe` application or `https://` web tool (e.g., DeepSeek, Mistral Le Chat, Open WebUI, local tools).
- **Works on Both Copilot Laptops & Standard Keyboards (`Key to remap`):**
  - **`Copilot key`** *(default)* — Remaps the dedicated Copilot key (`LWin + LShift + F23`) on modern Windows 11 PCs.
  - **`Menu key`** — Remaps the classic Context Menu / Application key (`VK_APPS`, right next to `Alt Gr` on desktop/mechanical keyboards and older laptops) while leaving any Copilot key untouched.
  - **`Copilot + Menu key`** — Activates both keys simultaneously (ideal when docking a Copilot laptop to an external desktop keyboard).
- **True Toggle Behavior:**
  - **1st press** (closed, in tray, minimized, or behind other windows) → Opens/restores and brings the AI window cleanly into focus.
  - **2nd press** (already focused) → Either **Closes cleanly to the system tray** (eliminates periodic orange taskbar flashing in Electron apps like Gemini/Claude) or **Minimizes** safely (default for code editors like Antigravity, Cursor, Windsurf, VS Code).
- **Tiny, Fast & Non-Intrusive:**
  - Single C# source file compiled locally on your machine using Windows' built-in `.NET Framework` compiler (`csc.exe`) into a **~60 KB** native binary.
  - **0% CPU when idle** (event-driven, zero polling timers), zero external dependencies (no AutoHotkey, no PowerToys, no extra runtime downloads), and **no Administrator privileges required**.
  - Self-heals its keyboard hook automatically when waking from laptop Sleep / Modern Standby.

---

## Supported Out of the Box

| AI Assistant / Tool | Desktop App Auto-Detection | Browser Toggle Fallback |
| :--- | :--- | :--- |
| **Antigravity** | Yes (User, System, Uninstall registry) | — |
| **ChatGPT** | Yes (Microsoft Store / MSIX `AppxManifest` auto-discovery) | `chatgpt.com` |
| **Claude** | Yes (Microsoft Store / MSIX & Squirrel `.exe`) | `claude.ai` |
| **Cursor** | Yes (User, System, Scoop, Uninstall registry) | — |
| **Gemini** | Yes (`%LOCALAPPDATA%\Google\Gemini`) | `gemini.google.com` |
| **Grok** | — | `grok.com` |
| **LM Studio** | Yes (User, System, Scoop, Uninstall registry) | — |
| **Perplexity** | Yes (Microsoft Store / MSIX & standalone `.exe`) | `perplexity.ai` |
| **VS Code** | Yes (User, System, Scoop, Uninstall registry) | — |
| **Windsurf** | Yes (User, System, Scoop, Uninstall registry) | — |
| **Any Custom App / URL** | Any local `.exe` via file picker | Any `https://` or `http://` URL |

**Compatible Browsers:** Chrome, Edge (including Windows 11 `UserChoiceLatest` & zero-width-space title handling), Firefox, Brave, Opera / Opera GX, Vivaldi, Arc, Zen, DuckDuckGo, Waterfox, Floorp, LibreWolf, Thorium, Comet, plus installed Chrome/Edge PWAs.

---

## Quick Install

### Option 1: One-Line PowerShell Install (Fastest)
Open **PowerShell** (or Windows Terminal) and paste:
```powershell
irm https://raw.githubusercontent.com/sputtx/copilot-key-to-ai/main/web-install.ps1 | iex
```

### Option 2: Download ZIP (No Git or Terminal Needed)
1. Download **`CopilotKeyToAI-v1.1.0.zip`** from [**Releases**](https://github.com/sputtx/copilot-key-to-ai/releases/latest) (or click **Code → Download ZIP**) and extract the folder.
2. Double-click **`Install.cmd`**.

### Option 3: Git Clone
```powershell
git clone https://github.com/sputtx/copilot-key-to-ai.git
cd copilot-key-to-ai
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Once installed:
- Press your **Copilot key** right away to toggle your AI app (or open the tray menu to enable the **Menu key** on standard keyboards)!
- Click the sparkle icon (`✦`) inside the **`^`** system tray overflow menu anytime to switch AI apps, pick *Copilot key* / *Menu key* / *Copilot + Menu key*, change *Close to tray* vs *Minimize*, toggle *Start with Windows*, *Pause*, or *Exit*.

---

## Uninstall

Double-click **`Uninstall.cmd`** (also saved inside `%LOCALAPPDATA%\Programs\CopilotKeyToAI\Uninstall.cmd`), or run:
```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\CopilotKeyToAI\uninstall.ps1"
```
This stops the background tray process, removes the per-user autostart entry, and deletes `%LOCALAPPDATA%\Programs\CopilotKeyToAI`.

---

## Security & Privacy

- **Strict key inspection:** The Win32 low-level keyboard hook (`WH_KEYBOARD_LL`) inspects **only** `VK_F23` (`0x86`, the Copilot key) and/or `VK_APPS` (`0x5D`, the Menu key, only when explicitly selected in *Key to remap*). Every other keystroke passes straight to Windows untouched.
- **Zero logging, zero network access:** Nothing is logged, stored, or transmitted over the network.
- **Hardened target validation:** Custom URLs strictly allow only `https://` and `http://` schemes (rejecting `javascript:`, `file://`, etc.). Custom executables strictly require an existing local drive `.exe` path (rejecting UNC/SMB network paths `\\...` and shell arguments) and launch with `UseShellExecute = false`. XML manifest parsing disables external entity resolution (`XmlResolver = null`).
- **100% auditable:** You compile the readable C# source locally on your PC — no precompiled unsigned binaries or SmartScreen warnings.

---

## FAQ & Troubleshooting

- **Target app is running as Administrator:**  
  Because `CopilotKeyToAI` intentionally runs with standard user privileges (least privilege), Windows User Interface Privilege Isolation (UIPI) blocks non-elevated apps from minimizing or intercepting shortcuts while an elevated (*Run as Administrator*) window has focus. Run your editor as a standard user, or launch `CopilotKeyToAI.exe` elevated if you regularly work inside elevated IDE windows.
- **Using without a Copilot or Menu key (Stream Deck / mouse macro / custom shortcut):**  
  Invoke `CopilotKeyToAI.exe --toggle` from any macro tool or shortcut to trigger the exact same toggle action on demand.

---

## Single-App Minimal Editions

Prefer an invisible, zero-UI single-app background listener (~9 KB) dedicated to just one assistant?

| Target App | Repository |
| :--- | :--- |
| **Google Gemini** | [copilot-key-to-gemini](https://github.com/sputtx/copilot-key-to-gemini) |
| **Google Antigravity** | [copilot-key-to-antigravity](https://github.com/sputtx/copilot-key-to-antigravity) |
| **Anthropic Claude** | [copilot-key-to-claude](https://github.com/sputtx/copilot-key-to-claude) |
| **OpenAI ChatGPT** | [copilot-key-to-chatgpt](https://github.com/sputtx/copilot-key-to-chatgpt) |

*(Tip: Run only one Copilot-key utility at a time.)*

---

## License

[MIT](LICENSE) — free to use, modify, and share.
