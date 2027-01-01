// CopilotKeyToAI — Ultra-lightweight Windows 10/11 system tray app that remaps the Copilot key
// (LWin + LShift + F23) and/or Menu key (VK_APPS) to toggle your favorite AI desktop app, web AI, or custom .exe / URL.
// Zero external dependencies — compiles natively with Windows' built-in .NET Framework csc.exe.
// Security: Strictly inspects only VK_F23 and/or VK_APPS. Never logs keys, zero network requests, no admin needed.
// License: MIT

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

namespace CopilotKeyToAI
{
    internal enum SecondPressMode
    {
        CloseToTray,
        Minimize
    }

    internal enum KeyBindingMode
    {
        CopilotOnly,
        MenuOnly,
        CopilotAndMenu
    }

    internal sealed class AppPreset
    {
        public string Id;
        public string Name;
        public string[] ProcessNames;
        public string[] ExeCandidates;
        public string[] UninstallDisplayPrefixes;
        public string[] MsixPatterns;
        public string MsixExpectedExe;
        public string MsixAppId;
        public string FallbackAumid;
        public string WebUrl;
        public SecondPressMode DefaultMode;
        public bool PreferChromeWidgetClass;
    }

    internal sealed class UserSettings
    {
        public string SelectedId = "gemini";
        public SecondPressMode Mode = SecondPressMode.CloseToTray;
        public KeyBindingMode KeyBinding = KeyBindingMode.CopilotOnly;
        public bool Paused = false;
        public string CustomTarget = ""; // Validated .exe file path or https:// URL

        internal static KeyBindingMode ParseKeyBinding(string val)
        {
            if (string.Equals(val, "MenuOnly", StringComparison.OrdinalIgnoreCase))
            {
                return KeyBindingMode.MenuOnly;
            }
            if (string.Equals(val, "CopilotAndMenu", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(val, "Both", StringComparison.OrdinalIgnoreCase))
            {
                return KeyBindingMode.CopilotAndMenu;
            }
            return KeyBindingMode.CopilotOnly;
        }

        internal static string FormatKeyBinding(KeyBindingMode mode)
        {
            if (mode == KeyBindingMode.MenuOnly) return "MenuOnly";
            if (mode == KeyBindingMode.CopilotAndMenu) return "CopilotAndMenu";
            return "CopilotOnly";
        }

        private static string SettingsPath
        {
            get
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                return Path.Combine(dir, "settings.ini");
            }
        }

        public static UserSettings Load(List<AppPreset> presets)
        {
            UserSettings s = new UserSettings();
            string path = SettingsPath;
            if (File.Exists(path))
            {
                try
                {
                    string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                    foreach (string raw in lines)
                    {
                        int idx = raw.IndexOf('=');
                        if (idx <= 0) continue;
                        string key = raw.Substring(0, idx).Trim();
                        string val = raw.Substring(idx + 1).Trim();
                        if (string.Equals(key, "SelectedId", StringComparison.OrdinalIgnoreCase))
                        {
                            s.SelectedId = val;
                        }
                        else if (string.Equals(key, "Mode", StringComparison.OrdinalIgnoreCase))
                        {
                            s.Mode = string.Equals(val, "Minimize", StringComparison.OrdinalIgnoreCase)
                                ? SecondPressMode.Minimize
                                : SecondPressMode.CloseToTray;
                        }
                        else if (string.Equals(key, "KeyBinding", StringComparison.OrdinalIgnoreCase))
                        {
                            s.KeyBinding = ParseKeyBinding(val);
                        }
                        else if (string.Equals(key, "Paused", StringComparison.OrdinalIgnoreCase))
                        {
                            s.Paused = string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);
                        }
                        else if (string.Equals(key, "CustomTarget", StringComparison.OrdinalIgnoreCase))
                        {
                            s.CustomTarget = val;
                        }
                    }
                    return s;
                }
                catch
                {
                    // Fall back to safe auto-detected defaults on corrupted file
                }
            }

            // First-run smart default: prefer Gemini if installed, else first installed AI app, else ChatGPT (browser)
            AppPreset preferred = null;
            foreach (AppPreset p in presets)
            {
                if (p.Id == "gemini" && AppLauncher.IsInstalled(p))
                {
                    preferred = p;
                    break;
                }
            }
            if (preferred == null)
            {
                foreach (AppPreset p in presets)
                {
                    if (AppLauncher.IsInstalled(p))
                    {
                        preferred = p;
                        break;
                    }
                }
            }
            if (preferred == null)
            {
                preferred = presets.Find(delegate(AppPreset p) { return p.Id == "chatgpt"; });
            }
            if (preferred != null)
            {
                s.SelectedId = preferred.Id;
                s.Mode = preferred.DefaultMode;
            }
            s.Save();
            return s;
        }

        private static string SanitizeSingleLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r", "").Replace("\n", "").Replace("\0", "").Trim();
        }

        public void Save()
        {
            try
            {
                string[] lines = new[]
                {
                    "SelectedId=" + SanitizeSingleLine(SelectedId ?? "gemini"),
                    "Mode=" + (Mode == SecondPressMode.Minimize ? "Minimize" : "CloseToTray"),
                    "KeyBinding=" + FormatKeyBinding(KeyBinding),
                    "Paused=" + (Paused ? "true" : "false"),
                    "CustomTarget=" + SanitizeSingleLine(CustomTarget ?? "")
                };
                File.WriteAllLines(SettingsPath, lines, Encoding.UTF8);
            }
            catch { }
        }
    }

    internal static class AutostartHelper
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "CopilotKeyToAI";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(ValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enabled)
                    {
                        key.SetValue(ValueName, "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(ValueName, false);
                    }
                }
            }
            catch { }
        }
    }

    internal static class ThemeHelper
    {
        public static bool IsLightAppsTheme()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v is int) return ((int)v) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool IsLightTaskbarTheme()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("SystemUsesLightTheme");
                        if (v is int) return ((int)v) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public static Color GetAccentColor(bool isLight)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("ColorizationColor");
                        if (v is int)
                        {
                            int argb = (int)v;
                            Color c = Color.FromArgb(255, (argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF);
                            // Ensure sufficient contrast on dark backgrounds
                            if (!isLight && (c.R * 0.299 + c.G * 0.587 + c.B * 0.114) < 95)
                            {
                                return Color.FromArgb(96, 165, 250);
                            }
                            return c;
                        }
                    }
                }
            }
            catch { }
            return isLight ? Color.FromArgb(0, 103, 192) : Color.FromArgb(96, 165, 250);
        }
    }

    internal static class AppCatalog
    {
        public static List<AppPreset> Build()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string scoopApps = Path.Combine(userProfile, @"scoop\apps");

            List<AppPreset> list = new List<AppPreset>();

            list.Add(new AppPreset
            {
                Id = "antigravity",
                Name = "Antigravity",
                ProcessNames = new[] { "Antigravity" },
                ExeCandidates = new[]
                {
                    Path.Combine(local, @"Programs\antigravity\Antigravity.exe"),
                    Path.Combine(pf, @"Antigravity\Antigravity.exe"),
                    Path.Combine(local, @"Programs\Google\Antigravity\Antigravity.exe")
                },
                UninstallDisplayPrefixes = new[] { "Antigravity", "Google Antigravity" },
                DefaultMode = SecondPressMode.Minimize,
                PreferChromeWidgetClass = true
            });

            list.Add(new AppPreset
            {
                Id = "chatgpt",
                Name = "ChatGPT",
                ProcessNames = new[] { "ChatGPT" },
                ExeCandidates = new[] { Path.Combine(local, @"Microsoft\WindowsApps\ChatGPT.exe") },
                UninstallDisplayPrefixes = new[] { "ChatGPT" },
                // OpenAI distributes ChatGPT Desktop in Microsoft Store under OpenAI.ChatGPT-Desktop_* or OpenAI.Codex_* (Executable = app/ChatGPT.exe)
                MsixPatterns = new[] { "OpenAI.ChatGPT-Desktop_*", "OpenAI.ChatGPT_*", "OpenAI.Codex_*" },
                MsixExpectedExe = "ChatGPT.exe",
                MsixAppId = "App",
                FallbackAumid = "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0!App",
                WebUrl = "https://chatgpt.com",
                DefaultMode = SecondPressMode.Minimize
            });

            list.Add(new AppPreset
            {
                Id = "claude",
                Name = "Claude",
                ProcessNames = new[] { "Claude" },
                ExeCandidates = new[]
                {
                    Path.Combine(local, @"AnthropicClaude\claude.exe"),
                    Path.Combine(pf, @"Claude\Claude.exe"),
                    Path.Combine(local, @"Programs\Claude\Claude.exe"),
                    Path.Combine(scoopApps, @"claude\current\claude.exe")
                },
                UninstallDisplayPrefixes = new[] { "Claude" },
                MsixPatterns = new[] { "Claude_*" },
                MsixAppId = "Claude",
                FallbackAumid = "Claude_pzs8sxrjxfjjc!Claude",
                WebUrl = "https://claude.ai",
                DefaultMode = SecondPressMode.CloseToTray,
                PreferChromeWidgetClass = true
            });

            list.Add(new AppPreset
            {
                Id = "cursor",
                Name = "Cursor",
                ProcessNames = new[] { "Cursor" },
                ExeCandidates = new[]
                {
                    Path.Combine(local, @"Programs\cursor\Cursor.exe"),
                    Path.Combine(pf, @"cursor\Cursor.exe"),
                    Path.Combine(scoopApps, @"cursor\current\Cursor.exe")
                },
                UninstallDisplayPrefixes = new[] { "Cursor" },
                DefaultMode = SecondPressMode.Minimize,
                PreferChromeWidgetClass = true
            });

            list.Add(new AppPreset
            {
                Id = "gemini",
                Name = "Gemini",
                ProcessNames = new[] { "Gemini" },
                ExeCandidates = new[] { Path.Combine(local, @"Google\Gemini\Gemini.exe") },
                UninstallDisplayPrefixes = new[] { "Gemini", "Google Gemini" },
                WebUrl = "https://gemini.google.com/app",
                DefaultMode = SecondPressMode.CloseToTray,
                PreferChromeWidgetClass = true
            });

            list.Add(new AppPreset
            {
                Id = "grok",
                Name = "Grok",
                ProcessNames = new string[0],
                ExeCandidates = new string[0],
                WebUrl = "https://grok.com",
                DefaultMode = SecondPressMode.Minimize
            });

            list.Add(new AppPreset
            {
                Id = "lmstudio",
                Name = "LM Studio",
                ProcessNames = new[] { "LM Studio" },
                ExeCandidates = new[]
                {
                    Path.Combine(local, @"Programs\LM Studio\LM Studio.exe"),
                    Path.Combine(local, @"LM-Studio\LM Studio.exe"),
                    Path.Combine(pf, @"LM Studio\LM Studio.exe"),
                    Path.Combine(scoopApps, @"lm-studio\current\LM Studio.exe")
                },
                UninstallDisplayPrefixes = new[] { "LM Studio" },
                DefaultMode = SecondPressMode.Minimize,
                PreferChromeWidgetClass = true
            });

            list.Add(new AppPreset
            {
                Id = "perplexity",
                Name = "Perplexity",
                ProcessNames = new[] { "Perplexity", "Perplexity Desktop" },
                ExeCandidates = new[]
                {
                    Path.Combine(local, @"Programs\Perplexity\Perplexity.exe"),
                    Path.Combine(local, @"Perplexity\Perplexity.exe"),
                    Path.Combine(pf, @"Perplexity\Perplexity.exe")
                },
                UninstallDisplayPrefixes = new[] { "Perplexity" },
                MsixPatterns = new[] { "PerplexityAI.Perplexity*", "Perplexity.PerplexityAI*", "*Perplexity*" },
                MsixAppId = "App",
                WebUrl = "https://www.perplexity.ai",
                DefaultMode = SecondPressMode.Minimize
            });

            list.Add(new AppPreset
            {
                Id = "vscode",
                Name = "VS Code",
                ProcessNames = new[] { "Code" },
                ExeCandidates = new[]
                {
                    Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"),
                    Path.Combine(pf, @"Microsoft VS Code\Code.exe"),
                    Path.Combine(pf86, @"Microsoft VS Code\Code.exe"),
                    Path.Combine(scoopApps, @"vscode\current\Code.exe")
                },
                UninstallDisplayPrefixes = new[] { "Microsoft Visual Studio Code" },
                DefaultMode = SecondPressMode.Minimize,
                PreferChromeWidgetClass = true
            });

            list.Add(new AppPreset
            {
                Id = "windsurf",
                Name = "Windsurf",
                ProcessNames = new[] { "Windsurf" },
                ExeCandidates = new[]
                {
                    Path.Combine(local, @"Programs\Windsurf\Windsurf.exe"),
                    Path.Combine(pf, @"Windsurf\Windsurf.exe"),
                    Path.Combine(scoopApps, @"windsurf\current\Windsurf.exe")
                },
                UninstallDisplayPrefixes = new[] { "Windsurf" },
                DefaultMode = SecondPressMode.Minimize,
                PreferChromeWidgetClass = true
            });

            list.Sort(delegate(AppPreset a, AppPreset b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }
    }

    internal static class AppLauncher
    {
        private const uint WM_CLOSE = 0x0010;
        private const int SW_SHOWMAXIMIZED = 3;
        private const int SW_MINIMIZE = 6;
        private const int SW_RESTORE = 9;
        private const uint WPF_RESTORETOMAXIMIZED = 0x0002;
        private const uint GA_ROOTOWNER = 3;
        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int WS_MAXIMIZEBOX = 0x00010000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private static readonly string[] BrowserProcessNames = new[]
        {
            "chrome", "msedge", "brave", "firefox", "opera", "vivaldi", "Arc",
            "DuckDuckGo", "zen", "waterfox", "floorp", "librewolf", "thorium", "comet"
        };

        private static IntPtr _lastWebHwnd = IntPtr.Zero;
        private static string _lastWebPresetId = "";
        private static int _lastWebOpenTick = 0;

        public static bool IsWebTarget(UserSettings settings, List<AppPreset> presets)
        {
            if (settings == null) return false;
            if (settings.SelectedId == "custom")
            {
                return IsSafeHttpUrl(settings.CustomTarget);
            }
            AppPreset preset = presets.Find(delegate(AppPreset p) { return p.Id == settings.SelectedId; });
            return preset != null && !IsInstalled(preset) && IsSafeHttpUrl(preset.WebUrl);
        }

        public static bool IsSafeHttpUrl(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            Uri uri;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri)) return false;
            return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSafeExePath(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value.Trim().Trim('"');
            // Reject UNC / network paths (\\server\share) to prevent SMB/NTLM outbound probes or hangs
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                return false;
            }
            if (trimmed.Length < 4 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/'))
            {
                return false;
            }
            return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed);
        }

        public static bool IsInstalled(AppPreset preset)
        {
            if (preset == null) return false;
            if (ResolveExecutable(preset) != null) return true;
            if (ResolveMsixAumid(preset) != null) return true;
            return false;
        }

        private static string ResolveExecutable(AppPreset preset)
        {
            if (preset.ExeCandidates != null)
            {
                foreach (string path in preset.ExeCandidates)
                {
                    if (!string.IsNullOrEmpty(path) && IsSafeExePath(path))
                    {
                        return path;
                    }
                }
            }

            // Special Squirrel app-* lookup for Claude
            if (preset.Id == "claude")
            {
                string squirrelDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AnthropicClaude"
                );
                if (Directory.Exists(squirrelDir))
                {
                    try
                    {
                        string[] appDirs = Directory.GetDirectories(squirrelDir, "app-*");
                        Array.Sort(appDirs, StringComparer.OrdinalIgnoreCase);
                        for (int i = appDirs.Length - 1; i >= 0; i--)
                        {
                            string candidate = Path.Combine(appDirs[i], "claude.exe");
                            if (IsSafeExePath(candidate)) return candidate;
                        }
                    }
                    catch { }
                }
            }

            // Fallback: check Windows App Paths registry for custom-drive installs (e.g. D:\Programs\...)
            List<string> expectedExeNames = new List<string>();
            if (preset.ExeCandidates != null)
            {
                foreach (string candidate in preset.ExeCandidates)
                {
                    if (string.IsNullOrEmpty(candidate)) continue;
                    string exeName = Path.GetFileName(candidate);
                    if (!string.IsNullOrEmpty(exeName) && !expectedExeNames.Contains(exeName))
                    {
                        expectedExeNames.Add(exeName);
                    }
                    string fromReg = ResolveFromAppPaths(exeName);
                    if (fromReg != null) return fromReg;
                }
            }

            // Tier 3 Fallback: check Windows Uninstall registry (InstallLocation & DisplayIcon) for non-default drives (D:\, E:\, custom folders)
            if (preset.UninstallDisplayPrefixes != null && preset.UninstallDisplayPrefixes.Length > 0 && expectedExeNames.Count > 0)
            {
                string fromUninstall = ResolveFromUninstallRegistry(preset.UninstallDisplayPrefixes, expectedExeNames);
                if (fromUninstall != null) return fromUninstall;
            }

            return null;
        }

        private static string ResolveFromUninstallRegistry(string[] displayPrefixes, List<string> expectedExeNames)
        {
            string[] uninstallPaths = new[]
            {
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                @"Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            RegistryKey[] roots = new[] { Registry.CurrentUser, Registry.LocalMachine };

            foreach (RegistryKey root in roots)
            {
                foreach (string subPath in uninstallPaths)
                {
                    if (root == Registry.CurrentUser && subPath.IndexOf("Wow6432Node", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    try
                    {
                        using (RegistryKey uninstallKey = root.OpenSubKey(subPath, false))
                        {
                            if (uninstallKey == null) continue;
                            foreach (string subName in uninstallKey.GetSubKeyNames())
                            {
                                using (RegistryKey appKey = uninstallKey.OpenSubKey(subName, false))
                                {
                                    if (appKey == null) continue;
                                    string displayName = appKey.GetValue("DisplayName") as string;
                                    if (string.IsNullOrEmpty(displayName)) continue;

                                    bool matchedPrefix = false;
                                    foreach (string pref in displayPrefixes)
                                    {
                                        if (displayName.StartsWith(pref, StringComparison.OrdinalIgnoreCase))
                                        {
                                            matchedPrefix = true;
                                            break;
                                        }
                                    }
                                    if (!matchedPrefix) continue;

                                    // 1. Check InstallLocation
                                    string installLoc = appKey.GetValue("InstallLocation") as string;
                                    if (!string.IsNullOrEmpty(installLoc))
                                    {
                                        string cleanDir = installLoc.Trim().Trim('"');
                                        foreach (string exeName in expectedExeNames)
                                        {
                                            string direct = Path.Combine(cleanDir, exeName);
                                            if (IsSafeExePath(direct)) return direct;
                                        }
                                    }

                                    // 2. Check DisplayIcon (many Inno/NSIS/Electron installers store "D:\Apps\Cursor\Cursor.exe,0" here)
                                    string displayIcon = appKey.GetValue("DisplayIcon") as string;
                                    if (!string.IsNullOrEmpty(displayIcon))
                                    {
                                        string iconPath = displayIcon.Trim();
                                        int commaIdx = iconPath.LastIndexOf(',');
                                        if (commaIdx > 0) iconPath = iconPath.Substring(0, commaIdx);
                                        iconPath = iconPath.Trim().Trim('"');
                                        string iconFile = Path.GetFileName(iconPath);
                                        foreach (string exeName in expectedExeNames)
                                        {
                                            if (string.Equals(iconFile, exeName, StringComparison.OrdinalIgnoreCase) && IsSafeExePath(iconPath))
                                            {
                                                return iconPath;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            return null;
        }

        private static string ResolveFromAppPaths(string exeFileName)
        {
            if (string.IsNullOrEmpty(exeFileName)) return null;
            string subKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exeFileName;
            RegistryKey[] roots = new[] { Registry.CurrentUser, Registry.LocalMachine };
            foreach (RegistryKey root in roots)
            {
                try
                {
                    using (RegistryKey k = root.OpenSubKey(subKey, false))
                    {
                        if (k != null)
                        {
                            string val = k.GetValue(null) as string;
                            if (!string.IsNullOrEmpty(val))
                            {
                                string cleaned = val.Trim().Trim('"');
                                if (IsSafeExePath(cleaned)) return cleaned;
                            }
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        private static bool WildcardMatch(string text, string pattern)
        {
            string regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(text, regex, RegexOptions.IgnoreCase);
        }

        private static string ResolveMsixAumid(AppPreset preset)
        {
            if (preset.MsixPatterns == null || preset.MsixPatterns.Length == 0) return null;

            // 1. Authoritative lookup from Windows AppModel Repository + AppxManifest.xml (exact <Application Id> & <Executable>)
            try
            {
                using (RegistryKey repo = Registry.CurrentUser.OpenSubKey(
                    @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages", false))
                {
                    if (repo != null)
                    {
                        string[] pkgNames = repo.GetSubKeyNames();
                        foreach (string pattern in preset.MsixPatterns)
                        {
                            foreach (string pkgFull in pkgNames)
                            {
                                if (!WildcardMatch(pkgFull, pattern)) continue;

                                string[] parts = pkgFull.Split('_');
                                if (parts.Length < 2) continue;
                                string pfn = parts[0] + "_" + parts[parts.Length - 1];

                                using (RegistryKey pkgKey = repo.OpenSubKey(pkgFull, false))
                                {
                                    if (pkgKey == null) continue;
                                    string rootFolder = pkgKey.GetValue("PackageRootFolder") as string;
                                    if (!string.IsNullOrEmpty(rootFolder))
                                    {
                                        string manifestPath = Path.Combine(rootFolder, "AppxManifest.xml");
                                        if (File.Exists(manifestPath))
                                        {
                                            string detectedProc;
                                            string parsedAppId = TryParseManifestAppId(manifestPath, preset.MsixExpectedExe, out detectedProc);
                                            if (!string.IsNullOrEmpty(parsedAppId))
                                            {
                                                EnsureProcessNameIncluded(preset, detectedProc);
                                                return pfn + "!" + parsedAppId;
                                            }
                                            if (!string.IsNullOrEmpty(preset.MsixExpectedExe))
                                            {
                                                // Manifest exists but did not contain expected executable (e.g. OpenAI.Codex CLI vs ChatGPT.exe)
                                                continue;
                                            }
                                        }
                                    }

                                    // Fallback to subkey inspection if manifest wasn't readable
                                    if (string.IsNullOrEmpty(preset.MsixExpectedExe))
                                    {
                                        string[] sub = pkgKey.GetSubKeyNames();
                                        if (sub.Length > 0)
                                        {
                                            return pfn + "!" + sub[0];
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Fallback directory check under %LOCALAPPDATA%\Packages (excluding ambiguous OpenAI.Codex_* without manifest match)
            string packagesDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages"
            );
            if (!Directory.Exists(packagesDir)) return null;

            try
            {
                foreach (string pattern in preset.MsixPatterns)
                {
                    if (pattern.IndexOf("Codex", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    string[] dirs = Directory.GetDirectories(packagesDir, pattern);
                    if (dirs.Length > 0)
                    {
                        string pfn = Path.GetFileName(dirs[0]);
                        string appId = string.IsNullOrEmpty(preset.MsixAppId) ? "App" : preset.MsixAppId;
                        return pfn + "!" + appId;
                    }
                }
            }
            catch { }
            return null;
        }

        private static void EnsureProcessNameIncluded(AppPreset preset, string procName)
        {
            if (preset == null || string.IsNullOrEmpty(procName)) return;
            if (preset.ProcessNames != null)
            {
                foreach (string existing in preset.ProcessNames)
                {
                    if (string.Equals(existing, procName, StringComparison.OrdinalIgnoreCase)) return;
                }
                string[] updated = new string[preset.ProcessNames.Length + 1];
                Array.Copy(preset.ProcessNames, updated, preset.ProcessNames.Length);
                updated[updated.Length - 1] = procName;
                preset.ProcessNames = updated;
            }
            else
            {
                preset.ProcessNames = new[] { procName };
            }
        }

        private static string TryParseManifestAppId(string manifestPath, string expectedExeName)
        {
            string dummyProc;
            return TryParseManifestAppId(manifestPath, expectedExeName, out dummyProc);
        }

        private static string TryParseManifestAppId(string manifestPath, string expectedExeName, out string detectedProcessName)
        {
            detectedProcessName = null;
            try
            {
                XmlDocument doc = new XmlDocument();
                doc.XmlResolver = null; // Prevent any external XML entity resolution (XXE hardening)
                using (FileStream fs = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    doc.Load(fs);
                }

                XmlNodeList apps = doc.GetElementsByTagName("Application");
                string firstId = null;
                string firstProc = null;
                foreach (XmlNode node in apps)
                {
                    if (node.Attributes == null) continue;
                    XmlAttribute idAttr = node.Attributes["Id"];
                    if (idAttr == null || string.IsNullOrEmpty(idAttr.Value)) continue;

                    XmlAttribute exeAttr = node.Attributes["Executable"];
                    string exeFile = (exeAttr != null && !string.IsNullOrEmpty(exeAttr.Value))
                        ? Path.GetFileName(exeAttr.Value.Replace('/', '\\'))
                        : null;
                    string procStem = (!string.IsNullOrEmpty(exeFile) && exeFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        ? Path.GetFileNameWithoutExtension(exeFile)
                        : null;

                    if (firstId == null)
                    {
                        firstId = idAttr.Value;
                        firstProc = procStem;
                    }

                    if (!string.IsNullOrEmpty(expectedExeName))
                    {
                        if (!string.IsNullOrEmpty(exeFile) &&
                            string.Equals(exeFile, expectedExeName, StringComparison.OrdinalIgnoreCase))
                        {
                            detectedProcessName = procStem;
                            return idAttr.Value;
                        }
                    }
                    else
                    {
                        detectedProcessName = procStem;
                        return idAttr.Value;
                    }
                }
                if (string.IsNullOrEmpty(expectedExeName))
                {
                    detectedProcessName = firstProc;
                    return firstId;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsResizableMainWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            int exStyle = NativeMethods.GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return false;
            int style = NativeMethods.GetWindowLong(hWnd, GWL_STYLE);
            return (style & (WS_THICKFRAME | WS_MAXIMIZEBOX)) != 0;
        }

        public static void Toggle(UserSettings settings, List<AppPreset> presets)
        {
            try
            {
                if (settings.SelectedId == "custom")
                {
                    ToggleCustom(settings);
                    return;
                }

                AppPreset preset = presets.Find(delegate(AppPreset p) { return p.Id == settings.SelectedId; });
                if (preset == null) return;

                if (!IsInstalled(preset))
                {
                    if (IsSafeHttpUrl(preset.WebUrl))
                    {
                        ToggleBrowserUrl(preset.WebUrl, preset.Name, preset.Id);
                    }
                    return;
                }

                HashSet<uint> pids = GetProcessIds(preset.ProcessNames);
                IntPtr targetHwnd = FindMainWindow(pids, preset.Name, preset.PreferChromeWidgetClass);

                if (targetHwnd != IntPtr.Zero)
                {
                    // If the main window is minimized, ALWAYS restore it — even if a small floating Companion bar of the same PID has focus!
                    if (NativeMethods.IsIconic(targetHwnd))
                    {
                        BringWindowToForeground(targetHwnd, true);
                        return;
                    }

                    IntPtr fgHwnd = GetRootForegroundWindow();
                    uint fgPid = 0;
                    if (fgHwnd != IntPtr.Zero)
                    {
                        NativeMethods.GetWindowThreadProcessId(fgHwnd, out fgPid);
                    }

                    bool appHasForeground = fgHwnd != IntPtr.Zero && fgPid != 0 && pids.Contains(fgPid) &&
                                            NativeMethods.IsWindowVisible(fgHwnd) && !NativeMethods.IsIconic(fgHwnd);

                    if (appHasForeground)
                    {
                        // For multi-window IDEs, dismiss whichever main workspace window is active; if a tiny popup has focus, dismiss targetHwnd
                        IntPtr windowToDismiss = IsResizableMainWindow(fgHwnd) ? fgHwnd : targetHwnd;
                        DismissWindow(windowToDismiss, settings.Mode);
                        return;
                    }

                    BringWindowToForeground(targetHwnd, false);
                    return;
                }

                // Launch or wake from system tray
                string exe = ResolveExecutable(preset);
                if (exe != null && IsSafeExePath(exe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exe,
                        WorkingDirectory = Path.GetDirectoryName(exe),
                        UseShellExecute = false
                    });
                    return;
                }

                string aumid = ResolveMsixAumid(preset) ?? preset.FallbackAumid;
                if (!string.IsNullOrEmpty(aumid))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = @"shell:AppsFolder\" + aumid,
                        UseShellExecute = false
                    });
                }
            }
            catch { }
        }

        private static void ToggleCustom(UserSettings settings)
        {
            string target = settings.CustomTarget;
            if (IsSafeHttpUrl(target))
            {
                ToggleBrowserUrl(target, ExtractUrlKeyword(target), "custom:" + target);
                return;
            }

            if (!IsSafeExePath(target)) return;

            string procName = Path.GetFileNameWithoutExtension(target);
            HashSet<uint> pids = GetProcessIds(new[] { procName });
            IntPtr targetHwnd = FindMainWindow(pids, procName, false);
            if (targetHwnd != IntPtr.Zero)
            {
                if (NativeMethods.IsIconic(targetHwnd))
                {
                    BringWindowToForeground(targetHwnd, true);
                    return;
                }

                IntPtr fgHwnd = GetRootForegroundWindow();
                uint fgPid = 0;
                if (fgHwnd != IntPtr.Zero)
                {
                    NativeMethods.GetWindowThreadProcessId(fgHwnd, out fgPid);
                }

                bool appHasForeground = fgHwnd != IntPtr.Zero && fgPid != 0 && pids.Contains(fgPid) &&
                                        NativeMethods.IsWindowVisible(fgHwnd) && !NativeMethods.IsIconic(fgHwnd);
                if (appHasForeground)
                {
                    IntPtr windowToDismiss = IsResizableMainWindow(fgHwnd) ? fgHwnd : targetHwnd;
                    DismissWindow(windowToDismiss, settings.Mode);
                    return;
                }

                BringWindowToForeground(targetHwnd, false);
                return;
            }

            string cleanExe = target.Trim().Trim('"');
            Process.Start(new ProcessStartInfo
            {
                FileName = cleanExe,
                WorkingDirectory = Path.GetDirectoryName(cleanExe),
                UseShellExecute = false
            });
        }

        private static string StripInvisibleChars(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                // Strip zero-width spaces / bidi marks injected by browsers like Microsoft Edge ("Microsoft\u200B Edge")
                if ((c >= '\u200B' && c <= '\u200F') || c == '\uFEFF') continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string ExtractUrlKeyword(string url)
        {
            Uri uri;
            if (Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                string host = uri.Host.ToLowerInvariant();
                string[] stripPrefixes = new[] { "www.", "chat.", "app.", "ai." };
                foreach (string pref in stripPrefixes)
                {
                    if (host.StartsWith(pref, StringComparison.Ordinal))
                    {
                        host = host.Substring(pref.Length);
                        break;
                    }
                }

                string[] parts = host.Split('.');
                if (parts.Length == 1)
                {
                    return parts[0]; // e.g. localhost
                }

                // Handle two-part country TLDs like .co.uk, .com.au, .co.jp, .org.uk, .com.se
                string candidate = parts[parts.Length - 2];
                if (parts.Length >= 3 && (candidate == "co" || candidate == "com" || candidate == "org" || candidate == "net" || candidate == "gov" || candidate == "ac"))
                {
                    candidate = parts[parts.Length - 3];
                }

                return candidate.Length >= 3 ? candidate : host;
            }
            return "";
        }

        private static IntPtr GetRootForegroundWindow()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return IntPtr.Zero;
            IntPtr root = NativeMethods.GetAncestor(fg, GA_ROOTOWNER);
            return root != IntPtr.Zero ? root : fg;
        }

        private static void ToggleBrowserUrl(string url, string titleKeyword, string presetKey)
        {
            HashSet<uint> browserPids = GetProcessIds(GetActiveBrowserProcessNames());
            if (browserPids.Count > 0)
            {
                IntPtr fgHwnd = GetRootForegroundWindow();
                if (fgHwnd != IntPtr.Zero && !NativeMethods.IsIconic(fgHwnd))
                {
                    bool matchedTitle = !string.IsNullOrEmpty(titleKeyword) &&
                                        IsBrowserWindowWithTitle(fgHwnd, browserPids, titleKeyword);
                    bool matchedRecent = (fgHwnd == _lastWebHwnd) &&
                                         string.Equals(_lastWebPresetId, presetKey, StringComparison.OrdinalIgnoreCase) &&
                                         IsRealBrowserWindow(fgHwnd, browserPids) &&
                                         (unchecked(Environment.TickCount - _lastWebOpenTick) < 20000 ||
                                          IsLoadingOrAuthTitle(fgHwnd));

                    if (matchedTitle || matchedRecent)
                    {
                        NativeMethods.ShowWindowAsync(fgHwnd, SW_MINIMIZE);
                        return;
                    }
                }

                IntPtr matchHwnd = !string.IsNullOrEmpty(titleKeyword)
                    ? FindBrowserWindowWithTitle(browserPids, titleKeyword)
                    : IntPtr.Zero;

                if (matchHwnd == IntPtr.Zero &&
                    _lastWebHwnd != IntPtr.Zero &&
                    string.Equals(_lastWebPresetId, presetKey, StringComparison.OrdinalIgnoreCase) &&
                    IsRealBrowserWindow(_lastWebHwnd, browserPids) &&
                    (unchecked(Environment.TickCount - _lastWebOpenTick) < 20000 || IsLoadingOrAuthTitle(_lastWebHwnd)))
                {
                    matchHwnd = _lastWebHwnd;
                }

                if (matchHwnd != IntPtr.Zero)
                {
                    BringWindowToForeground(matchHwnd, NativeMethods.IsIconic(matchHwnd));
                    return;
                }
            }

            OpenSafeUrl(url, titleKeyword, presetKey);
        }

        private static bool IsRealBrowserWindow(IntPtr hWnd, HashSet<uint> browserPids)
        {
            uint pid;
            NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
            if (!browserPids.Contains(pid) || !NativeMethods.IsWindowVisible(hWnd)) return false;

            int len = NativeMethods.GetWindowTextLength(hWnd);
            if (len <= 0) return false;

            int exStyle = NativeMethods.GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return false;

            StringBuilder clsSb = new StringBuilder(128);
            NativeMethods.GetClassName(hWnd, clsSb, clsSb.Capacity);
            string cls = clsSb.ToString();
            if (string.Equals(cls, "IME", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "GDI+ Hook Window Class", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            StringBuilder titleSb = new StringBuilder(len + 1);
            NativeMethods.GetWindowText(hWnd, titleSb, titleSb.Capacity);
            string cleanTitle = StripInvisibleChars(titleSb.ToString());
            // Exclude Firefox / Chromium floating Picture-in-Picture video overlays
            if (string.Equals(cleanTitle, "Picture-in-Picture", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleanTitle, "Bild-i-bild", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!NativeMethods.IsIconic(hWnd))
            {
                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(hWnd, out r))
                {
                    if ((r.Right - r.Left) < 250 || (r.Bottom - r.Top) < 180) return false;
                }
            }
            return true;
        }

        private static bool IsLoadingOrAuthTitle(IntPtr hWnd)
        {
            int len = NativeMethods.GetWindowTextLength(hWnd);
            if (len <= 0) return true;
            StringBuilder sb = new StringBuilder(len + 1);
            NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
            string t = StripInvisibleChars(sb.ToString());
            return t.IndexOf("Just a moment", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   t.IndexOf("Sign in", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   t.IndexOf("Log in", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   t.IndexOf("Untitled", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   t.IndexOf("New Tab", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   t.IndexOf("Ny flik", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   t.IndexOf("accounts.", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsBrowserWindowWithTitle(IntPtr hWnd, HashSet<uint> browserPids, string keyword)
        {
            if (!IsRealBrowserWindow(hWnd, browserPids)) return false;

            int len = NativeMethods.GetWindowTextLength(hWnd);
            if (len <= 0) return false;

            StringBuilder sb = new StringBuilder(len + 1);
            NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
            string cleanTitle = StripInvisibleChars(sb.ToString());
            return cleanTitle.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static IntPtr FindBrowserWindowWithTitle(HashSet<uint> browserPids, string keyword)
        {
            IntPtr found = IntPtr.Zero;
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (IsBrowserWindowWithTitle(hWnd, browserPids, keyword))
                {
                    found = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static IntPtr FindAnyBrowserWindow(HashSet<uint> browserPids)
        {
            IntPtr found = IntPtr.Zero;
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (IsRealBrowserWindow(hWnd, browserPids))
                {
                    found = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static string[] GetActiveBrowserProcessNames()
        {
            string defProc = GetDefaultBrowserProcessName();
            if (string.IsNullOrEmpty(defProc)) return BrowserProcessNames;
            foreach (string known in BrowserProcessNames)
            {
                if (string.Equals(known, defProc, StringComparison.OrdinalIgnoreCase)) return BrowserProcessNames;
            }
            string[] extended = new string[BrowserProcessNames.Length + 1];
            Array.Copy(BrowserProcessNames, extended, BrowserProcessNames.Length);
            extended[extended.Length - 1] = defProc;
            return extended;
        }

        private static string GetDefaultBrowserProcessName()
        {
            try
            {
                // Windows 11 24H2+/26H2 stores the active default browser under UserChoiceLatest\ProgId first
                string progId = null;
                using (RegistryKey kLatest = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoiceLatest\ProgId", false))
                {
                    if (kLatest != null) progId = kLatest.GetValue("ProgId") as string;
                }
                if (string.IsNullOrEmpty(progId))
                {
                    using (RegistryKey kLegacy = Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice", false))
                    {
                        if (kLegacy != null) progId = kLegacy.GetValue("ProgId") as string;
                    }
                }
                if (string.IsNullOrEmpty(progId)) return null;

                // 1. Direct command executable lookup in HKCR\<ProgId>\shell\open\command (works for any browser, including custom/portable/MSIX)
                using (RegistryKey cmdKey = Registry.ClassesRoot.OpenSubKey(progId + @"\shell\open\command", false))
                {
                    if (cmdKey != null)
                    {
                        string cmd = cmdKey.GetValue(null) as string;
                        string exeStem = ExtractExeStemFromCommand(cmd);
                        if (!string.IsNullOrEmpty(exeStem))
                        {
                            // Opera / Opera GX launches via launcher.exe which spawns opera.exe
                            if (string.Equals(exeStem, "launcher", StringComparison.OrdinalIgnoreCase) &&
                                progId.IndexOf("Opera", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                return "opera";
                            }
                            return exeStem;
                        }
                    }
                }

                // 2. MSIX ApplicationName lookup (e.g. AppX... ProgIds for Arc or DuckDuckGo Store builds)
                using (RegistryKey appKey = Registry.ClassesRoot.OpenSubKey(progId + @"\Application", false))
                {
                    if (appKey != null)
                    {
                        string appName = (appKey.GetValue("ApplicationName") as string) ?? "";
                        if (appName.IndexOf("Arc", StringComparison.OrdinalIgnoreCase) >= 0) return "Arc";
                        if (appName.IndexOf("DuckDuckGo", StringComparison.OrdinalIgnoreCase) >= 0) return "DuckDuckGo";
                        if (appName.IndexOf("Firefox", StringComparison.OrdinalIgnoreCase) >= 0) return "firefox";
                        if (appName.IndexOf("Edge", StringComparison.OrdinalIgnoreCase) >= 0) return "msedge";
                        if (appName.IndexOf("Chrome", StringComparison.OrdinalIgnoreCase) >= 0) return "chrome";
                        if (appName.IndexOf("Brave", StringComparison.OrdinalIgnoreCase) >= 0) return "brave";
                    }
                }

                if (progId.IndexOf("MSEdge", StringComparison.OrdinalIgnoreCase) >= 0) return "msedge";
                if (progId.IndexOf("Chrome", StringComparison.OrdinalIgnoreCase) >= 0) return "chrome";
                if (progId.IndexOf("Firefox", StringComparison.OrdinalIgnoreCase) >= 0) return "firefox";
                if (progId.IndexOf("Brave", StringComparison.OrdinalIgnoreCase) >= 0) return "brave";
                if (progId.IndexOf("Opera", StringComparison.OrdinalIgnoreCase) >= 0) return "opera";
                if (progId.IndexOf("Vivaldi", StringComparison.OrdinalIgnoreCase) >= 0) return "vivaldi";
                if (progId.IndexOf("Arc", StringComparison.OrdinalIgnoreCase) >= 0) return "Arc";
                if (progId.IndexOf("DuckDuckGo", StringComparison.OrdinalIgnoreCase) >= 0) return "DuckDuckGo";
                if (progId.IndexOf("Zen", StringComparison.OrdinalIgnoreCase) >= 0) return "zen";
            }
            catch { }
            return null;
        }

        private static string ExtractExeStemFromCommand(string commandLine)
        {
            if (string.IsNullOrWhiteSpace(commandLine)) return null;
            string s = commandLine.Trim();
            string exePath = null;
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int endQuote = s.IndexOf('"', 1);
                if (endQuote > 1) exePath = s.Substring(1, endQuote - 1);
            }
            else
            {
                int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIdx > 0) exePath = s.Substring(0, exeIdx + 4);
            }
            if (string.IsNullOrEmpty(exePath)) return null;
            return Path.GetFileNameWithoutExtension(exePath);
        }

        private static HashSet<IntPtr> SnapshotBrowserWindows(HashSet<uint> browserPids)
        {
            HashSet<IntPtr> set = new HashSet<IntPtr>();
            if (browserPids.Count == 0) return set;
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (IsRealBrowserWindow(hWnd, browserPids)) set.Add(hWnd);
                return true;
            }, IntPtr.Zero);
            return set;
        }

        private static void OpenSafeUrl(string url, string titleKeyword, string presetKey)
        {
            if (!IsSafeHttpUrl(url)) return;

            string defaultBrowserProc = GetDefaultBrowserProcessName();
            string[] activeBrowserNames = GetActiveBrowserProcessNames();
            HashSet<IntPtr> existingWindows = SnapshotBrowserWindows(GetProcessIds(activeBrowserNames));

            Process.Start(new ProcessStartInfo
            {
                FileName = url.Trim(),
                UseShellExecute = true
            });

            // Actively restore and focus the target browser window so Windows Foreground Lock doesn't just flash it in the taskbar
            for (int attempt = 0; attempt < 12; attempt++)
            {
                Thread.Sleep(150);
                HashSet<uint> allBrowserPids = GetProcessIds(activeBrowserNames);
                if (allBrowserPids.Count == 0) continue;

                HashSet<uint> preferredPids = !string.IsNullOrEmpty(defaultBrowserProc)
                    ? GetProcessIds(new[] { defaultBrowserProc })
                    : allBrowserPids;
                if (preferredPids.Count == 0) preferredPids = allBrowserPids;

                // 1. Prefer a brand-new browser window that just spawned
                IntPtr newWin = IntPtr.Zero;
                NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    if (!existingWindows.Contains(hWnd) && IsRealBrowserWindow(hWnd, preferredPids))
                    {
                        newWin = hWnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);

                IntPtr target = newWin;

                // 2. Next prefer a window whose title already matches the opened AI site
                if (target == IntPtr.Zero && !string.IsNullOrEmpty(titleKeyword))
                {
                    target = FindBrowserWindowWithTitle(preferredPids, titleKeyword);
                    if (target == IntPtr.Zero)
                    {
                        target = FindBrowserWindowWithTitle(allBrowserPids, titleKeyword);
                    }
                }

                // 3. After giving the tab a brief moment to open (~300ms), focus the default browser's main window
                if (target == IntPtr.Zero && attempt >= 1)
                {
                    target = FindAnyBrowserWindow(preferredPids);
                    if (target == IntPtr.Zero) target = FindAnyBrowserWindow(allBrowserPids);
                }

                if (target != IntPtr.Zero)
                {
                    _lastWebHwnd = target;
                    _lastWebPresetId = presetKey;
                    _lastWebOpenTick = Environment.TickCount;
                    BringWindowToForeground(target, NativeMethods.IsIconic(target));
                    return;
                }
            }
        }

        private static void DismissWindow(IntPtr hwnd, SecondPressMode mode)
        {
            if (mode == SecondPressMode.CloseToTray)
            {
                NativeMethods.PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            else
            {
                NativeMethods.ShowWindowAsync(hwnd, SW_MINIMIZE);
            }
        }

        private static HashSet<uint> GetProcessIds(string[] names)
        {
            HashSet<uint> pids = new HashSet<uint>();
            if (names == null) return pids;
            foreach (string name in names)
            {
                if (string.IsNullOrEmpty(name)) continue;
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try { pids.Add((uint)p.Id); }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            return pids;
        }

        private static IntPtr FindMainWindow(HashSet<uint> pids, string appName, bool preferChromeClass)
        {
            if (pids.Count == 0) return IntPtr.Zero;

            IntPtr bestMain = IntPtr.Zero;
            int bestScore = -1;

            // EnumWindows iterates in Z-order (most recently active first), so ties naturally favor the last active window
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                if (!pids.Contains(pid) || !NativeMethods.IsWindowVisible(hWnd))
                {
                    return true;
                }

                int len = NativeMethods.GetWindowTextLength(hWnd);
                if (len <= 0) return true;

                int exStyle = NativeMethods.GetWindowLong(hWnd, GWL_EXSTYLE);
                if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

                StringBuilder clsSb = new StringBuilder(128);
                NativeMethods.GetClassName(hWnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();

                if (string.Equals(cls, "IME", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cls, "MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cls, "GDI+ Hook Window Class", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                int score = 10;
                int style = NativeMethods.GetWindowLong(hWnd, GWL_STYLE);
                // Strongly prefer full resizable main windows over small floating companion/quick-entry popups
                if ((style & (WS_THICKFRAME | WS_MAXIMIZEBOX)) != 0)
                {
                    score += 40;
                }

                if (!NativeMethods.IsIconic(hWnd))
                {
                    NativeMethods.RECT r;
                    if (NativeMethods.GetWindowRect(hWnd, out r))
                    {
                        int w = r.Right - r.Left;
                        int h = r.Bottom - r.Top;
                        if (w >= 500 && h >= 360) score += 20;
                        else if (w < 160 || h < 100) return true;
                    }
                }
                else
                {
                    score += 20; // Minimized taskbar windows are real main windows
                }

                if (preferChromeClass && cls.StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase))
                {
                    score += 15;
                }

                StringBuilder titleSb = new StringBuilder(len + 1);
                NativeMethods.GetWindowText(hWnd, titleSb, titleSb.Capacity);
                string title = StripInvisibleChars(titleSb.ToString());
                if (!string.IsNullOrEmpty(appName) && title.IndexOf(appName, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 10;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestMain = hWnd;
                }

                return true;
            }, IntPtr.Zero);

            return bestMain;
        }

        private static void BringWindowToForeground(IntPtr targetHwnd, bool isMinimized)
        {
            // Never touch window size/position/snap state if it is not minimized.
            // If it IS minimized, restore to maximized if it was maximized before minimizing.
            if (isMinimized)
            {
                NativeMethods.WINDOWPLACEMENT wp = new NativeMethods.WINDOWPLACEMENT();
                wp.length = Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT));
                if (NativeMethods.GetWindowPlacement(targetHwnd, ref wp) && (wp.flags & WPF_RESTORETOMAXIMIZED) != 0)
                {
                    NativeMethods.ShowWindow(targetHwnd, SW_SHOWMAXIMIZED);
                }
                else
                {
                    NativeMethods.ShowWindow(targetHwnd, SW_RESTORE);
                }
            }

            IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
            uint currentThread = NativeMethods.GetCurrentThreadId();
            uint dummyPid;
            uint fgThread = fgHwnd != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fgHwnd, out dummyPid) : 0;
            uint targetThread = NativeMethods.GetWindowThreadProcessId(targetHwnd, out dummyPid);

            bool attachedFg = false;
            bool attachedTarget = false;

            try
            {
                if (fgThread != 0 && fgThread != currentThread)
                {
                    attachedFg = NativeMethods.AttachThreadInput(currentThread, fgThread, true);
                }
                if (targetThread != 0 && targetThread != currentThread)
                {
                    attachedTarget = NativeMethods.AttachThreadInput(currentThread, targetThread, true);
                }

                NativeMethods.BringWindowToTop(targetHwnd);
                NativeMethods.SetForegroundWindow(targetHwnd);
            }
            finally
            {
                if (attachedTarget) NativeMethods.AttachThreadInput(currentThread, targetThread, false);
                if (attachedFg) NativeMethods.AttachThreadInput(currentThread, fgThread, false);
            }
        }
    }

    internal sealed class CustomTargetDialog : Form
    {
        public string SelectedTarget { get; private set; }
        private TextBox _input;

        public CustomTargetDialog(string currentTarget)
        {
            bool isLight = ThemeHelper.IsLightAppsTheme();
            Color bg = isLight ? Color.FromArgb(249, 249, 249) : Color.FromArgb(32, 32, 32);
            Color fg = isLight ? Color.FromArgb(24, 24, 24) : Color.FromArgb(243, 243, 243);
            Color sub = isLight ? Color.FromArgb(96, 96, 96) : Color.FromArgb(165, 165, 165);
            Color ctrlBg = isLight ? Color.White : Color.FromArgb(45, 45, 45);
            Color accent = ThemeHelper.GetAccentColor(isLight);

            Text = "Custom App or URL";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(420, 148);
            BackColor = bg;
            ForeColor = fg;
            Font = new Font("Segoe UI", 9f);

            if (!isLight)
            {
                int dark = 1;
                NativeMethods.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            }

            Label lbl = new Label();
            lbl.Text = "Pick an application (.exe) or enter an https:// URL:";
            lbl.Location = new Point(16, 14);
            lbl.AutoSize = true;
            lbl.ForeColor = sub;
            Controls.Add(lbl);

            _input = new TextBox();
            _input.Text = currentTarget ?? "";
            _input.Location = new Point(16, 40);
            _input.Size = new Size(292, 26);
            _input.BackColor = ctrlBg;
            _input.ForeColor = fg;
            Controls.Add(_input);

            Button btnBrowse = new Button();
            btnBrowse.Text = "Browse…";
            btnBrowse.Location = new Point(316, 39);
            btnBrowse.Size = new Size(88, 27);
            btnBrowse.FlatStyle = FlatStyle.Flat;
            btnBrowse.BackColor = ctrlBg;
            btnBrowse.ForeColor = fg;
            btnBrowse.Click += delegate
            {
                using (OpenFileDialog ofd = new OpenFileDialog())
                {
                    ofd.Title = "Select an application (.exe)";
                    ofd.Filter = "Applications (*.exe)|*.exe";
                    ofd.CheckFileExists = true;
                    if (ofd.ShowDialog(this) == DialogResult.OK)
                    {
                        _input.Text = ofd.FileName;
                    }
                }
            };
            Controls.Add(btnBrowse);

            Label hint = new Label();
            hint.Text = "Examples: C:\\Path\\App.exe  or  https://chat.deepseek.com";
            hint.Location = new Point(16, 72);
            hint.AutoSize = true;
            hint.ForeColor = sub;
            hint.Font = new Font("Segoe UI", 8f);
            Controls.Add(hint);

            Button btnCancel = new Button();
            btnCancel.Text = "Cancel";
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.Location = new Point(226, 104);
            btnCancel.Size = new Size(84, 28);
            btnCancel.FlatStyle = FlatStyle.Flat;
            btnCancel.BackColor = ctrlBg;
            btnCancel.ForeColor = fg;
            Controls.Add(btnCancel);

            Button btnSave = new Button();
            btnSave.Text = "Save";
            btnSave.Location = new Point(318, 104);
            btnSave.Size = new Size(86, 28);
            btnSave.FlatStyle = FlatStyle.Flat;
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.BackColor = accent;
            btnSave.ForeColor = Color.White;
            btnSave.Click += delegate
            {
                string val = _input.Text.Trim().Trim('"');
                if (!AppLauncher.IsSafeExePath(val) && !AppLauncher.IsSafeHttpUrl(val))
                {
                    MessageBox.Show(
                        this,
                        "Please select an existing .exe file or enter a valid http:// or https:// URL.",
                        "Invalid Target",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning
                    );
                    return;
                }
                SelectedTarget = val;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnSave);

            AcceptButton = btnSave;
            CancelButton = btnCancel;
        }
    }

    internal sealed class TrayPlacementSnapshot
    {
        public bool HasOverflow;
        public bool IsXamlIsland;
        public Rectangle OverflowRect;
        public bool HasTaskbar;
        public Rectangle TaskbarRect;
        public Point ClickPoint;

        public static TrayPlacementSnapshot Capture(bool requireVisibleOverflow)
        {
            TrayPlacementSnapshot snap = new TrayPlacementSnapshot();
            snap.ClickPoint = Cursor.Position;

            IntPtr ovHwnd = IntPtr.Zero;
            bool isXaml = false;
            NativeMethods.RECT ovR = new NativeMethods.RECT();

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (requireVisibleOverflow && !NativeMethods.IsWindowVisible(hWnd))
                {
                    return true;
                }
                StringBuilder sb = new StringBuilder(128);
                NativeMethods.GetClassName(hWnd, sb, sb.Capacity);
                string cls = sb.ToString();
                bool xamlMatch = string.Equals(cls, "TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase);
                bool legacyMatch = !xamlMatch && string.Equals(cls, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase);
                if (!xamlMatch && !legacyMatch) return true;

                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(hWnd, out r) && (r.Right - r.Left) > 40 && (r.Bottom - r.Top) > 30)
                {
                    ovHwnd = hWnd;
                    ovR = r;
                    isXaml = xamlMatch;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (ovHwnd != IntPtr.Zero)
            {
                snap.HasOverflow = true;
                snap.IsXamlIsland = isXaml;
                snap.OverflowRect = new Rectangle(ovR.Left, ovR.Top, ovR.Right - ovR.Left, ovR.Bottom - ovR.Top);
            }

            Point refPt = snap.HasOverflow
                ? new Point(snap.OverflowRect.Left + snap.OverflowRect.Width / 2, snap.OverflowRect.Top + snap.OverflowRect.Height / 2)
                : snap.ClickPoint;
            IntPtr targetMon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = refPt.X, Y = refPt.Y }, 2);

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                StringBuilder sb = new StringBuilder(64);
                NativeMethods.GetClassName(hWnd, sb, sb.Capacity);
                string cls = sb.ToString();
                if (!string.Equals(cls, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(cls, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                NativeMethods.RECT r;
                if (!NativeMethods.GetWindowRect(hWnd, out r)) return true;
                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                if (w <= 0 || h <= 0) return true;

                NativeMethods.POINT mid = new NativeMethods.POINT { X = r.Left + w / 2, Y = r.Top + h / 2 };
                IntPtr mon = NativeMethods.MonitorFromPoint(mid, 2);
                if (mon == targetMon || !snap.HasTaskbar)
                {
                    snap.HasTaskbar = true;
                    snap.TaskbarRect = new Rectangle(r.Left, r.Top, w, h);
                    if (mon == targetMon) return false;
                }
                return true;
            }, IntPtr.Zero);

            return snap;
        }
    }

    internal sealed class TrayFlyoutForm : Form
    {
        private enum RowKind { Header, Section, AppRadio, CustomRadio, ModeRadio, KeyRadio, Checkbox, Separator, FooterButtons }

        private sealed class MenuRow
        {
            public RowKind Kind;
            public string Id;
            public string Label;
            public bool Checked;
            public bool Enabled = true;
            public bool ShowMenuKeyGlyph = false;
            public Rectangle Bounds;
            public Action OnClick;
        }

        private readonly UserSettings _settings;
        private readonly List<AppPreset> _presets;
        private readonly Action _onChanged;
        private readonly Action _onExit;

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int DWMWA_CLOAKED = 14;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_HIDEWINDOW = 0x0080;

        private readonly List<MenuRow> _rows = new List<MenuRow>();
        private Rectangle _headerDragRect;
        private Rectangle _closeHeaderRect;
        private Rectangle _pauseRect;
        private Rectangle _exitRect;
        private int _hoverRowIndex = -1;
        private bool _hoverHeaderClose = false;
        private int _hoverFooter = 0; // 0 = none, 1 = pause, 2 = exit
        private bool _isLight;
        private float _scale = 1f;
        private bool _isDismissing = false;
        private bool _isDragging = false;
        private bool _pressedCloseHeader = false;
        private Point _dragStartCursor = Point.Empty;
        private Point _dragStartLocation = Point.Empty;

        // Palette
        private Color _bg;
        private Color _surface;
        private Color _hover;
        private Color _border;
        private Color _fg;
        private Color _muted;
        private Color _disabled;
        private Color _accent;
        private Color _success;
        private Color _warning;
        private Color _danger;

        public TrayFlyoutForm(UserSettings settings, List<AppPreset> presets, Action onChanged, Action onExit)
        {
            _settings = settings;
            _presets = presets;
            _onChanged = onChanged;
            _onExit = onExit;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            KeyPreview = true;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            MouseDown += OnMouseDownHandler;
            MouseMove += OnMouseMoveHandler;
            MouseLeave += delegate
            {
                _hoverRowIndex = -1;
                _hoverHeaderClose = false;
                _hoverFooter = 0;
                Invalidate();
            };
            MouseUp += OnMouseUpHandler;
        }

        public void DismissFlyout(bool restoreUnderlyingFocus = true)
        {
            if (_isDismissing) return;
            _isDismissing = true;
            try
            {
                _isDragging = false;
                _pressedCloseHeader = false;
                if (!Visible) return;

                // When closing via the top-right ✕ button (or Exit), transfer foreground focus directly to the
                // underlying user window (or Desktop Progman if all apps are minimized) BEFORE hiding, so Windows
                // never falls back to activating Shell_TrayWnd (which would pop up an auto-hidden taskbar).
                if (restoreUnderlyingFocus && IsHandleCreated)
                {
                    RestoreUnderlyingWindowFocus();
                }

                // Hide at the Win32 level with SWP_NOACTIVATE so win32k never activates the previous
                // foreground window (Shell_TrayWnd / overflow island).
                if (IsHandleCreated)
                {
                    NativeMethods.SetWindowPos(
                        Handle,
                        IntPtr.Zero,
                        0, 0, 0, 0,
                        SWP_HIDEWINDOW | SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER
                    );
                }

                Hide();
            }
            finally
            {
                _isDismissing = false;
            }
        }

        private static bool IsShellOrNonUserClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return true;
            return string.Equals(cls, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "XamlExplorerHostIslandWindow", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "Progman", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "WorkerW", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "IME", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "GDI+ Hook Window Class", StringComparison.OrdinalIgnoreCase);
        }

        private static IntPtr FindUnderlyingWindowToFocus(uint selfPid)
        {
            IntPtr found = IntPtr.Zero;
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd) || !NativeMethods.IsWindowEnabled(hWnd))
                {
                    return true;
                }

                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                if (pid == selfPid) return true;

                int cloaked = 0;
                if (NativeMethods.DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                {
                    return true;
                }

                int exStyle = NativeMethods.GetWindowLong(hWnd, GWL_EXSTYLE);
                if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT)) != 0)
                {
                    return true;
                }

                if (NativeMethods.GetWindowTextLength(hWnd) <= 0)
                {
                    return true;
                }

                StringBuilder clsSb = new StringBuilder(128);
                NativeMethods.GetClassName(hWnd, clsSb, clsSb.Capacity);
                if (IsShellOrNonUserClass(clsSb.ToString()))
                {
                    return true;
                }

                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(hWnd, out r))
                {
                    if ((r.Right - r.Left) < 80 || (r.Bottom - r.Top) < 60)
                    {
                        return true;
                    }
                }

                found = hWnd;
                return false;
            }, IntPtr.Zero);

            if (found != IntPtr.Zero) return found;
            return NativeMethods.GetShellWindow();
        }

        private void RestoreUnderlyingWindowFocus()
        {
            try
            {
                if (Capture) Capture = false;

                uint selfPid;
                NativeMethods.GetWindowThreadProcessId(Handle, out selfPid);
                IntPtr target = FindUnderlyingWindowToFocus(selfPid);
                if (target == IntPtr.Zero || target == Handle) return;

                // Strictly transfer foreground focus without calling ShowWindow or altering window size/snap/Z-order.
                if (!NativeMethods.SetForegroundWindow(target) || NativeMethods.GetForegroundWindow() == Handle)
                {
                    uint curThread = NativeMethods.GetCurrentThreadId();
                    uint dummyPid;
                    uint targetThread = NativeMethods.GetWindowThreadProcessId(target, out dummyPid);
                    bool attached = false;
                    try
                    {
                        if (targetThread != 0 && targetThread != curThread)
                        {
                            attached = NativeMethods.AttachThreadInput(curThread, targetThread, true);
                        }
                        NativeMethods.SetForegroundWindow(target);
                    }
                    finally
                    {
                        if (attached) NativeMethods.AttachThreadInput(curThread, targetThread, false);
                    }
                }

                if (NativeMethods.GetForegroundWindow() == Handle)
                {
                    IntPtr shell = NativeMethods.GetShellWindow();
                    if (shell != IntPtr.Zero && shell != target)
                    {
                        NativeMethods.SetForegroundWindow(shell);
                    }
                }
            }
            catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW (keeps out of Alt+Tab)
                return cp;
            }
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _scale);
        }

        private void RefreshTheme()
        {
            _isLight = ThemeHelper.IsLightAppsTheme();
            _accent = ThemeHelper.GetAccentColor(_isLight);
            if (_isLight)
            {
                _bg = Color.FromArgb(249, 249, 249);
                _surface = Color.FromArgb(238, 238, 238);
                _hover = Color.FromArgb(232, 232, 232);
                _border = Color.FromArgb(214, 214, 214);
                _fg = Color.FromArgb(24, 24, 24);
                _muted = Color.FromArgb(104, 104, 104);
                _disabled = Color.FromArgb(172, 172, 172);
                _success = Color.FromArgb(16, 124, 65);
                _warning = Color.FromArgb(157, 93, 0);
                _danger = Color.FromArgb(196, 43, 28);
            }
            else
            {
                _bg = Color.FromArgb(32, 32, 32);
                _surface = Color.FromArgb(44, 44, 44);
                _hover = Color.FromArgb(52, 52, 52);
                _border = Color.FromArgb(64, 64, 64);
                _fg = Color.FromArgb(243, 243, 243);
                _muted = Color.FromArgb(158, 158, 158);
                _disabled = Color.FromArgb(102, 102, 102);
                _success = Color.FromArgb(74, 222, 128);
                _warning = Color.FromArgb(251, 191, 36);
                _danger = Color.FromArgb(248, 113, 113);
            }
            BackColor = _bg;

            // Apply Windows 11 native rounded corners and subtle border
            int cornerPref = 2; // DWMWCP_ROUND
            NativeMethods.DwmSetWindowAttribute(Handle, 33, ref cornerPref, sizeof(int));
            int borderColor = (_border.B << 16) | (_border.G << 8) | _border.R;
            NativeMethods.DwmSetWindowAttribute(Handle, 34, ref borderColor, sizeof(int));
        }

        private static float GetMonitorScaleAtPoint(Point pt, Control fallbackControl)
        {
            try
            {
                NativeMethods.POINT npt = new NativeMethods.POINT { X = pt.X, Y = pt.Y };
                IntPtr hMon = NativeMethods.MonitorFromPoint(npt, 2); // MONITOR_DEFAULTTONEAREST
                if (hMon != IntPtr.Zero)
                {
                    uint dpiX, dpiY;
                    if (NativeMethods.GetDpiForMonitor(hMon, 0, out dpiX, out dpiY) == 0 && dpiX >= 96)
                    {
                        float s = dpiX / 96f;
                        if (s >= 1f && s <= 4f) return s;
                    }
                }
            }
            catch { }

            try
            {
                using (Graphics g = fallbackControl.CreateGraphics())
                {
                    return Math.Max(1f, g.DpiX / 96f);
                }
            }
            catch
            {
                return 1f;
            }
        }

        private void RebuildLayout()
        {
            Point scalePt = Visible ? new Point(Left + Width / 2, Top + Height / 2) : Cursor.Position;
            RebuildLayout(scalePt);
        }

        private void RebuildLayout(Point scaleRefPoint)
        {
            _scale = GetMonitorScaleAtPoint(scaleRefPoint, this);
            RefreshTheme();

            _rows.Clear();
            int width = S(268);
            int padX = S(8);
            int innerW = width - padX * 2;
            int y = S(8);

            // Header (draggable area) + subtle top-right close button
            Rectangle headerBounds = new Rectangle(padX, y, innerW, S(30));
            int closeSz = S(22);
            _closeHeaderRect = new Rectangle(headerBounds.Right - closeSz - S(2), y + (headerBounds.Height - closeSz) / 2, closeSz, closeSz);
            _headerDragRect = new Rectangle(0, 0, width, y + S(32) + S(5));
            _rows.Add(new MenuRow
            {
                Kind = RowKind.Header,
                Label = "Copilot Key → AI",
                Bounds = headerBounds
            });
            y += S(32);

            _rows.Add(new MenuRow { Kind = RowKind.Separator, Bounds = new Rectangle(padX, y, innerW, S(9)) });
            y += S(9);

            // Detect installed desktop apps vs browser-only AIs dynamically every time menu opens
            List<AppPreset> installed = new List<AppPreset>();
            List<AppPreset> browserOnly = new List<AppPreset>();
            foreach (AppPreset p in _presets)
            {
                if (AppLauncher.IsInstalled(p))
                {
                    installed.Add(p);
                }
                else if (AppLauncher.IsSafeHttpUrl(p.WebUrl))
                {
                    browserOnly.Add(p);
                }
            }

            if (installed.Count > 0)
            {
                _rows.Add(new MenuRow { Kind = RowKind.Section, Label = "Installed apps", Bounds = new Rectangle(padX, y, innerW, S(20)) });
                y += S(21);

                foreach (AppPreset p in installed)
                {
                    AppPreset captured = p;
                    _rows.Add(new MenuRow
                    {
                        Kind = RowKind.AppRadio,
                        Id = captured.Id,
                        Label = captured.Name,
                        Checked = _settings.SelectedId == captured.Id,
                        Bounds = new Rectangle(padX, y, innerW, S(28)),
                        OnClick = delegate
                        {
                            _settings.SelectedId = captured.Id;
                            _settings.Mode = captured.DefaultMode;
                            _settings.Save();
                            _onChanged();
                            RebuildLayout();
                            Invalidate();
                        }
                    });
                    y += S(29);
                }

                _rows.Add(new MenuRow { Kind = RowKind.Separator, Bounds = new Rectangle(padX, y, innerW, S(9)) });
                y += S(9);
            }

            if (browserOnly.Count > 0)
            {
                _rows.Add(new MenuRow { Kind = RowKind.Section, Label = "Open in browser", Bounds = new Rectangle(padX, y, innerW, S(20)) });
                y += S(21);

                foreach (AppPreset p in browserOnly)
                {
                    AppPreset captured = p;
                    _rows.Add(new MenuRow
                    {
                        Kind = RowKind.AppRadio,
                        Id = captured.Id,
                        Label = captured.Name,
                        Checked = _settings.SelectedId == captured.Id,
                        Bounds = new Rectangle(padX, y, innerW, S(28)),
                        OnClick = delegate
                        {
                            _settings.SelectedId = captured.Id;
                            _settings.Mode = captured.DefaultMode;
                            _settings.Save();
                            _onChanged();
                            RebuildLayout();
                            Invalidate();
                        }
                    });
                    y += S(29);
                }

                _rows.Add(new MenuRow { Kind = RowKind.Separator, Bounds = new Rectangle(padX, y, innerW, S(9)) });
                y += S(9);
            }

            // Custom App / URL
            string customLabel = "Custom App (.exe) / URL…";
            if (!string.IsNullOrEmpty(_settings.CustomTarget))
            {
                string shortName = GetShortCustomName(_settings.CustomTarget);
                customLabel = "Custom: " + shortName + "…";
            }
            _rows.Add(new MenuRow
            {
                Kind = RowKind.CustomRadio,
                Id = "custom",
                Label = customLabel,
                Checked = _settings.SelectedId == "custom",
                Bounds = new Rectangle(padX, y, innerW, S(28)),
                OnClick = OpenCustomDialog
            });
            y += S(29);

            _rows.Add(new MenuRow { Kind = RowKind.Separator, Bounds = new Rectangle(padX, y, innerW, S(9)) });
            y += S(9);

            // Second-press behavior radio group
            bool isWeb = AppLauncher.IsWebTarget(_settings, _presets);
            if (isWeb && _settings.Mode != SecondPressMode.Minimize)
            {
                _settings.Mode = SecondPressMode.Minimize;
                _settings.Save();
            }

            _rows.Add(new MenuRow { Kind = RowKind.Section, Label = "When app is already open", Bounds = new Rectangle(padX, y, innerW, S(20)) });
            y += S(21);

            _rows.Add(new MenuRow
            {
                Kind = RowKind.ModeRadio,
                Label = "Close to tray",
                Checked = !isWeb && _settings.Mode == SecondPressMode.CloseToTray,
                Enabled = !isWeb,
                Bounds = new Rectangle(padX, y, innerW, S(28)),
                OnClick = isWeb ? (Action)null : delegate
                {
                    _settings.Mode = SecondPressMode.CloseToTray;
                    _settings.Save();
                    _onChanged();
                    RebuildLayout();
                    Invalidate();
                }
            });
            y += S(29);

            _rows.Add(new MenuRow
            {
                Kind = RowKind.ModeRadio,
                Label = "Minimize",
                Checked = isWeb || _settings.Mode == SecondPressMode.Minimize,
                Enabled = true,
                Bounds = new Rectangle(padX, y, innerW, S(28)),
                OnClick = delegate
                {
                    _settings.Mode = SecondPressMode.Minimize;
                    _settings.Save();
                    _onChanged();
                    RebuildLayout();
                    Invalidate();
                }
            });
            y += S(29);

            _rows.Add(new MenuRow { Kind = RowKind.Separator, Bounds = new Rectangle(padX, y, innerW, S(9)) });
            y += S(9);

            // Key to remap radio group (Copilot key selected by default)
            _rows.Add(new MenuRow { Kind = RowKind.Section, Label = "Key to remap", Bounds = new Rectangle(padX, y, innerW, S(20)) });
            y += S(21);

            _rows.Add(new MenuRow
            {
                Kind = RowKind.KeyRadio,
                Label = "Copilot key",
                Checked = _settings.KeyBinding == KeyBindingMode.CopilotOnly,
                Bounds = new Rectangle(padX, y, innerW, S(28)),
                OnClick = delegate
                {
                    _settings.KeyBinding = KeyBindingMode.CopilotOnly;
                    _settings.Save();
                    _onChanged();
                    RebuildLayout();
                    Invalidate();
                }
            });
            y += S(29);

            _rows.Add(new MenuRow
            {
                Kind = RowKind.KeyRadio,
                Label = "Menu key",
                ShowMenuKeyGlyph = true,
                Checked = _settings.KeyBinding == KeyBindingMode.MenuOnly,
                Bounds = new Rectangle(padX, y, innerW, S(28)),
                OnClick = delegate
                {
                    _settings.KeyBinding = KeyBindingMode.MenuOnly;
                    _settings.Save();
                    _onChanged();
                    RebuildLayout();
                    Invalidate();
                }
            });
            y += S(29);

            _rows.Add(new MenuRow
            {
                Kind = RowKind.KeyRadio,
                Label = "Copilot + Menu key",
                ShowMenuKeyGlyph = true,
                Checked = _settings.KeyBinding == KeyBindingMode.CopilotAndMenu,
                Bounds = new Rectangle(padX, y, innerW, S(28)),
                OnClick = delegate
                {
                    _settings.KeyBinding = KeyBindingMode.CopilotAndMenu;
                    _settings.Save();
                    _onChanged();
                    RebuildLayout();
                    Invalidate();
                }
            });
            y += S(29);

            _rows.Add(new MenuRow { Kind = RowKind.Separator, Bounds = new Rectangle(padX, y, innerW, S(9)) });
            y += S(9);

            // Autostart checkbox
            bool autoOn = AutostartHelper.IsEnabled();
            _rows.Add(new MenuRow
            {
                Kind = RowKind.Checkbox,
                Label = "Start with Windows",
                Checked = autoOn,
                Bounds = new Rectangle(padX, y, innerW, S(28)),
                OnClick = delegate
                {
                    AutostartHelper.SetEnabled(!AutostartHelper.IsEnabled());
                    RebuildLayout();
                    Invalidate();
                }
            });
            y += S(29);

            _rows.Add(new MenuRow { Kind = RowKind.Separator, Bounds = new Rectangle(padX, y, innerW, S(10)) });
            y += S(10);

            // Footer: side-by-side balanced Pause & Exit buttons
            int gap = S(8);
            int btnW = (innerW - gap) / 2;
            int btnH = S(32);
            _pauseRect = new Rectangle(padX, y, btnW, btnH);
            _exitRect = new Rectangle(padX + btnW + gap, y, innerW - btnW - gap, btnH);
            _rows.Add(new MenuRow { Kind = RowKind.FooterButtons, Bounds = new Rectangle(padX, y, innerW, btnH) });
            y += btnH + S(10);

            ClientSize = new Size(width, y);
        }

        private static string GetShortCustomName(string target)
        {
            if (AppLauncher.IsSafeHttpUrl(target))
            {
                Uri u;
                if (Uri.TryCreate(target, UriKind.Absolute, out u))
                {
                    return u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host.Substring(4) : u.Host;
                }
            }
            if (AppLauncher.IsSafeExePath(target))
            {
                return Path.GetFileNameWithoutExtension(target);
            }
            return "App";
        }

        private void OpenCustomDialog()
        {
            using (CustomTargetDialog dlg = new CustomTargetDialog(_settings.CustomTarget))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedTarget))
                {
                    _settings.CustomTarget = dlg.SelectedTarget;
                    _settings.SelectedId = "custom";
                    _settings.Mode = SecondPressMode.Minimize;
                    _settings.Save();
                    _onChanged();
                }
            }
            RebuildLayout();
            Invalidate();
            Activate();
        }

        internal Point ComputeAnchoredLocation(TrayPlacementSnapshot snap)
        {
            Point refPt = snap.HasOverflow
                ? new Point(snap.OverflowRect.Left + snap.OverflowRect.Width / 2, snap.OverflowRect.Top + snap.OverflowRect.Height / 2)
                : snap.ClickPoint;
            Screen scr = Screen.FromPoint(refPt);
            Rectangle bounds = scr.Bounds;

            bool hasTb = snap.HasTaskbar && snap.TaskbarRect.Width > 0 && snap.TaskbarRect.Height > 0;
            bool horizontalTb = !hasTb || snap.TaskbarRect.Width >= snap.TaskbarRect.Height;
            bool topTb = hasTb && horizontalTb && (snap.TaskbarRect.Top + snap.TaskbarRect.Height / 2) < (bounds.Top + bounds.Height / 2);
            bool leftTb = hasTb && !horizontalTb && (snap.TaskbarRect.Left + snap.TaskbarRect.Width / 2) < (bounds.Left + bounds.Width / 2);
            bool rightTb = hasTb && !horizontalTb && !leftTb;

            int tbH = hasTb ? snap.TaskbarRect.Height : S(48);
            int tbW = hasTb ? snap.TaskbarRect.Width : S(48);
            int unhiddenTbTop = Math.Min(hasTb ? snap.TaskbarRect.Top : (bounds.Bottom - tbH), bounds.Bottom - tbH);
            int unhiddenTbBottom = Math.Max(hasTb ? snap.TaskbarRect.Bottom : (bounds.Top + tbH), bounds.Top + tbH);
            int unhiddenTbLeft = Math.Min(hasTb ? snap.TaskbarRect.Left : (bounds.Right - tbW), bounds.Right - tbW);
            int unhiddenTbRight = Math.Max(hasTb ? snap.TaskbarRect.Right : (bounds.Left + tbW), bounds.Left + tbW);

            int x;
            int y;

            if (snap.HasOverflow)
            {
                Rectangle ov = snap.OverflowRect;
                if (topTb)
                {
                    int extGap = Math.Max(0, ov.Top - unhiddenTbBottom);
                    if (!snap.IsXamlIsland && extGap == 0) extGap = S(12);
                    x = ov.Left + (ov.Width - Width) / 2;
                    y = ov.Bottom + extGap;
                }
                else if (leftTb)
                {
                    int extGap = Math.Max(0, ov.Left - unhiddenTbRight);
                    if (!snap.IsXamlIsland && extGap == 0) extGap = S(12);
                    x = ov.Right + extGap;
                    y = ov.Top + (ov.Height - Height) / 2;
                }
                else if (rightTb)
                {
                    int extGap = Math.Max(0, unhiddenTbLeft - ov.Right);
                    if (!snap.IsXamlIsland && extGap == 0) extGap = S(12);
                    x = ov.Left - extGap - Width;
                    y = ov.Top + (ov.Height - Height) / 2;
                }
                else
                {
                    // Bottom taskbar (normal or auto-hide):
                    // Windows 11 TopLevelWindowForOverflowXamlIsland includes a symmetric internal XAML margin (~12 DIPs)
                    // on all 4 sides of ov, with ov.Bottom == unhiddenTbTop (extGap == 0).
                    // Placing our bottom edge at ov.Top - extGap makes the visual distance above the "Show hidden icons"
                    // box identical to the visual distance between the "Show hidden icons" box and the taskbar,
                    // and centers horizontally over the "Show hidden icons" box independent of cursor position.
                    int extGap = Math.Max(0, unhiddenTbTop - ov.Bottom);
                    if (!snap.IsXamlIsland && extGap == 0) extGap = S(12);
                    x = ov.Left + (ov.Width - Width) / 2;
                    y = ov.Top - extGap - Height;
                }
            }
            else
            {
                int fixedGap = S(12);
                if (topTb)
                {
                    x = snap.ClickPoint.X - Width / 2;
                    y = unhiddenTbBottom + fixedGap;
                }
                else if (leftTb)
                {
                    x = unhiddenTbRight + fixedGap;
                    y = snap.ClickPoint.Y - Height / 2;
                }
                else if (rightTb)
                {
                    x = unhiddenTbLeft - fixedGap - Width;
                    y = snap.ClickPoint.Y - Height / 2;
                }
                else
                {
                    x = snap.ClickPoint.X - Width / 2;
                    y = unhiddenTbTop - fixedGap - Height;
                }
            }

            int edgePad = S(8);
            if (x + Width > bounds.Right - edgePad) x = bounds.Right - Width - edgePad;
            if (x < bounds.Left + edgePad) x = bounds.Left + edgePad;
            if (y + Height > bounds.Bottom - edgePad) y = bounds.Bottom - Height - edgePad;
            if (y < bounds.Top + edgePad) y = bounds.Top + edgePad;

            return new Point(x, y);
        }

        public void ShowAtTray()
        {
            ShowAtTray(TrayPlacementSnapshot.Capture(false));
        }

        public void ShowAtTray(TrayPlacementSnapshot snap)
        {
            if (snap == null) snap = TrayPlacementSnapshot.Capture(false);
            Point refPt = snap.HasOverflow
                ? new Point(snap.OverflowRect.Left + snap.OverflowRect.Width / 2, snap.OverflowRect.Top + snap.OverflowRect.Height / 2)
                : snap.ClickPoint;

            RebuildLayout(refPt);
            Location = ComputeAnchoredLocation(snap);
            _isDragging = false;
            _pressedCloseHeader = false;
            _hoverRowIndex = -1;
            _hoverHeaderClose = false;
            _hoverFooter = 0;

            if (!Visible)
            {
                Show();
            }
            ForceActivateFlyout();
            Invalidate();
        }

        private void ForceActivateFlyout()
        {
            IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
            uint currentThread = NativeMethods.GetCurrentThreadId();
            uint dummyPid;
            uint fgThread = fgHwnd != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fgHwnd, out dummyPid) : 0;
            bool attached = false;
            try
            {
                if (fgThread != 0 && fgThread != currentThread)
                {
                    attached = NativeMethods.AttachThreadInput(currentThread, fgThread, true);
                }
                NativeMethods.BringWindowToTop(Handle);
                NativeMethods.SetForegroundWindow(Handle);
                Activate();
            }
            finally
            {
                if (attached) NativeMethods.AttachThreadInput(currentThread, fgThread, false);
            }
        }

        private void OnMouseDownHandler(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            if (_closeHeaderRect.Contains(e.Location))
            {
                _pressedCloseHeader = true;
                _isDragging = false;
                return;
            }

            _pressedCloseHeader = false;
            if (_headerDragRect.Contains(e.Location))
            {
                _isDragging = true;
                _dragStartCursor = Cursor.Position;
                _dragStartLocation = Location;
                Capture = true;
            }
        }

        private void OnMouseMoveHandler(object sender, MouseEventArgs e)
        {
            if (_isDragging)
            {
                if ((Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _isDragging = false;
                    if (Capture) Capture = false;
                    return;
                }

                Point cur = Cursor.Position;
                int nx = _dragStartLocation.X + (cur.X - _dragStartCursor.X);
                int ny = _dragStartLocation.Y + (cur.Y - _dragStartCursor.Y);
                if (nx != Left || ny != Top)
                {
                    Location = new Point(nx, ny);
                }
                return;
            }

            int newRow = -1;
            int newFooter = 0;
            bool newHeaderClose = _closeHeaderRect.Contains(e.Location);

            if (!newHeaderClose)
            {
                if (_pauseRect.Contains(e.Location))
                {
                    newFooter = 1;
                }
                else if (_exitRect.Contains(e.Location))
                {
                    newFooter = 2;
                }
                else
                {
                    for (int i = 0; i < _rows.Count; i++)
                    {
                        MenuRow r = _rows[i];
                        if (r.OnClick != null && r.Bounds.Contains(e.Location))
                        {
                            newRow = i;
                            break;
                        }
                    }
                }
            }

            if (newRow != _hoverRowIndex || newFooter != _hoverFooter || newHeaderClose != _hoverHeaderClose)
            {
                _hoverRowIndex = newRow;
                _hoverFooter = newFooter;
                _hoverHeaderClose = newHeaderClose;
                Cursor = (newRow >= 0 || newFooter > 0 || newHeaderClose) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        private void OnMouseUpHandler(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            if (_isDragging)
            {
                _isDragging = false;
                if (Capture) Capture = false;
                return;
            }

            if (_pressedCloseHeader)
            {
                _pressedCloseHeader = false;
                if (_closeHeaderRect.Contains(e.Location))
                {
                    DismissFlyout(true);
                }
                return;
            }

            if (_closeHeaderRect.Contains(e.Location) || _headerDragRect.Contains(e.Location))
            {
                return;
            }

            if (_pauseRect.Contains(e.Location))
            {
                _settings.Paused = !_settings.Paused;
                _settings.Save();
                _onChanged();
                RebuildLayout();
                Invalidate();
                return;
            }

            if (_exitRect.Contains(e.Location))
            {
                DismissFlyout(true);
                _onExit();
                return;
            }

            for (int i = 0; i < _rows.Count; i++)
            {
                MenuRow r = _rows[i];
                if (r.OnClick != null && r.Bounds.Contains(e.Location))
                {
                    r.OnClick();
                    return;
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Subtle 1px outer frame (in case DWM border isn't visible on older builds)
            using (Pen borderPen = new Pen(_border, 1f))
            {
                g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            }

            using (Font headerFont = new Font("Segoe UI Semibold", 9.5f))
            using (Font sectionFont = new Font("Segoe UI Semibold", 8.2f))
            using (Font itemFont = new Font("Segoe UI", 9f))
            using (Font itemBoldFont = new Font("Segoe UI Semibold", 9f))
            using (Font badgeFont = new Font("Segoe UI Semibold", 8f))
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    MenuRow r = _rows[i];
                    if (r.Kind == RowKind.Header)
                    {
                        TextRenderer.DrawText(g, r.Label, headerFont,
                            new Rectangle(r.Bounds.X + S(8), r.Bounds.Y, r.Bounds.Width - S(96), r.Bounds.Height),
                            _fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

                        string badgeText = _settings.Paused ? "Paused" : "Active";
                        Color badgeFg = _settings.Paused ? _warning : _success;
                        Size badgeSz = TextRenderer.MeasureText(badgeText, badgeFont);
                        Rectangle badgeRect = new Rectangle(
                            _closeHeaderRect.Left - badgeSz.Width - S(14),
                            r.Bounds.Y + (r.Bounds.Height - S(20)) / 2,
                            badgeSz.Width + S(8),
                            S(20)
                        );
                        FillRoundedRect(g, _surface, badgeRect, S(5));
                        TextRenderer.DrawText(g, badgeText, badgeFont, badgeRect, badgeFg,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

                        // Subtle top-right close flyout button (hides menu, keeps app running in tray)
                        if (_hoverHeaderClose)
                        {
                            FillRoundedRect(g, _hover, _closeHeaderRect, S(5));
                        }
                        using (Pen closePen = new Pen(_hoverHeaderClose ? _fg : _muted, Math.Max(1.4f, 1.4f * _scale)))
                        {
                            closePen.StartCap = LineCap.Round;
                            closePen.EndCap = LineCap.Round;
                            float pad = _closeHeaderRect.Width * 0.30f;
                            g.DrawLine(closePen, _closeHeaderRect.X + pad, _closeHeaderRect.Y + pad, _closeHeaderRect.Right - pad, _closeHeaderRect.Bottom - pad);
                            g.DrawLine(closePen, _closeHeaderRect.Right - pad, _closeHeaderRect.Y + pad, _closeHeaderRect.X + pad, _closeHeaderRect.Bottom - pad);
                        }
                    }
                    else if (r.Kind == RowKind.Separator)
                    {
                        int midY = r.Bounds.Y + r.Bounds.Height / 2;
                        using (Pen sep = new Pen(_border, 1f))
                        {
                            g.DrawLine(sep, r.Bounds.X + S(4), midY, r.Bounds.Right - S(4), midY);
                        }
                    }
                    else if (r.Kind == RowKind.Section)
                    {
                        TextRenderer.DrawText(g, r.Label, sectionFont,
                            new Rectangle(r.Bounds.X + S(8), r.Bounds.Y, r.Bounds.Width - S(8), r.Bounds.Height),
                            _muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                    }
                    else if (r.Kind == RowKind.AppRadio || r.Kind == RowKind.CustomRadio || r.Kind == RowKind.ModeRadio || r.Kind == RowKind.KeyRadio)
                    {
                        if (r.Enabled)
                        {
                            if (i == _hoverRowIndex)
                            {
                                FillRoundedRect(g, _hover, r.Bounds, S(6));
                            }
                            else if (r.Checked)
                            {
                                FillRoundedRect(g, _surface, r.Bounds, S(6));
                            }
                        }

                        int d = S(14);
                        int rx = r.Bounds.X + S(9);
                        int ry = r.Bounds.Y + (r.Bounds.Height - d) / 2;
                        DrawRadio(g, rx, ry, d, r.Checked, r.Enabled);

                        Font rowFont = (r.Enabled && r.Checked) ? itemBoldFont : itemFont;
                        int textX = rx + d + S(9);
                        int glyphReserve = r.ShowMenuKeyGlyph ? S(22) : 0;
                        Rectangle labelRect = new Rectangle(textX, r.Bounds.Y, r.Bounds.Width - (d + S(24) + glyphReserve), r.Bounds.Height);
                        TextRenderer.DrawText(g, r.Label, rowFont, labelRect,
                            r.Enabled ? _fg : _disabled, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

                        if (r.ShowMenuKeyGlyph)
                        {
                            Size measured = TextRenderer.MeasureText(g, r.Label, rowFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
                            int glyphSz = S(14);
                            int gx = Math.Min(r.Bounds.Right - glyphSz - S(8), textX + measured.Width + S(6));
                            int gy = r.Bounds.Y + (r.Bounds.Height - glyphSz) / 2;
                            DrawMenuKeyGlyph(g, gx, gy, glyphSz);
                        }
                    }
                    else if (r.Kind == RowKind.Checkbox)
                    {
                        if (i == _hoverRowIndex)
                        {
                            FillRoundedRect(g, _hover, r.Bounds, S(6));
                        }

                        int d = S(14);
                        int rx = r.Bounds.X + S(9);
                        int ry = r.Bounds.Y + (r.Bounds.Height - d) / 2;
                        DrawCheckbox(g, rx, ry, d, r.Checked);

                        TextRenderer.DrawText(g, r.Label, itemFont,
                            new Rectangle(rx + d + S(9), r.Bounds.Y, r.Bounds.Width - (d + S(24)), r.Bounds.Height),
                            _fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                    }
                    else if (r.Kind == RowKind.FooterButtons)
                    {
                        DrawFooterButton(g, _pauseRect, _hoverFooter == 1, itemBoldFont, _settings.Paused ? "Resume" : "Pause", true, _settings.Paused);
                        DrawFooterButton(g, _exitRect, _hoverFooter == 2, itemBoldFont, "Exit", false, false);
                    }
                }
            }
        }

        private void DrawRadio(Graphics g, int x, int y, int d, bool isChecked, bool isEnabled)
        {
            Color ringColor = !isEnabled ? _disabled : (isChecked ? _accent : _muted);
            using (Pen ring = new Pen(ringColor, Math.Max(1.3f, 1.3f * _scale)))
            {
                g.DrawEllipse(ring, x, y, d, d);
            }
            if (isChecked && isEnabled)
            {
                float inner = d * 0.52f;
                float off = (d - inner) / 2f;
                using (SolidBrush dot = new SolidBrush(_accent))
                {
                    g.FillEllipse(dot, x + off, y + off, inner, inner);
                }
            }
        }

        private void DrawMenuKeyGlyph(Graphics g, int x, int y, int sz)
        {
            int boxW = Math.Max(9, (int)Math.Round(sz * 0.78));
            int boxH = Math.Max(10, (int)Math.Round(sz * 0.90));
            int ox = x + (sz - boxW) / 2;
            int oy = y + (sz - boxH) / 2;
            float stroke = Math.Max(1.25f, 1.25f * _scale);

            DrawRoundedRectBorder(g, _muted, new Rectangle(ox, oy, boxW, boxH), Math.Max(2, S(2)), stroke);

            using (Pen linePen = new Pen(_muted, stroke))
            {
                linePen.StartCap = LineCap.Round;
                linePen.EndCap = LineCap.Round;
                float lx1 = ox + boxW * 0.26f;
                float lx2 = ox + boxW * 0.74f - 1f;
                float ly1 = oy + (boxH - 1f) * 0.30f;
                float ly2 = oy + (boxH - 1f) * 0.50f;
                float ly3 = oy + (boxH - 1f) * 0.70f;
                g.DrawLine(linePen, lx1, ly1, lx2, ly1);
                g.DrawLine(linePen, lx1, ly2, lx2, ly2);
                g.DrawLine(linePen, lx1, ly3, lx2, ly3);
            }
        }

        private void DrawCheckbox(Graphics g, int x, int y, int d, bool isChecked)
        {
            Rectangle rect = new Rectangle(x, y, d, d);
            if (isChecked)
            {
                FillRoundedRect(g, _accent, rect, S(3));
                using (Pen checkPen = new Pen(Color.White, Math.Max(1.7f, 1.7f * _scale)))
                {
                    checkPen.StartCap = LineCap.Round;
                    checkPen.EndCap = LineCap.Round;
                    checkPen.LineJoin = LineJoin.Round;
                    PointF p1 = new PointF(x + d * 0.22f, y + d * 0.52f);
                    PointF p2 = new PointF(x + d * 0.43f, y + d * 0.74f);
                    PointF p3 = new PointF(x + d * 0.78f, y + d * 0.30f);
                    g.DrawLines(checkPen, new[] { p1, p2, p3 });
                }
            }
            else
            {
                DrawRoundedRectBorder(g, _muted, rect, S(3), Math.Max(1.2f, 1.2f * _scale));
            }
        }

        private void DrawFooterButton(Graphics g, Rectangle rect, bool hovered, Font font, string label, bool isPause, bool isPausedState)
        {
            FillRoundedRect(g, hovered ? _hover : _surface, rect, S(7));
            DrawRoundedRectBorder(g, _border, rect, S(7), 1f);

            int iconSize = S(10);
            int gap = isPause ? S(6) : S(4);
            Size textSize = TextRenderer.MeasureText(g, label, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int totalW = iconSize + gap + textSize.Width;

            // Optically center Pause & Exit inside each button
            int opticalShift = isPause ? 0 : -S(1);
            int startX = rect.X + (rect.Width - totalW) / 2 + opticalShift;
            int iconY = rect.Y + (rect.Height - iconSize) / 2;

            if (isPause)
            {
                using (SolidBrush b = new SolidBrush(_fg))
                {
                    if (isPausedState)
                    {
                        PointF[] tri = new[]
                        {
                            new PointF(startX + iconSize * 0.2f, iconY + iconSize * 0.12f),
                            new PointF(startX + iconSize * 0.9f, iconY + iconSize * 0.5f),
                            new PointF(startX + iconSize * 0.2f, iconY + iconSize * 0.88f)
                        };
                        g.FillPolygon(b, tri);
                    }
                    else
                    {
                        float barW = Math.Max(2f, iconSize * 0.26f);
                        float barH = iconSize * 0.78f;
                        float top = iconY + (iconSize - barH) / 2f;
                        g.FillRectangle(b, startX + iconSize * 0.16f, top, barW, barH);
                        g.FillRectangle(b, startX + iconSize * 0.58f, top, barW, barH);
                    }
                }
            }
            else
            {
                using (Pen xPen = new Pen(_danger, Math.Max(1.8f, 1.8f * _scale)))
                {
                    xPen.StartCap = LineCap.Round;
                    xPen.EndCap = LineCap.Round;
                    float pad = iconSize * 0.14f;
                    g.DrawLine(xPen, startX + pad, iconY + pad, startX + iconSize - pad, iconY + iconSize - pad);
                    g.DrawLine(xPen, startX + iconSize - pad, iconY + pad, startX + pad, iconY + iconSize - pad);
                }
            }

            Rectangle textRect = new Rectangle(startX + iconSize + gap, rect.Y, textSize.Width + S(4), rect.Height);
            TextRenderer.DrawText(g, label, font, textRect, _fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }

        private static GraphicsPath CreateRoundedPath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void FillRoundedRect(Graphics g, Color color, Rectangle rect, int radius)
        {
            using (GraphicsPath path = CreateRoundedPath(rect, radius))
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
            }
        }

        private static void DrawRoundedRectBorder(Graphics g, Color color, Rectangle rect, int radius, float width)
        {
            Rectangle r = new Rectangle(rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
            using (GraphicsPath path = CreateRoundedPath(r, radius))
            using (Pen pen = new Pen(color, width))
            {
                g.DrawPath(pen, path);
            }
        }
    }

    internal static class IconFactory
    {
        public static Icon CreateSparkleIcon(bool lightTaskbar, bool paused)
        {
            int size = 32;
            using (Bitmap bmp = new Bitmap(size, size))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Color color;
                if (paused)
                {
                    color = Color.FromArgb(140, 140, 140);
                }
                else
                {
                    color = lightTaskbar ? Color.FromArgb(24, 24, 24) : Color.FromArgb(245, 245, 245);
                }

                // Clean 4-point AI sparkle glyph
                float c = size / 2f;
                float rOuter = size * 0.44f;
                float rInner = size * 0.13f;

                PointF[] pts = new[]
                {
                    new PointF(c, c - rOuter),
                    new PointF(c + rInner, c - rInner),
                    new PointF(c + rOuter, c),
                    new PointF(c + rInner, c + rInner),
                    new PointF(c, c + rOuter),
                    new PointF(c - rInner, c + rInner),
                    new PointF(c - rOuter, c),
                    new PointF(c - rInner, c - rInner)
                };

                using (SolidBrush brush = new SolidBrush(color))
                {
                    g.FillPolygon(brush, pts);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }
    }

    internal sealed class TrayAppContext : ApplicationContext
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int VK_F23 = 0x86;
        private const int VK_APPS = 0x5D;
        private const int WM_TOGGLE_TARGET = 0x8001;
        private const int WM_REHOOK = 0x8002;
        private const int WM_REFRESH_VISUALS = 0x8003;

        private readonly List<AppPreset> _presets;
        private readonly UserSettings _settings;
        private readonly NotifyIcon _trayIcon;
        private readonly TrayFlyoutForm _flyout;
        private readonly HookMessageWindow _msgWindow;
        private readonly NativeMethods.LowLevelKeyboardProc _hookProc;
        private IntPtr _hookId;
        private bool _f23Down;
        private bool _appsDown;
        private int _lastTriggerTick;
        private int _toggleInFlight;
        private TrayPlacementSnapshot _pendingPlacement;
        private Icon _currentIcon;

        public TrayAppContext(List<AppPreset> presets, UserSettings settings)
        {
            _presets = presets;
            _settings = settings;

            _msgWindow = new HookMessageWindow(OnCopilotKeyTriggered, ReinstallHook, UpdateTrayVisuals);
            _flyout = new TrayFlyoutForm(_settings, _presets, UpdateTrayVisuals, ExitApp);

            _trayIcon = new NotifyIcon();
            _trayIcon.Visible = true;
            _trayIcon.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right)
                {
                    _pendingPlacement = TrayPlacementSnapshot.Capture(true);
                }
            };
            _trayIcon.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right)
                {
                    TrayPlacementSnapshot snap = _pendingPlacement ?? TrayPlacementSnapshot.Capture(true);
                    _pendingPlacement = null;
                    if (!snap.HasOverflow)
                    {
                        TrayPlacementSnapshot cached = TrayPlacementSnapshot.Capture(false);
                        if (cached.HasOverflow && cached.OverflowRect.Contains(snap.ClickPoint))
                        {
                            snap = cached;
                        }
                    }
                    _flyout.ShowAtTray(snap);
                }
            };

            UpdateTrayVisuals();

            _hookProc = HookCallback;
            InstallHook();

            // Self-heal low-level keyboard hook after laptop sleep/hibernate/standby & refresh icon on OS dark/light theme changes
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }

        private void InstallHook()
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                _hookId = NativeMethods.SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, NativeMethods.GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        private void ReinstallHook()
        {
            try
            {
                if (_hookId != IntPtr.Zero)
                {
                    NativeMethods.UnhookWindowsHookEx(_hookId);
                    _hookId = IntPtr.Zero;
                }
                _f23Down = false;
                _appsDown = false;
                Interlocked.Exchange(ref _toggleInFlight, 0);
                InstallHook();
            }
            catch { }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume && _msgWindow != null && _msgWindow.Handle != IntPtr.Zero)
            {
                NativeMethods.PostMessage(_msgWindow.Handle, WM_REHOOK, IntPtr.Zero, IntPtr.Zero);
            }
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_msgWindow != null && _msgWindow.Handle != IntPtr.Zero)
            {
                NativeMethods.PostMessage(_msgWindow.Handle, WM_REFRESH_VISUALS, IntPtr.Zero, IntPtr.Zero);
            }
        }

        private void UpdateTrayVisuals()
        {
            string targetName = GetTargetDisplayName();
            string keyPrefix = "Copilot Key";
            if (_settings.KeyBinding == KeyBindingMode.MenuOnly)
            {
                keyPrefix = "Menu Key";
            }
            else if (_settings.KeyBinding == KeyBindingMode.CopilotAndMenu)
            {
                keyPrefix = "Copilot/Menu Key";
            }

            string tip = _settings.Paused
                ? keyPrefix + " → Paused"
                : keyPrefix + " → " + targetName;
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            _trayIcon.Text = tip;

            Icon newIcon = IconFactory.CreateSparkleIcon(ThemeHelper.IsLightTaskbarTheme(), _settings.Paused);
            Icon oldIcon = _currentIcon;
            _currentIcon = newIcon;
            _trayIcon.Icon = newIcon;
            if (oldIcon != null) oldIcon.Dispose();
        }

        private string GetTargetDisplayName()
        {
            if (_settings.SelectedId == "custom")
            {
                if (AppLauncher.IsSafeExePath(_settings.CustomTarget))
                {
                    return Path.GetFileNameWithoutExtension(_settings.CustomTarget);
                }
                if (AppLauncher.IsSafeHttpUrl(_settings.CustomTarget))
                {
                    Uri u;
                    if (Uri.TryCreate(_settings.CustomTarget, UriKind.Absolute, out u)) return u.Host;
                }
                return "Custom";
            }
            AppPreset p = _presets.Find(delegate(AppPreset x) { return x.Id == _settings.SelectedId; });
            return p != null ? p.Name : "AI";
        }

        internal static bool ShouldInterceptKey(uint vkCode, KeyBindingMode binding)
        {
            if (vkCode == VK_F23)
            {
                return binding == KeyBindingMode.CopilotOnly || binding == KeyBindingMode.CopilotAndMenu;
            }
            if (vkCode == VK_APPS)
            {
                return binding == KeyBindingMode.MenuOnly || binding == KeyBindingMode.CopilotAndMenu;
            }
            return false;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                NativeMethods.KBDLLHOOKSTRUCT kbd = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                // Strictly inspect only VK_F23 (Copilot key) and VK_APPS (Menu / Application key).
                // CopilotKeyToAI never emits either key itself, so there is zero re-entrancy risk.
                if (kbd.vkCode == VK_F23 || kbd.vkCode == VK_APPS)
                {
                    bool isF23 = kbd.vkCode == VK_F23;
                    bool enabledForKey = !_settings.Paused && ShouldInterceptKey(kbd.vkCode, _settings.KeyBinding);
                    int msg = wParam.ToInt32();

                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        if (!enabledForKey)
                        {
                            return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
                        }

                        int now = Environment.TickCount;
                        int elapsed = unchecked(now - _lastTriggerTick);
                        bool wasDown = isF23 ? _f23Down : _appsDown;
                        // Auto-reset if a KEYUP was ever lost (e.g. UAC, lock screen, sleep)
                        if (wasDown && elapsed > 800)
                        {
                            wasDown = false;
                            if (isF23) _f23Down = false; else _appsDown = false;
                        }
                        if (!wasDown && elapsed > 280)
                        {
                            if (isF23) _f23Down = true; else _appsDown = true;
                            _lastTriggerTick = now;
                            NativeMethods.PostMessage(_msgWindow.Handle, WM_TOGGLE_TARGET, IntPtr.Zero, IntPtr.Zero);
                        }
                        return (IntPtr)1;
                    }
                    else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                    {
                        bool wasDown = isF23 ? _f23Down : _appsDown;
                        if (isF23) _f23Down = false; else _appsDown = false;
                        if (enabledForKey || wasDown)
                        {
                            // Swallow KEYUP too (essential for VK_APPS, where Windows spawns WM_CONTEXTMENU on KEYUP)
                            return (IntPtr)1;
                        }
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private void OnCopilotKeyTriggered()
        {
            // Dispatch off the UI/hook thread so WH_KEYBOARD_LL can NEVER block or miss a KEYUP event
            if (Interlocked.CompareExchange(ref _toggleInFlight, 1, 0) != 0)
            {
                return;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Thread.Sleep(30); // Let hardware LWin+LShift release cleanly before focusing target window
                    AppLauncher.Toggle(_settings, _presets);
                }
                finally
                {
                    Interlocked.Exchange(ref _toggleInFlight, 0);
                }
            });
        }

        private void ExitApp()
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

            if (_hookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            if (_currentIcon != null) _currentIcon.Dispose();
            _flyout.Dispose();
            _msgWindow.DestroyHandle();
            ExitThread();
        }

        private sealed class HookMessageWindow : NativeWindow
        {
            private readonly Action _onToggle;
            private readonly Action _onRehook;
            private readonly Action _onRefreshVisuals;

            public HookMessageWindow(Action onToggle, Action onRehook, Action onRefreshVisuals)
            {
                _onToggle = onToggle;
                _onRehook = onRehook;
                _onRefreshVisuals = onRefreshVisuals;
                CreateHandle(new CreateParams());
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_TOGGLE_TARGET)
                {
                    _onToggle();
                    return;
                }
                if (m.Msg == WM_REHOOK)
                {
                    _onRehook();
                    return;
                }
                if (m.Msg == WM_REFRESH_VISUALS)
                {
                    _onRefreshVisuals();
                    return;
                }
                base.WndProc(ref m);
            }
        }
    }

    internal static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("user32.dll")]
        public static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }

    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Enable Per-Monitor DPI Awareness V2 for razor-sharp rendering on high-DPI / OLED displays
            try
            {
                if (!NativeMethods.SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    NativeMethods.SetProcessDPIAware();
                }
            }
            catch
            {
                try { NativeMethods.SetProcessDPIAware(); } catch { }
            }

            List<AppPreset> presets = AppCatalog.Build();
            UserSettings settings = UserSettings.Load(presets);

            foreach (string arg in args)
            {
                if (string.Equals(arg, "--toggle", StringComparison.OrdinalIgnoreCase))
                {
                    AppLauncher.Toggle(settings, presets);
                    return;
                }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\CopilotKeyToAI_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayAppContext(presets, settings));
            }
        }
    }
}
