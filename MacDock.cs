using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;
using MediaPoint = System.Windows.Point;
using Path = System.IO.Path;

namespace DesktopGlassBox
{
    enum DockHideMode
    {
        IntelliHide = 0,
        AlwaysVisible = 1,
        AlwaysAutoHide = 2
    }

    class DockPinEntry
    {
        public string Id;
        public string Name;
        public string Target;          // .lnk / .exe / shell:::... / shell:AppsFolder\... / action:taskview
        public string MatchKey;        // Process name or special token
        public string CustomIcon;      // Optional explicit png/ico path
        public string ResolvedExePath; // Resolved full .exe path for exact matching (separates OCS Chrome from system Chrome!)
    }

    class RunningAppGroup
    {
        public string Key;
        public string ProcessName;
        public string ExePath;
        public string DisplayName;
        public string UwpAumid = null;
        public List<IntPtr> Hwnds = new List<IntPtr>();
        public IntPtr PrimaryHwnd;
        public bool IsForeground;
    }

    static class DockConfigStore
    {
        private static string PinsPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dock_pins.txt"); } }

        public static List<DockPinEntry> LoadOrCreateDefaultPins()
        {
            if (File.Exists(PinsPath))
            {
                var list = new List<DockPinEntry>();
                try
                {
                    foreach (var raw in File.ReadAllLines(PinsPath, Encoding.UTF8))
                    {
                        var line = raw.Trim();
                        if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                        var parts = line.Split('|');
                        if (parts.Length >= 3)
                        {
                            string tgt = parts[2].Trim();
                            list.Add(new DockPinEntry
                            {
                                Id = parts[0].Trim(),
                                Name = parts[1].Trim(),
                                Target = tgt,
                                MatchKey = parts.Length >= 4 ? parts[3].Trim() : "",
                                CustomIcon = parts.Length >= 5 ? parts[4].Trim() : "",
                                ResolvedExePath = DockWin32.ResolveShortcutTarget(tgt)
                            });
                        }
                    }
                    if (list.Count > 0) return list;
                }
                catch { }
            }

            var defaults = BuildDefaultPins();
            foreach (var p in defaults) p.ResolvedExePath = DockWin32.ResolveShortcutTarget(p.Target);
            SavePins(defaults);
            return defaults;
        }

        public static void SavePins(List<DockPinEntry> pins)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# DesktopGlassBox macOS Liquid-Glass Dock Pinned Apps");
                sb.AppendLine("# Format: Id|DisplayName|Target|MatchKey|OptionalIconPath");
                foreach (var p in pins)
                {
                    sb.AppendLine(string.Format("{0}|{1}|{2}|{3}|{4}",
                        San(p.Id), San(p.Name), San(p.Target), San(p.MatchKey), San(p.CustomIcon)));
                }
                File.WriteAllText(PinsPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        private static string San(string s) { return (s ?? "").Replace("|", "").Trim(); }

        private static List<DockPinEntry> BuildDefaultPins()
        {
            var pins = new List<DockPinEntry>();

            pins.Add(new DockPinEntry
            {
                Id = "pin_taskview",
                Name = "桌面切换",
                Target = "action:taskview",
                MatchKey = "action:taskview"
            });

            pins.Add(new DockPinEntry
            {
                Id = "pin_explorer",
                Name = "此电脑",
                Target = "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}",
                MatchKey = "explorer_folder"
            });

            string chromeTarget = FirstExisting(
                @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Google Chrome.lnk",
                @"C:\Users\Public\Desktop\Google Chrome.lnk",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe");
            if (!string.IsNullOrEmpty(chromeTarget))
            {
                pins.Add(new DockPinEntry
                {
                    Id = "pin_chrome",
                    Name = "Google Chrome",
                    Target = chromeTarget,
                    MatchKey = "chrome"
                });
            }

            string edgeTarget = FirstExisting(
                @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Microsoft Edge.lnk",
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe");
            if (!string.IsNullOrEmpty(edgeTarget))
            {
                pins.Add(new DockPinEntry
                {
                    Id = "pin_edge",
                    Name = "Microsoft Edge",
                    Target = edgeTarget,
                    MatchKey = "msedge"
                });
            }

            return pins;
        }

        private static string FirstExisting(params string[] paths)
        {
            foreach (var p in paths)
            {
                if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
            }
            return null;
        }
    }

    static class DockIconLoader
    {
        private static readonly Dictionary<string, BitmapSource> _cache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx; public int cy; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
        private static extern IntPtr GetClassLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        private const uint WM_GETICON = 0x007F;
        private const int GCLP_HICON = -14;
        private const int GCLP_HICONSM = -34;
        private static Guid IID_IShellItemImageFactory = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");

        public static BitmapSource LoadForPath(string target, string customIconPath)
        {
            string key = (customIconPath ?? "") + "|" + (target ?? "");
            BitmapSource cached;
            if (_cache.TryGetValue(key, out cached) && cached != null) return cached;

            BitmapSource result = null;

            if (!string.IsNullOrEmpty(customIconPath) && File.Exists(customIconPath))
                result = LoadImageFile(customIconPath);

            if (result == null && !string.IsNullOrEmpty(target) &&
                target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                result = ExtractViaShellItemImageFactory(target, 96);

            if (result == null && !string.IsNullOrEmpty(target))
                result = IconHelper.ExtractWpfIcon(target, 96);

            if (result != null) _cache[key] = result;
            return result;
        }

        public static BitmapSource LoadForRunningWindow(IntPtr hwnd, string exePath, string uwpAumid)
        {
            string key = "run|" + (uwpAumid ?? "") + "|" + (exePath ?? hwnd.ToString());
            BitmapSource cached;
            if (_cache.TryGetValue(key, out cached) && cached != null) return cached;

            BitmapSource result = null;

            if (!string.IsNullOrEmpty(uwpAumid))
                result = ExtractViaShellItemImageFactory(@"shell:AppsFolder\" + uwpAumid, 96);

            if (result == null && !string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                result = IconHelper.ExtractWpfIcon(exePath, 96);

            if (result == null && hwnd != IntPtr.Zero)
                result = ExtractFromHwnd(hwnd);

            if (result != null) _cache[key] = result;
            return result;
        }

        private static BitmapSource LoadImageFile(string filePath)
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 96;
                bi.UriSource = new Uri(filePath, UriKind.Absolute);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        private static BitmapSource ExtractViaShellItemImageFactory(string parsingName, int size)
        {
            try
            {
                IShellItemImageFactory factory;
                Guid iid = IID_IShellItemImageFactory;
                if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out factory) == 0 && factory != null)
                {
                    try
                    {
                        IntPtr hbm;
                        int hr = factory.GetImage(new SIZE { cx = size, cy = size }, 0x05, out hbm);
                        if (hr != 0 || hbm == IntPtr.Zero)
                            hr = factory.GetImage(new SIZE { cx = size, cy = size }, 0x01, out hbm);
                        if (hr == 0 && hbm != IntPtr.Zero)
                        {
                            try
                            {
                                var bs = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                                bs.Freeze();
                                return bs;
                            }
                            finally { DeleteObject(hbm); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(factory); }
                }
            }
            catch { }
            return null;
        }

        private static BitmapSource ExtractFromHwnd(IntPtr hwnd)
        {
            try
            {
                IntPtr hIcon = IntPtr.Zero;
                SendMessageTimeout(hwnd, WM_GETICON, (IntPtr)2, IntPtr.Zero, 2, 80, out hIcon);
                IntPtr bigIcon = IntPtr.Zero;
                SendMessageTimeout(hwnd, WM_GETICON, (IntPtr)1, IntPtr.Zero, 2, 80, out bigIcon);
                if (bigIcon != IntPtr.Zero) hIcon = bigIcon;
                if (hIcon == IntPtr.Zero) hIcon = GetClassLongPtr64(hwnd, GCLP_HICON);
                if (hIcon == IntPtr.Zero) hIcon = GetClassLongPtr64(hwnd, GCLP_HICONSM);
                if (hIcon != IntPtr.Zero)
                {
                    var bs = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    return bs;
                }
            }
            catch { }
            return null;
        }
    }

    static class DockWin32
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_APPWINDOW = 0x00040000;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint DWMWA_CLOAKED = 14;
        public const uint DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public const uint GW_OWNER = 4;
        public const int SW_HIDE = 0;
        public const int SW_SHOW = 5;
        public const int SW_MINIMIZE = 6;
        public const int SW_RESTORE = 9;
        public const uint WM_CLOSE = 0x0010;
        public const uint ABM_GETSTATE = 0x00000004;
        public const uint ABM_SETSTATE = 0x0000000A;
        public const int ABS_AUTOHIDE = 0x0000001;

        public const byte VK_LBUTTON = 0x01;
        public const byte VK_LWIN = 0x5B;
        public const byte VK_CONTROL = 0x11;
        public const byte VK_TAB = 0x09;
        public const byte VK_D = 0x44;
        public const byte VK_LEFT = 0x25;
        public const byte VK_RIGHT = 0x27;
        public const uint KEYEVENTF_KEYUP = 0x0002;

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int maxCount);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);
        [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, uint dwAttribute, out int pvAttribute, int cbAttribute);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, uint dwAttribute, out RECT pvAttribute, int cbAttribute);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr hObject);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);
        [DllImport("shell32.dll")] public static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        public static string GetWindowTitleSafe(IntPtr hwnd, string fallback)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return fallback ?? "";
            try
            {
                int len = GetWindowTextLength(hwnd);
                if (len <= 0) return fallback ?? "";
                var sb = new StringBuilder(Math.Min(len + 2, 512));
                GetWindowText(hwnd, sb, sb.Capacity);
                string t = sb.ToString().Trim();
                return string.IsNullOrEmpty(t) ? (fallback ?? "") : t;
            }
            catch { return fallback ?? ""; }
        }

        public static string GetProcessExePath(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(512);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref len)) return sb.ToString();
            }
            catch { }
            finally { CloseHandle(h); }
            return null;
        }

        public static bool IsWindowCloaked(IntPtr hwnd)
        {
            int cloaked = 0;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0)
                return cloaked != 0;
            return false;
        }

        public static bool GetEffectiveWindowRect(IntPtr hwnd, out RECT rect)
        {
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf(typeof(RECT))) == 0)
                return true;
            return GetWindowRect(hwnd, out rect);
        }

        // Completely replace native Windows taskbar slot without popping up on mouse hover (100% reversible!)
        public static void SetNativeTaskbarHidden(bool hide)
        {
            try
            {
                if (!hide) NativeTrayOverflowBridge.RestoreTrayStyleIfNeeded();
                // Keep WorkArea full height when hidden so maximized windows don't leave a dead bottom strip
                SetNativeTaskbarAutoHide(hide);

                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero)
                    ShowWindow(tray, hide ? SW_HIDE : SW_SHOW);

                IntPtr sec = IntPtr.Zero;
                while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                    ShowWindow(sec, hide ? SW_HIDE : SW_SHOW);
            }
            catch { }
        }

        private static DateTime _suspendHideUntil = DateTime.MinValue;

        public static void SuspendTaskbarHiding(TimeSpan duration)
        {
            DateTime target = DateTime.UtcNow + duration;
            if (target > _suspendHideUntil) _suspendHideUntil = target;
        }

        public static void EnforceNativeTaskbarHiddenIfNeeded()
        {
            try
            {
                if (NativeTrayOverflowBridge.IsBridgeActive) return;
                if (DateTime.UtcNow < _suspendHideUntil) return;

                // Keep taskbar visible while user interacts with Win11 tray overflow flyout
                IntPtr overflow = FindWindow("TopLevelWindowForOverflowXamlIsland", null);
                if (overflow != IntPtr.Zero && IsWindowVisible(overflow))
                {
                    SuspendTaskbarHiding(TimeSpan.FromMilliseconds(1400));
                    return;
                }

                // Don't fight Start Menu, Search, Quick Settings, Notification Center, or tray context menus
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero)
                {
                    var clsSb = new StringBuilder(64);
                    GetClassName(fg, clsSb, clsSb.Capacity);
                    string cls = clsSb.ToString();
                    if (cls == "Shell_TrayWnd" || cls == "TopLevelWindowForOverflowXamlIsland" || cls == "#32768")
                    {
                        SuspendTaskbarHiding(TimeSpan.FromMilliseconds(1200));
                        return;
                    }

                    uint pid;
                    GetWindowThreadProcessId(fg, out pid);
                    string exe = GetProcessExePath(pid);
                    if (!string.IsNullOrEmpty(exe))
                    {
                        string pn = Path.GetFileNameWithoutExtension(exe);
                        // Allow Start Menu and Search; do NOT let ShellExperienceHost (Win+A / Win+N) drag native bottom taskbar back into view!
                        if (pn.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("SearchHost", StringComparison.OrdinalIgnoreCase))
                            return;
                    }
                }

                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero && IsWindowVisible(tray))
                    ShowWindow(tray, SW_HIDE);

                IntPtr sec = IntPtr.Zero;
                while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                {
                    if (IsWindowVisible(sec)) ShowWindow(sec, SW_HIDE);
                }
            }
            catch { }
        }

        public static void SetNativeTaskbarAutoHide(bool autoHide)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3", true))
                {
                    if (key != null)
                    {
                        var val = key.GetValue("Settings") as byte[];
                        if (val != null && val.Length > 8)
                        {
                            val[8] = autoHide ? (byte)3 : (byte)2;
                            key.SetValue("Settings", val, RegistryValueKind.Binary);
                        }
                    }
                }
            }
            catch { }

            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero) return;
                var abd = new APPBARDATA
                {
                    cbSize = Marshal.SizeOf(typeof(APPBARDATA)),
                    hWnd = tray,
                    lParam = (IntPtr)(autoHide ? ABS_AUTOHIDE : 0)
                };
                SHAppBarMessage(ABM_SETSTATE, ref abd);
            }
            catch { }
        }

        public static bool IsNativeTaskbarHidden()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                return tray != IntPtr.Zero && !IsWindowVisible(tray);
            }
            catch { return false; }
        }

        public static void TriggerWinChord(byte key, bool withCtrl)
        {
            try
            {
                if (withCtrl) keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
                keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
                keybd_event(key, 0, 0, UIntPtr.Zero);
                keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                if (withCtrl) keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
            catch { }
        }

        private static bool? _isElevatedCache;
        public static bool IsCurrentProcessElevated()
        {
            if (_isElevatedCache.HasValue) return _isElevatedCache.Value;
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                {
                    var pr = new System.Security.Principal.WindowsPrincipal(id);
                    _isElevatedCache = pr.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                    return _isElevatedCache.Value;
                }
            }
            catch { _isElevatedCache = false; return false; }
        }

        // Launch apps safely: if Dock is elevated, delegate normal launches through explorer.exe so user apps don't inherit admin token!
        public static void SafeLaunch(string target, bool asAdmin)
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            try
            {
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start("explorer.exe", target);
                    return;
                }
                if (asAdmin)
                {
                    Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true, Verb = "runas" });
                    return;
                }
                if (IsCurrentProcessElevated())
                {
                    Process.Start("explorer.exe", "\"" + target + "\"");
                    return;
                }
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            }
            catch { }
        }

        public static string ResolveShortcutTarget(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("action:", StringComparison.OrdinalIgnoreCase))
                return "";
            try
            {
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                {
                    Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                    if (shellType != null)
                    {
                        object shell = Activator.CreateInstance(shellType);
                        try
                        {
                            object sc = shellType.InvokeMember("CreateShortcut",
                                System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
                            if (sc != null)
                            {
                                try
                                {
                                    object tp = sc.GetType().InvokeMember("TargetPath",
                                        System.Reflection.BindingFlags.GetProperty, null, sc, null);
                                    string targetPath = tp as string;
                                    if (!string.IsNullOrWhiteSpace(targetPath))
                                        return Path.GetFullPath(targetPath);
                                }
                                finally { Marshal.ReleaseComObject(sc); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(shell); }
                    }
                }
                else if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetFullPath(path);
                }
            }
            catch { }
            return "";
        }
    }

    class MacDockWindow : Window
    {
        private enum DockItemKind
        {
            Launcher,
            RunningDynamic,
            Pinned
        }

        private class DockItemVisual
        {
            public DockItemKind Kind;
            public string UniqueKey;
            public string DisplayName;
            public BitmapSource IconSource;
            public DockPinEntry Pin;
            public RunningAppGroup Running;
            public bool IsRunning { get { return Running != null && Running.Hwnds.Count > 0; } }
            public bool IsForeground { get { return Running != null && Running.IsForeground; } }

            public Grid SlotContainer;
            public Grid IconHost;
            public TranslateTransform SlotShift;
            public ScaleTransform Scale;
            public TranslateTransform Bounce;
            public Border IndicatorPill;

            public double BaseCenterOffset = 0.0;
            public double CurrentScale = 1.0;
            public double TargetScale = 1.0;
        }

        private class DockStripNode
        {
            public DockItemVisual Item; // null for dividers
            public FrameworkElement Element;
            public TranslateTransform Shift;
            public double StaticWidth;
            public double BaseCenterOffset;
        }

        // Pure 36x36 floating icons with NO tile backing box and NO outer capsule!
        private const double BaseIconSize = 36.0;
        private const double BaseSlotWidth = 46.0;
        private const double DividerSlotWidth = 18.0;
        private const double MaxScaleBoost = 0.34; // Subtle refined wave (36 -> ~48px)
        private const double MagSigma = 74.0;
        private const double DockBottomMargin = 7.0;
        private const double WindowHeightDip = 116.0;
        private const double HiddenOffsetY = 76.0; // Exact travel to hide Dock off bottom with zero dead air

        private static readonly Brush SoftGroundShadowBrush = CreateFrozenGroundShadowBrush();
        // Alpha=1/255 is invisible to the eye yet solid to Win32 layered-window hit-testing (fixes icon/gap click passthrough!)
        private static readonly Brush HitTestCatchBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(1, 0, 0, 0)));
        private static readonly Brush TooltipDarkBg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(224, 20, 25, 38)));
        private static readonly Brush TooltipDarkBorder = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(145, 255, 255, 255)));
        private static readonly Brush TooltipLightBg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(232, 245, 248, 255)));
        private static readonly Brush TooltipLightBorder = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(210, 255, 255, 255)));
        private static readonly Brush TooltipLightText = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(22, 28, 42)));
        private static readonly Brush IndicatorFgBg = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(56, 189, 248)));
        private static readonly Brush IndicatorFgBorder = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(190, 255, 255, 255)));
        private static readonly Brush IndicatorRunBg = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(248, 250, 255)));
        private static readonly Brush IndicatorRunBorder = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(165, 20, 30, 50)));
        private static readonly Brush NineSquaresStroke = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(18, 18, 22)));
        private static readonly Brush DividerDarkLine = CreateFrozenDividerBrush(25, 155, 12, 18, 32);
        private static readonly Brush DividerLightLine = CreateFrozenDividerBrush(40, 242, 255, 255, 255);
        private static readonly Brush DesktopBackFill = FreezeBrush(new LinearGradientBrush(MediaColor.FromRgb(125, 185, 255), MediaColor.FromRgb(92, 138, 248), 135));
        private static readonly Brush DesktopBackBorder = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(230, 255, 255, 255)));
        private static readonly Brush DesktopFrontFill = FreezeBrush(new LinearGradientBrush(MediaColor.FromRgb(56, 162, 255), MediaColor.FromRgb(99, 102, 241), 135));
        private static readonly Brush DesktopFrontBorder = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(245, 255, 255, 255)));

        private static Brush FreezeBrush(Brush b)
        {
            if (b != null && b.CanFreeze) b.Freeze();
            return b;
        }

        private static Brush CreateFrozenDividerBrush(byte edgeA, byte midA, byte r, byte g, byte b)
        {
            var lg = new LinearGradientBrush { StartPoint = new MediaPoint(0.5, 0), EndPoint = new MediaPoint(0.5, 1) };
            lg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(edgeA, r, g, b), 0.0));
            lg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(midA, r, g, b), 0.5));
            lg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(edgeA, r, g, b), 1.0));
            lg.Freeze();
            return lg;
        }

        private static Brush CreateFrozenGroundShadowBrush()
        {
            var b = new RadialGradientBrush(
                MediaColor.FromArgb(95, 6, 10, 22),
                MediaColor.FromArgb(0, 6, 10, 22));
            b.GradientOrigin = new MediaPoint(0.5, 0.5);
            b.Center = new MediaPoint(0.5, 0.5);
            b.RadiusX = 0.5;
            b.RadiusY = 0.5;
            b.Freeze();
            return b;
        }

        private readonly LaunchpadController _controller;
        private readonly AppConfig _config;
        private readonly uint _selfPid = (uint)Process.GetCurrentProcess().Id;

        private readonly Grid _rootGrid;
        private readonly Grid _dockStage;
        private readonly TranslateTransform _hideSlide = new TranslateTransform(0, 0);
        private readonly StackPanel _itemsPanel;
        private readonly Border _tooltipPill;
        private readonly TextBlock _tooltipText;
        private readonly TranslateTransform _tooltipMove = new TranslateTransform(0, 0);

        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _edgeTimer;
        private readonly Stopwatch _renderClock = Stopwatch.StartNew();
        private double _lastRenderSec = 0.0;

        private List<DockPinEntry> _pins = new List<DockPinEntry>();
        private readonly List<string> _dynamicOrder = new List<string>();
        private readonly List<DockItemVisual> _itemVisuals = new List<DockItemVisual>();
        private readonly List<DockStripNode> _stripNodes = new List<DockStripNode>();
        private readonly StringBuilder _clsSb = new StringBuilder(128);
        private readonly StringBuilder _titleSb = new StringBuilder(256);
        private readonly StringBuilder _sigSb = new StringBuilder(256);
        private readonly StringBuilder _runSb = new StringBuilder(256);
        private readonly Dictionary<uint, string> _pidExeCache = new Dictionary<uint, string>();
        private readonly HashSet<uint> _seenPids = new HashSet<uint>();
        private readonly List<uint> _stalePids = new List<uint>();
        private double _totalStaticWidth = 360.0;
        private double _currentRenderedWidth = 360.0;
        private string _lastLayoutSignature = "";
        private string _lastRunningSignature = "";

        private double _screenLeftDip, _screenTopDip, _screenWidthDip, _screenHeightDip;
        private double _dpiScale = 1.0;
        private double _lastDistBottom = 9999.0;

        private bool _isHiddenByIntelli = false;
        private bool _isObstructed = false;
        private bool _isHovered = false;
        private bool _isContextMenuOpen = false;
        private bool _isWindowPickerOpen = false;
        private DockWindowPickerFlyout _windowPicker = null;
        private string _lastPickerAnchorKey = null;
        private DateTime _pickerClosedAt = DateTime.MinValue;
        private DateTime _lastWheelSwitchAt = DateTime.MinValue;
        private bool _isRenderingHooked = false;
        private DateTime _mouseLeftAt = DateTime.MinValue;
        private DateTime _revealedAt = DateTime.MinValue;
        private DateTime _edgeHoverStart = DateTime.MinValue;
        private DockItemVisual _hoveredItem = null;
        private int _cycleWindowIndex = 0;

        public MacDockWindow(LaunchpadController controller, AppConfig config)
        {
            _controller = controller;
            _config = config;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            Title = "DesktopGlassBoxMacDock";
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            AllowDrop = true;

            _pins = DockConfigStore.LoadOrCreateDefaultPins();

            // Background = null -> 100% click-through outside the floating glass icons!
            _rootGrid = new Grid { Background = null };

            _tooltipText = new TextBlock
            {
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = System.Windows.Media.Brushes.White
            };
            _tooltipPill = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 3.5, 9, 4),
                Background = TooltipDarkBg,
                BorderBrush = TooltipDarkBorder,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 62),
                Opacity = 0.0,
                IsHitTestVisible = false,
                RenderTransform = _tooltipMove,
                Child = _tooltipText
            };

            // NO outer capsule box! Pure floating liquid-glass icons & etched vertical dividers centered at bottom!
            _dockStage = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0),
                Background = null,
                RenderTransform = _hideSlide
            };

            _itemsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = null
            };

            // Zero DropShadowEffect on the animated strip: prevents full-strip software re-rasterization stutter during hover wave!
            _dockStage.Children.Add(_itemsPanel);
            _rootGrid.Children.Add(_dockStage);
            _rootGrid.Children.Add(_tooltipPill);

            Content = _rootGrid;

            SourceInitialized += OnSourceInitialized;
            DragOver += OnDockDragOver;
            Drop += OnDockDrop;

            ApplyGlassTheme(_config.GlassMode);
            PositionWindowToPrimaryScreen();

            if (_config.HideNativeTaskbar)
                DockWin32.SetNativeTaskbarHidden(true);

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _pollTimer.Tick += (s, e) => RefreshRunningAndIntelliHide();
            _pollTimer.Start();

            // 16ms (~60Hz) high-responsiveness loop for wide bottom-edge trigger, hysteresis hover, and snappy auto-hide
            _edgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _edgeTimer.Tick += (s, e) => OnHoverAndEdgeTick();
            _edgeTimer.Start();

            RefreshRunningAndIntelliHide();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int ex = DockWin32.GetWindowLong(hwnd, DockWin32.GWL_EXSTYLE);
            ex |= DockWin32.WS_EX_TOOLWINDOW | DockWin32.WS_EX_NOACTIVATE;
            DockWin32.SetWindowLong(hwnd, DockWin32.GWL_EXSTYLE, ex);
        }

        public void ApplyGlassTheme(GlassStyleMode mode)
        {
            if (mode == GlassStyleMode.Light)
            {
                _tooltipPill.Background = TooltipLightBg;
                _tooltipPill.BorderBrush = TooltipLightBorder;
                _tooltipText.Foreground = TooltipLightText;
            }
            else
            {
                _tooltipPill.Background = TooltipDarkBg;
                _tooltipPill.BorderBrush = TooltipDarkBorder;
                _tooltipText.Foreground = System.Windows.Media.Brushes.White;
            }
            _lastLayoutSignature = "";
        }

        private void PositionWindowToPrimaryScreen()
        {
            var screen = Forms.Screen.PrimaryScreen;
            _dpiScale = GetPrimaryDpiScale(screen);
            _screenLeftDip = screen.Bounds.Left / _dpiScale;
            _screenTopDip = screen.Bounds.Top / _dpiScale;
            _screenWidthDip = screen.Bounds.Width / _dpiScale;
            _screenHeightDip = screen.Bounds.Height / _dpiScale;

            Top = _screenTopDip + _screenHeightDip - WindowHeightDip;
            Height = WindowHeightDip;
            FitWindowWidthToStrip();
        }

        // Size transparent layered window tightly around the Dock strip + hover/tooltip safety margin to save DWM surface memory
        private void FitWindowWidthToStrip()
        {
            if (_screenWidthDip <= 0) return;
            double desiredW = Math.Min(_screenWidthDip, Math.Max(320.0, Math.Ceiling(_totalStaticWidth + 240.0)));
            double desiredLeft = _screenLeftDip + (_screenWidthDip - desiredW) / 2.0;
            if (double.IsNaN(Width) || double.IsNaN(Left) || Math.Abs(Width - desiredW) > 2.0 || Math.Abs(Left - desiredLeft) > 1.0)
            {
                Width = desiredW;
                Left = desiredLeft;
            }
        }

        private static double GetPrimaryDpiScale(Forms.Screen screen)
        {
            try
            {
                var pt = new NativeMethods.POINT { X = screen.Bounds.Left + 10, Y = screen.Bounds.Top + 10 };
                IntPtr hMon = NativeMethods.MonitorFromPoint(pt, 2);
                uint dx, dy;
                if (NativeMethods.GetDpiForMonitor(hMon, 0, out dx, out dy) == 0 && dx > 0)
                    return dx / 96.0;
            }
            catch { }
            return 1.0;
        }

        public void ForceRebuild()
        {
            _lastLayoutSignature = "";
            RefreshRunningAndIntelliHide();
        }

        public void SetHideMode(DockHideMode mode)
        {
            _config.DockHideMode = mode;
            _config.Save();
            RefreshRunningAndIntelliHide();
        }

        public void SetMagnificationEnabled(bool enabled)
        {
            _config.DockMagnification = enabled;
            _config.Save();
            if (!enabled)
            {
                foreach (var it in _itemVisuals)
                {
                    it.TargetScale = 1.0;
                    it.CurrentScale = 1.0;
                    it.Scale.ScaleX = 1.0;
                    it.Scale.ScaleY = 1.0;
                }
                foreach (var n in _stripNodes)
                {
                    n.Shift.X = 0.0;
                }
                _currentRenderedWidth = _totalStaticWidth;
            }
        }

        public void SetReplaceNativeTaskbar(bool hideNative)
        {
            _config.HideNativeTaskbar = hideNative;
            _config.Save();
            DockWin32.SetNativeTaskbarHidden(hideNative);
        }

        public void RefreshRunningAndIntelliHide()
        {
            if (_config.HideNativeTaskbar)
                DockWin32.EnforceNativeTaskbarHiddenIfNeeded();

            var screen = Forms.Screen.PrimaryScreen;
            double newW = screen.Bounds.Width / _dpiScale;
            if (Math.Abs(newW - _screenWidthDip) > 2.0) PositionWindowToPrimaryScreen();

            bool obstructed = false;
            var runningGroups = ScanRunningApps(out obstructed);
            _isObstructed = obstructed;

            var pinMatches = new Dictionary<string, RunningAppGroup>(StringComparer.OrdinalIgnoreCase);
            var dynByKey = new Dictionary<string, RunningAppGroup>(StringComparer.OrdinalIgnoreCase);
            var scannedDynKeys = new List<string>();

            foreach (var app in runningGroups)
            {
                DockPinEntry matchedPin = FindMatchingPin(app);
                if (matchedPin != null)
                {
                    RunningAppGroup existing;
                    if (pinMatches.TryGetValue(matchedPin.Id, out existing))
                    {
                        foreach (var h in app.Hwnds) if (!existing.Hwnds.Contains(h)) existing.Hwnds.Add(h);
                        if (app.IsForeground) existing.IsForeground = true;
                    }
                    else
                    {
                        pinMatches[matchedPin.Id] = app;
                    }
                }
                else
                {
                    dynByKey[app.Key] = app;
                    scannedDynKeys.Add(app.Key);
                }
            }

            // Keep dynamic running icons strictly in place (never jump to the left when clicked / focused!)
            _dynamicOrder.RemoveAll(k => !dynByKey.ContainsKey(k));
            foreach (var k in scannedDynKeys)
            {
                if (!_dynamicOrder.Any(existing => string.Equals(existing, k, StringComparison.OrdinalIgnoreCase)))
                    _dynamicOrder.Add(k);
            }

            var dynamicApps = new List<RunningAppGroup>(_dynamicOrder.Count);
            foreach (var k in _dynamicOrder)
            {
                RunningAppGroup g;
                if (dynByKey.TryGetValue(k, out g)) dynamicApps.Add(g);
            }

            _sigSb.Clear();
            _sigSb.Append("DYN:");
            foreach (var d in dynamicApps) _sigSb.Append(d.Key).Append(';');
            _sigSb.Append("|PIN:");
            foreach (var p in _pins) _sigSb.Append(p.Id).Append(';');
            string layoutSig = _sigSb.ToString();

            _runSb.Clear();
            foreach (var kv in pinMatches) _runSb.Append(kv.Key).Append('=').Append(kv.Value.Hwnds.Count).Append(kv.Value.IsForeground ? 'F' : 'B').Append(';');
            foreach (var d in dynamicApps) _runSb.Append(d.Key).Append('=').Append(d.Hwnds.Count).Append(d.IsForeground ? 'F' : 'B').Append(';');
            string runSig = _runSb.ToString();

            if (layoutSig != _lastLayoutSignature)
            {
                _lastLayoutSignature = layoutSig;
                _lastRunningSignature = runSig;
                RebuildDockVisuals(dynamicApps, pinMatches);
            }
            else if (runSig != _lastRunningSignature)
            {
                _lastRunningSignature = runSig;
                UpdateRunningStatesInPlace(dynamicApps, pinMatches);
            }

            EvaluateDockVisibility(DateTime.UtcNow, _lastDistBottom);
        }

        private void EvaluateDockVisibility(DateTime now, double distBottom)
        {
            bool launchpadOpen = _controller.IsLaunchpadOpen;
            bool shouldHide = false;
            if (launchpadOpen)
            {
                shouldHide = true;
            }
            else if (_config.DockHideMode == DockHideMode.AlwaysAutoHide)
            {
                shouldHide = ShouldAutoHideNow(now, distBottom);
            }
            else if (_config.DockHideMode == DockHideMode.IntelliHide)
            {
                shouldHide = _isObstructed && ShouldAutoHideNow(now, distBottom);
            }
            else
            {
                shouldHide = IsForegroundExclusiveFullscreen();
            }

            if (shouldHide != _isHiddenByIntelli)
            {
                SetDockHidden(shouldHide);
            }
        }

        private bool ShouldAutoHideNow(DateTime now, double distBottom)
        {
            if (_isHovered || _isContextMenuOpen || _isWindowPickerOpen) return false;

            // Brief grace right after edge-reveal so cursor moving from side edge toward Dock center won't re-hide it
            if (_revealedAt != DateTime.MinValue)
            {
                double sinceReveal = (now - _revealedAt).TotalMilliseconds;
                if (distBottom <= 105.0 && sinceReveal < 240.0) return false;
            }

            if (_mouseLeftAt != DateTime.MinValue)
            {
                double graceMs = distBottom > 140.0 ? 70.0 : 110.0;
                if ((now - _mouseLeftAt).TotalMilliseconds < graceMs) return false;
            }
            return true;
        }

        private void OnHoverAndEdgeTick()
        {
            DateTime now = DateTime.UtcNow;

            if (_controller.IsLaunchpadOpen)
            {
                _edgeHoverStart = DateTime.MinValue;
                if (!_isHiddenByIntelli) SetDockHidden(true);
                return;
            }

            DockWin32.POINT pt;
            if (!DockWin32.GetCursorPos(out pt)) return;

            double pxDip = pt.X / _dpiScale;
            double pyDip = pt.Y / _dpiScale;
            double distBottom = (_screenTopDip + _screenHeightDip) - pyDip;
            _lastDistBottom = distBottom;
            double centerX = _screenLeftDip + _screenWidthDip / 2.0;

            if (_isHiddenByIntelli)
            {
                _isHovered = false;

                // Ignore accidental trigger while dragging windows/selections with left mouse button held
                bool leftDown = (DockWin32.GetAsyncKeyState(DockWin32.VK_LBUTTON) & 0x8000) != 0;
                if (leftDown || IsForegroundExclusiveFullscreen())
                {
                    _edgeHoverStart = DateTime.MinValue;
                    return;
                }

                // Wide & forgiving bottom trigger zone (~94% screen width, 14 DIP height)
                double edgePad = Math.Min(48.0, _screenWidthDip * 0.05);
                bool inHorizontal = pxDip >= (_screenLeftDip + edgePad) && pxDip <= (_screenLeftDip + _screenWidthDip - edgePad);
                bool inBottomStrip = inHorizontal && distBottom >= -2.0 && distBottom <= 14.0;

                if (inBottomStrip)
                {
                    double requiredDwellMs = distBottom <= 4.0 ? 15.0 : 35.0;
                    if (_edgeHoverStart == DateTime.MinValue) _edgeHoverStart = now;
                    else if ((now - _edgeHoverStart).TotalMilliseconds >= requiredDwellMs)
                    {
                        _edgeHoverStart = DateTime.MinValue;
                        _revealedAt = now;
                        _mouseLeftAt = now;
                        SetDockHidden(false);
                        EnsureRenderingHook(true);
                    }
                }
                else
                {
                    _edgeHoverStart = DateTime.MinValue;
                }
                return;
            }

            // Visible state: stable geometric hover with hysteresis (completely immune to edge oscillation!)
            double curHalfW = Math.Max(140.0, _currentRenderedWidth / 2.0);
            double enterHalfW = curHalfW + 10.0;
            double leaveHalfW = curHalfW + 24.0;

            bool nowHovered = _isHovered
                ? (distBottom >= -2.0 && distBottom <= 88.0 && Math.Abs(pxDip - centerX) <= leaveHalfW)
                : (distBottom >= -2.0 && distBottom <= 68.0 && Math.Abs(pxDip - centerX) <= enterHalfW);

            if (nowHovered != _isHovered)
            {
                _isHovered = nowHovered;
                if (nowHovered)
                {
                    _mouseLeftAt = DateTime.MinValue;
                    EnsureRenderingHook(true);
                }
                else
                {
                    _mouseLeftAt = now;
                    _hoveredItem = null;
                    HideTooltip();
                    EnsureRenderingHook(true); // Smoothly animate wave back to 1.0
                }
            }

            if (_isHovered && !_isContextMenuOpen && !_isWindowPickerOpen)
            {
                EnsureRenderingHook(true);
                UpdateHoveredTooltipFromCursor(pxDip - Left);
            }
            else if (_hoveredItem != null)
            {
                _hoveredItem = null;
                HideTooltip();
            }

            EvaluateDockVisibility(now, distBottom);
        }

        private void SetDockHidden(bool hidden)
        {
            _isHiddenByIntelli = hidden;
            if (hidden)
            {
                CloseWindowPicker();
                _isHovered = false;
                _hoveredItem = null;
                HideTooltip();
            }
            double targetY = hidden ? HiddenOffsetY : 0.0;
            IEasingFunction ease = hidden
                ? (IEasingFunction)new CubicEase { EasingMode = EasingMode.EaseIn }
                : (IEasingFunction)new QuarticEase { EasingMode = EasingMode.EaseOut };
            var anim = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(hidden ? 105 : 120))
            {
                EasingFunction = ease
            };
            Timeline.SetDesiredFrameRate(anim, Program.NativeRefreshRate);
            _hideSlide.BeginAnimation(TranslateTransform.YProperty, anim);
            IsHitTestVisible = !hidden;
        }

        private string GetCachedProcessExePath(uint pid)
        {
            _seenPids.Add(pid);
            string cached;
            if (_pidExeCache.TryGetValue(pid, out cached))
                return cached;
            string exe = DockWin32.GetProcessExePath(pid) ?? "";
            _pidExeCache[pid] = exe;
            return exe;
        }

        private List<RunningAppGroup> ScanRunningApps(out bool anyWindowObstructsDock)
        {
            anyWindowObstructsDock = false;
            var groups = new Dictionary<string, RunningAppGroup>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            _seenPids.Clear();

            IntPtr fgHwnd = DockWin32.GetForegroundWindow();
            int dockZoneTopPx = (int)((_screenTopDip + _screenHeightDip - 54.0) * _dpiScale);
            int screenLeftPx = (int)(_screenLeftDip * _dpiScale);
            int screenRightPx = (int)((_screenLeftDip + _screenWidthDip) * _dpiScale);
            bool obs = false;

            DockWin32.EnumWindows((hwnd, lParam) =>
            {
                if (!DockWin32.IsWindowVisible(hwnd)) return true;
                if (DockWin32.IsWindowCloaked(hwnd)) return true;

                int exStyle = DockWin32.GetWindowLong(hwnd, DockWin32.GWL_EXSTYLE);
                if ((exStyle & DockWin32.WS_EX_TOOLWINDOW) != 0) return true;

                IntPtr owner = DockWin32.GetWindow(hwnd, DockWin32.GW_OWNER);
                if (owner != IntPtr.Zero && (exStyle & DockWin32.WS_EX_APPWINDOW) == 0) return true;

                int titleLen = DockWin32.GetWindowTextLength(hwnd);
                if (titleLen <= 0) return true;

                uint pid;
                DockWin32.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0 || pid == _selfPid) return true;

                _clsSb.Clear();
                DockWin32.GetClassName(hwnd, _clsSb, _clsSb.Capacity);
                string cls = _clsSb.ToString();

                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
                    cls == "Windows.UI.Core.CoreWindow" || cls == "EdgeUiInputTopWndClass" || cls == "MultitaskingViewFrame")
                    return true;

                string exePath = GetCachedProcessExePath(pid);
                string procName = !string.IsNullOrEmpty(exePath) ? Path.GetFileNameWithoutExtension(exePath) : "";
                if (string.IsNullOrEmpty(procName))
                {
                    try { procName = Process.GetProcessById((int)pid).ProcessName; } catch { }
                }

                if (procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                {
                    uint childPid = 0;
                    DockWin32.EnumChildWindows(hwnd, (ch, lp) =>
                    {
                        uint cp;
                        DockWin32.GetWindowThreadProcessId(ch, out cp);
                        if (cp != 0 && cp != pid) { childPid = cp; return false; }
                        return true;
                    }, IntPtr.Zero);
                    if (childPid == 0) return true;
                    string childExe = GetCachedProcessExePath(childPid);
                    if (!string.IsNullOrEmpty(childExe))
                    {
                        exePath = childExe;
                        procName = Path.GetFileNameWithoutExtension(childExe);
                    }
                }

                if (string.IsNullOrEmpty(procName)) return true;
                if (procName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                    procName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                    procName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                    procName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                    procName.Equals("LockApp", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (!DockWin32.IsIconic(hwnd))
                {
                    DockWin32.RECT rc;
                    if (DockWin32.GetEffectiveWindowRect(hwnd, out rc))
                    {
                        int w = rc.Right - rc.Left;
                        int h = rc.Bottom - rc.Top;
                        if (w > 120 && h > 100)
                        {
                            bool onPrimary = rc.Right > screenLeftPx + 60 && rc.Left < screenRightPx - 60;
                            if (onPrimary && (DockWin32.IsZoomed(hwnd) || rc.Bottom > dockZoneTopPx))
                                obs = true;
                        }
                    }
                }

                string groupKey;
                bool isExplorer = procName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                if (isExplorer)
                {
                    if (!cls.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase)) return true;
                    groupKey = "explorer_folder";
                }
                else
                {
                    // Group by FULL executable path when available so embedded browsers (e.g. OCS Chrome for Testing)
                    // NEVER collide with pinned system Google Chrome!
                    groupKey = !string.IsNullOrEmpty(exePath) ? exePath.ToLowerInvariant() : procName.ToLowerInvariant();
                }

                RunningAppGroup grp;
                if (!groups.TryGetValue(groupKey, out grp))
                {
                    string displayName;
                    if (isExplorer)
                    {
                        displayName = "文件资源管理器";
                    }
                    else
                    {
                        _titleSb.Clear();
                        if (_titleSb.Capacity < titleLen + 2) _titleSb.EnsureCapacity(titleLen + 2);
                        DockWin32.GetWindowText(hwnd, _titleSb, _titleSb.Capacity);
                        displayName = CleanRunningAppName(procName, exePath, _titleSb.ToString());
                    }

                    grp = new RunningAppGroup
                    {
                        Key = groupKey,
                        ProcessName = procName,
                        ExePath = exePath,
                        DisplayName = displayName,
                        PrimaryHwnd = hwnd
                    };
                    groups[groupKey] = grp;
                    order.Add(groupKey);
                }
                if (hwnd == fgHwnd) grp.IsForeground = true;
                grp.Hwnds.Add(hwnd);
                return true;
            }, IntPtr.Zero);

            // Evict exited PIDs immediately so cache never grows and never collides on PID reuse
            if (_pidExeCache.Count > _seenPids.Count)
            {
                _stalePids.Clear();
                foreach (var kv in _pidExeCache)
                {
                    if (!_seenPids.Contains(kv.Key)) _stalePids.Add(kv.Key);
                }
                for (int i = 0; i < _stalePids.Count; i++) _pidExeCache.Remove(_stalePids[i]);
            }

            anyWindowObstructsDock = obs;
            var result = new List<RunningAppGroup>(order.Count);
            foreach (var k in order)
            {
                var g = groups[k];
                // Keep per-app HWND list in stable handle order so multi-window cycling never loops between only 2 windows
                if (g.Hwnds.Count > 1)
                    g.Hwnds.Sort((a, b) => a.ToInt64().CompareTo(b.ToInt64()));
                result.Add(g);
            }
            return result;
        }

        private bool IsForegroundExclusiveFullscreen()
        {
            IntPtr fg = DockWin32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            DockWin32.GetWindowThreadProcessId(fg, out pid);
            if (pid == _selfPid) return false;
            _clsSb.Clear();
            DockWin32.GetClassName(fg, _clsSb, _clsSb.Capacity);
            string cls = _clsSb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return false;

            DockWin32.RECT rc;
            if (DockWin32.GetWindowRect(fg, out rc))
            {
                int sw = (int)(_screenWidthDip * _dpiScale);
                int sh = (int)(_screenHeightDip * _dpiScale);
                if (rc.Left <= 2 && rc.Top <= 2 && (rc.Right - rc.Left) >= sw - 2 && (rc.Bottom - rc.Top) >= sh - 2)
                    return true;
            }
            return false;
        }

        private static bool IsWrapperLauncherExe(string resolvedExePath)
        {
            if (string.IsNullOrEmpty(resolvedExePath)) return false;
            string name = Path.GetFileNameWithoutExtension(resolvedExePath);
            return string.Equals(name, "Update", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Launcher", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Bootstrap", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Bootstrapper", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Stub", StringComparison.OrdinalIgnoreCase);
        }

        private DockPinEntry FindMatchingPin(RunningAppGroup app)
        {
            foreach (var p in _pins)
            {
                // 1. Exact full executable path match when pin resolves to a real .exe
                //    (prevents any embedded/portable runtime with the same exe name from falsely merging into a pinned app!)
                if (!string.IsNullOrEmpty(p.ResolvedExePath))
                {
                    if (!string.IsNullOrEmpty(app.ExePath) &&
                        string.Equals(p.ResolvedExePath, app.ExePath, StringComparison.OrdinalIgnoreCase))
                        return p;

                    // Only fall back to MatchKey when the shortcut points to a generic wrapper/updater shell (e.g. Squirrel Update.exe)
                    if (!IsWrapperLauncherExe(p.ResolvedExePath))
                        continue;
                }

                // 2. Virtual / MSIX / shell / wrapper-launcher pins match by MatchKey (e.g. explorer_folder, ccuwinui, discord)
                if (string.IsNullOrEmpty(p.MatchKey)) continue;
                if (p.MatchKey.Equals(app.Key, StringComparison.OrdinalIgnoreCase)) return p;
                if (p.MatchKey.Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return null;
        }

        private static bool IsStandardBrowserPath(string procName, string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return true;
            if (string.Equals(procName, "chrome", StringComparison.OrdinalIgnoreCase))
                return exePath.IndexOf(@"\Google\Chrome\Application\", StringComparison.OrdinalIgnoreCase) >= 0;
            if (string.Equals(procName, "msedge", StringComparison.OrdinalIgnoreCase))
                return exePath.IndexOf(@"\Microsoft\Edge\Application\", StringComparison.OrdinalIgnoreCase) >= 0;
            if (string.Equals(procName, "firefox", StringComparison.OrdinalIgnoreCase))
                return exePath.IndexOf(@"\Mozilla Firefox\", StringComparison.OrdinalIgnoreCase) >= 0;
            return true;
        }

        private static bool IsGenericRuntimeSegment(string seg)
        {
            if (string.IsNullOrWhiteSpace(seg)) return true;
            string s = seg.Trim();
            if (s.EndsWith(":")) return true; // Drive root like C:
            string lower = s.ToLowerInvariant();
            if (lower == "users" || lower == "appdata" || lower == "local" || lower == "roaming" ||
                lower == "locallow" || lower == "program files" || lower == "program files (x86)" ||
                lower == "programdata" || lower == "application" || lower == "bin" || lower == "app" ||
                lower == "apps" || lower == "resources" || lower == "runtime" || lower == "browser" ||
                lower == "browsers" || lower == "chrome" || lower == "chromium" || lower == "msedge" ||
                lower == "edge" || lower == "firefox" || lower == "chrome-win" || lower == "chrome-win64" ||
                lower == "chrome-win32" || lower == "win64" || lower == "win32" || lower == "x64" ||
                lower == "x86" || lower == "default" || lower == "cache" || lower == "temp" ||
                lower == "extensions" || lower == "user data" || lower == "playwright" ||
                lower == "puppeteer" || lower == "selenium")
                return true;

            // Skip pure version or platform-version segments like "131.0.6778.85", "win64-131.0", "chromium-1148"
            if (lower.StartsWith("win64-") || lower.StartsWith("win32-") ||
                lower.StartsWith("chromium-") || lower.StartsWith("chrome-"))
                return true;
            bool allDigitsOrDots = true;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!char.IsDigit(c) && c != '.' && c != '-' && c != '_' && c != 'v' && c != 'V')
                {
                    allDigitsOrDots = false;
                    break;
                }
            }
            return allDigitsOrDots;
        }

        private static string TryFormatEmbeddedBrowserName(string exePath, string windowTitle)
        {
            try
            {
                string dir = Path.GetDirectoryName(exePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    string userName = Environment.UserName ?? "";
                    var parts = dir.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = parts.Length - 1; i >= 0; i--)
                    {
                        string seg = parts[i].Trim();
                        if (string.Equals(seg, userName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsGenericRuntimeSegment(seg)) continue;
                        return seg.EndsWith("浏览器") ? seg : (seg + " 浏览器");
                    }
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(windowTitle))
            {
                int sep = windowTitle.LastIndexOf(" - ");
                if (sep > 0 && sep + 3 < windowTitle.Length)
                {
                    string suffix = windowTitle.Substring(sep + 3).Trim();
                    if (suffix.Length > 0 && suffix.Length <= 26) return suffix;
                }
            }
            return "内置浏览器";
        }

        private static string CleanRunningAppName(string procName, string exePath, string windowTitle)
        {
            if ((string.Equals(procName, "chrome", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(procName, "msedge", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(procName, "firefox", StringComparison.OrdinalIgnoreCase)) &&
                !IsStandardBrowserPath(procName, exePath))
            {
                return TryFormatEmbeddedBrowserName(exePath, windowTitle);
            }

            if (string.Equals(procName, "chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
            if (string.Equals(procName, "msedge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
            if (string.Equals(procName, "WeChat", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "Weixin", StringComparison.OrdinalIgnoreCase)) return "微信";
            if (string.Equals(procName, "QQ", StringComparison.OrdinalIgnoreCase)) return "QQ";
            if (string.Equals(procName, "Code", StringComparison.OrdinalIgnoreCase)) return "Visual Studio Code";
            if (string.Equals(procName, "cloudmusic", StringComparison.OrdinalIgnoreCase)) return "网易云音乐";
            if (string.Equals(procName, "CCUWinUI", StringComparison.OrdinalIgnoreCase)) return "机械革命控制中心";
            if (string.Equals(procName, "Antigravity", StringComparison.OrdinalIgnoreCase)) return "Antigravity";
            if (string.Equals(procName, "Discord", StringComparison.OrdinalIgnoreCase)) return "Discord";
            if (string.Equals(procName, "WindowsTerminal", StringComparison.OrdinalIgnoreCase)) return "终端";
            if (string.Equals(procName, "notepad", StringComparison.OrdinalIgnoreCase)) return "记事本";
            if (string.Equals(procName, "Photoshop", StringComparison.OrdinalIgnoreCase)) return "Photoshop";

            if (!string.IsNullOrEmpty(windowTitle))
            {
                string t = windowTitle.Trim();
                if (t.Length <= 22) return t;
            }
            return procName;
        }

        private void RebuildDockVisuals(List<RunningAppGroup> dynamicApps, Dictionary<string, RunningAppGroup> pinMatches)
        {
            // Preserve current scales by UniqueKey for seamless transitions when apps open/close
            var prevScales = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var old in _itemVisuals) prevScales[old.UniqueKey] = old.CurrentScale;
            string prevHoverKey = _hoveredItem != null ? _hoveredItem.UniqueKey : null;

            _itemsPanel.Children.Clear();
            _itemVisuals.Clear();
            _stripNodes.Clear();
            _hoveredItem = null;

            // 1. LEFT SECTION: 3x3 Smooth Rounded Rectangles Square (opens Launchpad!)
            var launcherItem = CreateDockItemVisual(
                DockItemKind.Launcher,
                "sys:launcher",
                "桌面分组收纳篮 (" + _config.HotkeyName + ")",
                BuildNineSquaresGlyph(),
                null,
                null);
            AddItemNode(launcherItem, prevScales, prevHoverKey);

            // Divider 1
            AddDividerNode();

            // 2. MIDDLE DYNAMIC SECTION: Currently open unpinned apps in stable order
            if (dynamicApps.Count > 0)
            {
                foreach (var app in dynamicApps)
                {
                    BitmapSource ico = DockIconLoader.LoadForRunningWindow(app.PrimaryHwnd, app.ExePath, app.UwpAumid);
                    var item = CreateDockItemVisual(
                        DockItemKind.RunningDynamic,
                        "dyn:" + app.Key,
                        app.DisplayName,
                        BuildImageIconElement(ico),
                        null,
                        app);
                    AddItemNode(item, prevScales, prevHoverKey);
                }

                // Divider 2 (only visible when temporary open apps exist)
                AddDividerNode();
            }

            // 3. RIGHT SECTION: Everyday Pinned Apps
            foreach (var pin in _pins)
            {
                RunningAppGroup running = null;
                pinMatches.TryGetValue(pin.Id, out running);

                FrameworkElement glyph;
                if (string.Equals(pin.Target, "action:taskview", StringComparison.OrdinalIgnoreCase))
                {
                    glyph = BuildDesktopSwitchGlyph();
                }
                else
                {
                    BitmapSource ico = DockIconLoader.LoadForPath(pin.Target, pin.CustomIcon);
                    if (ico == null && running != null)
                        ico = DockIconLoader.LoadForRunningWindow(running.PrimaryHwnd, running.ExePath, running.UwpAumid);
                    glyph = BuildImageIconElement(ico);
                }

                var item = CreateDockItemVisual(
                    DockItemKind.Pinned,
                    "pin:" + pin.Id,
                    pin.Name,
                    glyph,
                    pin,
                    running);
                AddItemNode(item, prevScales, prevHoverKey);
            }

            RecalculateStaticStripGeometry();
            ApplyStripTransforms();
            if (_isHovered) EnsureRenderingHook(true);
        }

        private void AddItemNode(DockItemVisual item, Dictionary<string, double> prevScales, string prevHoverKey)
        {
            double s;
            if (prevScales.TryGetValue(item.UniqueKey, out s))
            {
                item.CurrentScale = s;
                item.TargetScale = s;
                item.Scale.ScaleX = s;
                item.Scale.ScaleY = s;
            }
            if (prevHoverKey != null && string.Equals(prevHoverKey, item.UniqueKey, StringComparison.OrdinalIgnoreCase))
                _hoveredItem = item;

            _itemVisuals.Add(item);
            _itemsPanel.Children.Add(item.SlotContainer);
            _stripNodes.Add(new DockStripNode
            {
                Item = item,
                Element = item.SlotContainer,
                Shift = item.SlotShift,
                StaticWidth = BaseSlotWidth
            });
        }

        private void AddDividerNode()
        {
            TranslateTransform shift;
            FrameworkElement div = CreateVerticalDivider(out shift);
            _itemsPanel.Children.Add(div);
            _stripNodes.Add(new DockStripNode
            {
                Item = null,
                Element = div,
                Shift = shift,
                StaticWidth = DividerSlotWidth
            });
        }

        private void RecalculateStaticStripGeometry()
        {
            double total = 0.0;
            for (int i = 0; i < _stripNodes.Count; i++) total += _stripNodes[i].StaticWidth;
            _totalStaticWidth = total;

            double cursor = 0.0;
            for (int i = 0; i < _stripNodes.Count; i++)
            {
                var node = _stripNodes[i];
                double centerOffset = cursor + node.StaticWidth / 2.0 - total / 2.0;
                node.BaseCenterOffset = centerOffset;
                if (node.Item != null) node.Item.BaseCenterOffset = centerOffset;
                cursor += node.StaticWidth;
            }
            FitWindowWidthToStrip();
        }

        // Pure GPU transform pass: zero Width mutation, zero Measure/Arrange layout thrashing!
        private void ApplyStripTransforms()
        {
            double totalExtraW = 0.0;
            for (int i = 0; i < _stripNodes.Count; i++)
            {
                var it = _stripNodes[i].Item;
                if (it != null)
                    totalExtraW += (it.CurrentScale - 1.0) * BaseIconSize * 1.02;
            }

            _currentRenderedWidth = _totalStaticWidth + totalExtraW;

            double prefix = 0.0;
            for (int i = 0; i < _stripNodes.Count; i++)
            {
                var node = _stripNodes[i];
                var it = node.Item;
                double extraW = it != null ? (it.CurrentScale - 1.0) * BaseIconSize * 1.02 : 0.0;
                double shiftX = prefix + extraW / 2.0 - totalExtraW / 2.0;
                node.Shift.X = shiftX;
                if (it != null)
                {
                    it.Scale.ScaleX = it.CurrentScale;
                    it.Scale.ScaleY = it.CurrentScale;
                }
                prefix += extraW;
            }
        }

        private void UpdateRunningStatesInPlace(List<RunningAppGroup> dynamicApps, Dictionary<string, RunningAppGroup> pinMatches)
        {
            var dynMap = new Dictionary<string, RunningAppGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dynamicApps) dynMap[d.Key] = d;

            foreach (var item in _itemVisuals)
            {
                if (item.Kind == DockItemKind.Pinned && item.Pin != null)
                {
                    RunningAppGroup r;
                    pinMatches.TryGetValue(item.Pin.Id, out r);
                    item.Running = r;
                    ApplyTileStateStyle(item);
                }
                else if (item.Kind == DockItemKind.RunningDynamic && item.Running != null)
                {
                    RunningAppGroup r;
                    if (dynMap.TryGetValue(item.Running.Key, out r)) item.Running = r;
                    ApplyTileStateStyle(item);
                }
            }
        }

        // High-contrast floating etched vertical divider aligned with 36x36 icons
        private FrameworkElement CreateVerticalDivider(out TranslateTransform shift)
        {
            shift = new TranslateTransform(0, 0);
            var wrapper = new Grid
            {
                Width = DividerSlotWidth,
                Height = 64 + DockBottomMargin,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false,
                RenderTransform = shift
            };

            var host = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Height = 26,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 12 + DockBottomMargin),
                IsHitTestVisible = false
            };

            host.Children.Add(new Border { Width = 1.0, CornerRadius = new CornerRadius(0.5), Background = DividerDarkLine });
            host.Children.Add(new Border { Width = 1.0, CornerRadius = new CornerRadius(0.5), Background = DividerLightLine });
            wrapper.Children.Add(host);
            return wrapper;
        }

        // Pure 36x36 square composed of 9 crisp white smooth rounded rectangles with black stroke
        private FrameworkElement BuildNineSquaresGlyph()
        {
            var grid = new System.Windows.Controls.Primitives.UniformGrid
            {
                Rows = 3,
                Columns = 3,
                Width = BaseIconSize,
                Height = BaseIconSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var whiteFill = System.Windows.Media.Brushes.White;

            for (int i = 0; i < 9; i++)
            {
                grid.Children.Add(new Border
                {
                    Margin = new Thickness(1.5),
                    CornerRadius = new CornerRadius(2.4),
                    Background = whiteFill,
                    BorderBrush = NineSquaresStroke,
                    BorderThickness = new Thickness(1.2)
                });
            }
            return grid;
        }

        // Pure 36x36 Virtual Desktop Switcher icon (no backing box!)
        private FrameworkElement BuildDesktopSwitchGlyph()
        {
            var canvas = new Grid
            {
                Width = BaseIconSize,
                Height = BaseIconSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            canvas.Children.Add(new Border
            {
                Width = 22, Height = 16.5,
                CornerRadius = new CornerRadius(4.5),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 3, 1, 0),
                Background = DesktopBackFill,
                BorderBrush = DesktopBackBorder,
                BorderThickness = new Thickness(1.0)
            });
            canvas.Children.Add(new Border
            {
                Width = 24, Height = 18,
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(1, 0, 0, 3),
                Background = DesktopFrontFill,
                BorderBrush = DesktopFrontBorder,
                BorderThickness = new Thickness(1.1)
            });
            return canvas;
        }

        private FrameworkElement BuildImageIconElement(BitmapSource src)
        {
            var img = new System.Windows.Controls.Image
            {
                Source = src,
                Width = BaseIconSize,
                Height = BaseIconSize,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        private DockItemVisual CreateDockItemVisual(
            DockItemKind kind, string uniqueKey, string name, FrameworkElement iconElement,
            DockPinEntry pin, RunningAppGroup running)
        {
            var slotShift = new TranslateTransform(0, 0);
            var scale = new ScaleTransform(1.0, 1.0);
            var bounce = new TranslateTransform(0, 0);
            var tg = new TransformGroup();
            tg.Children.Add(scale);
            tg.Children.Add(bounce);

            var slotContainer = new Grid
            {
                Width = BaseSlotWidth,
                Height = 64 + DockBottomMargin,
                VerticalAlignment = VerticalAlignment.Bottom,
                Cursor = Cursors.Hand,
                Background = HitTestCatchBrush,
                RenderTransform = slotShift
            };

            // Slightly wider invisible Alpha=1/255 hit-plate bridges wave-magnified spacing gaps & reaches all the way to y=screenBottom!
            var hitCatcher = new Border
            {
                Background = HitTestCatchBrush,
                Margin = new Thickness(-6, 0, -6, 0),
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            // Lightweight GPU radial floor shadow (zero DropShadowEffect rasterization cost!)
            var floorShadow = new Border
            {
                Width = 34,
                Height = 9,
                CornerRadius = new CornerRadius(4.5),
                Background = SoftGroundShadowBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4 + DockBottomMargin),
                IsHitTestVisible = false
            };

            // Pure 36x36 icon directly floating (NO backing box!)
            var iconHost = new Grid
            {
                Width = BaseIconSize,
                Height = BaseIconSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 7 + DockBottomMargin),
                RenderTransformOrigin = new MediaPoint(0.5, 1.0),
                RenderTransform = tg
            };
            iconHost.Children.Add(iconElement);

            // Active / running indicator pill beneath each icon
            var indicator = new Border
            {
                Width = 5.5,
                Height = 3.5,
                CornerRadius = new CornerRadius(1.75),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, DockBottomMargin),
                IsHitTestVisible = false
            };

            slotContainer.Children.Add(hitCatcher);
            slotContainer.Children.Add(floorShadow);
            slotContainer.Children.Add(iconHost);
            slotContainer.Children.Add(indicator);

            var imgEl = iconElement as System.Windows.Controls.Image;
            var item = new DockItemVisual
            {
                Kind = kind,
                UniqueKey = uniqueKey,
                DisplayName = name,
                IconSource = imgEl != null ? imgEl.Source as BitmapSource : null,
                Pin = pin,
                Running = running,
                SlotContainer = slotContainer,
                IconHost = iconHost,
                SlotShift = slotShift,
                Scale = scale,
                Bounce = bounce,
                IndicatorPill = indicator
            };

            ApplyTileStateStyle(item);

            slotContainer.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                HandleItemClick(item);
            };
            if (pin != null && string.Equals(pin.Target, "action:taskview", StringComparison.OrdinalIgnoreCase))
            {
                slotContainer.MouseWheel += (s, e) =>
                {
                    e.Handled = true;
                    DockWin32.TriggerWinChord(e.Delta > 0 ? DockWin32.VK_LEFT : DockWin32.VK_RIGHT, true);
                };
            }
            else if (kind != DockItemKind.Launcher)
            {
                slotContainer.MouseWheel += (s, e) =>
                {
                    if (item.IsRunning && item.Running != null)
                    {
                        var valid = GetValidAppWindows(item.Running);
                        if (valid.Count >= 2)
                        {
                            e.Handled = true;
                            HandleItemWheelSwitch(item, valid, e.Delta);
                        }
                    }
                };
            }

            var dynMenu = CreateDynamicItemContextMenu(item);
            slotContainer.ContextMenu = dynMenu;
            slotContainer.ContextMenuOpening += (s, e) => PopulateItemContextMenu(dynMenu, item);
            return item;
        }

        private void ApplyTileStateStyle(DockItemVisual item)
        {
            if (item.Kind == DockItemKind.Launcher)
            {
                item.IndicatorPill.Opacity = 0.0;
                return;
            }

            if (item.IsForeground)
            {
                item.IndicatorPill.Width = 14;
                item.IndicatorPill.Background = IndicatorFgBg;
                item.IndicatorPill.BorderBrush = IndicatorFgBorder;
                item.IndicatorPill.BorderThickness = new Thickness(0.7);
                item.IndicatorPill.Opacity = 1.0;
            }
            else if (item.IsRunning)
            {
                item.IndicatorPill.Width = 6;
                item.IndicatorPill.Background = IndicatorRunBg;
                item.IndicatorPill.BorderBrush = IndicatorRunBorder;
                item.IndicatorPill.BorderThickness = new Thickness(0.8);
                item.IndicatorPill.Opacity = 0.96;
            }
            else
            {
                item.IndicatorPill.Opacity = 0.0;
            }
        }

        private static List<IntPtr> GetValidAppWindows(RunningAppGroup app)
        {
            var valid = new List<IntPtr>();
            if (app == null || app.Hwnds == null) return valid;
            for (int i = 0; i < app.Hwnds.Count; i++)
            {
                IntPtr h = app.Hwnds[i];
                if (h != IntPtr.Zero && DockWin32.IsWindow(h) && DockWin32.IsWindowVisible(h))
                    valid.Add(h);
            }
            return valid;
        }

        private static void ActivateSingleWindow(IntPtr h)
        {
            if (h == IntPtr.Zero || !DockWin32.IsWindow(h)) return;
            if (DockWin32.IsIconic(h)) DockWin32.ShowWindow(h, DockWin32.SW_RESTORE);
            DockWin32.SwitchToThisWindow(h, true);
            NativeMethods.ForceForegroundWindow(h);
        }

        private void HandleItemClick(DockItemVisual item)
        {
            PlayBounce(item);

            if (item.Kind == DockItemKind.Launcher)
            {
                CloseWindowPicker();
                _controller.ToggleLaunchpad();
                return;
            }

            if (item.Pin != null && string.Equals(item.Pin.Target, "action:taskview", StringComparison.OrdinalIgnoreCase))
            {
                CloseWindowPicker();
                DockWin32.TriggerWinChord(DockWin32.VK_TAB, false);
                return;
            }

            if (item.IsRunning && item.Running.Hwnds.Count > 0)
            {
                var valid = GetValidAppWindows(item.Running);
                if (valid.Count >= 2)
                {
                    ToggleWindowPicker(item, valid);
                    return;
                }
                if (valid.Count == 1)
                {
                    CloseWindowPicker();
                    ActivateOrToggleSingleWindow(valid[0]);
                    return;
                }
            }

            CloseWindowPicker();
            if (item.Pin != null)
            {
                LaunchTarget(item.Pin.Target);
            }
        }

        private static void ActivateOrToggleSingleWindow(IntPtr h)
        {
            IntPtr fg = DockWin32.GetForegroundWindow();
            if (h == fg && !DockWin32.IsIconic(h))
            {
                DockWin32.ShowWindow(h, DockWin32.SW_MINIMIZE);
            }
            else
            {
                ActivateSingleWindow(h);
            }
        }

        private void HandleItemWheelSwitch(DockItemVisual item, List<IntPtr> valid, int delta)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastWheelSwitchAt).TotalMilliseconds < 140.0) return;
            _lastWheelSwitchAt = now;

            IntPtr fg = DockWin32.GetForegroundWindow();
            int curIdx = valid.IndexOf(fg);
            int step = delta > 0 ? -1 : 1;
            int nextIdx = curIdx >= 0
                ? (curIdx + step + valid.Count) % valid.Count
                : (_cycleWindowIndex++ % valid.Count);

            IntPtr target = valid[nextIdx];
            ActivateSingleWindow(target);

            if (_isWindowPickerOpen && _windowPicker != null && string.Equals(_windowPicker.AnchorKey, item.UniqueKey, StringComparison.Ordinal))
            {
                _windowPicker.RefreshEntries(GetValidAppWindows(item.Running), target);
            }
        }

        private void ToggleWindowPicker(DockItemVisual item, List<IntPtr> valid)
        {
            // Click same Dock icon while picker is open -> cleanly toggle closed
            if (_isWindowPickerOpen && _windowPicker != null && string.Equals(_windowPicker.AnchorKey, item.UniqueKey, StringComparison.Ordinal))
            {
                CloseWindowPicker();
                return;
            }

            // Guard against click-on-same-icon immediately after Deactivated closed it
            if (string.Equals(_lastPickerAnchorKey, item.UniqueKey, StringComparison.Ordinal) &&
                (DateTime.UtcNow - _pickerClosedAt).TotalMilliseconds < 280.0)
            {
                _lastPickerAnchorKey = null;
                return;
            }

            CloseWindowPicker();
            HideTooltip();

            double anchorCenterScreenDip = Left + (Width / 2.0) + item.BaseCenterOffset + item.SlotShift.X;
            double bottomAnchorDip = _screenTopDip + _screenHeightDip - 74.0;

            DockWindowPickerFlyout picker = null;
            picker = new DockWindowPickerFlyout(
                item.UniqueKey,
                item.DisplayName,
                item.IconSource,
                valid,
                DockWin32.GetForegroundWindow(),
                anchorCenterScreenDip,
                bottomAnchorDip,
                _screenLeftDip,
                _screenWidthDip,
                hwnd =>
                {
                    CloseWindowPicker();
                    ActivateSingleWindow(hwnd);
                },
                hwnd =>
                {
                    DockWin32.PostMessage(hwnd, DockWin32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                },
                () => GetValidAppWindows(item.Running),
                () =>
                {
                    if (_windowPicker == picker)
                    {
                        _windowPicker = null;
                        _isWindowPickerOpen = false;
                        _lastPickerAnchorKey = item.UniqueKey;
                        _pickerClosedAt = DateTime.UtcNow;
                        _mouseLeftAt = DateTime.UtcNow;
                    }
                    RefreshRunningAndIntelliHide();
                });

            _windowPicker = picker;
            _isWindowPickerOpen = true;
            _lastPickerAnchorKey = item.UniqueKey;
            picker.ShowAndAnimate();
        }

        private void CloseWindowPicker()
        {
            var picker = _windowPicker;
            _windowPicker = null;
            _isWindowPickerOpen = false;
            if (picker != null)
            {
                _lastPickerAnchorKey = picker.AnchorKey;
                _pickerClosedAt = DateTime.UtcNow;
                picker.DismissSilently();
            }
        }

        private static void LaunchTarget(string target)
        {
            DockWin32.SafeLaunch(target, false);
        }

        private static void PlayBounce(DockItemVisual item)
        {
            var kf = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(320) };
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.0)));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(-10, KeyTime.FromPercent(0.32), new CubicEase { EasingMode = EasingMode.EaseOut }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.70), new CubicEase { EasingMode = EasingMode.EaseIn }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(-3, KeyTime.FromPercent(0.86), new CubicEase { EasingMode = EasingMode.EaseOut }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1.0), new CubicEase { EasingMode = EasingMode.EaseIn }));
            item.Bounce.BeginAnimation(TranslateTransform.YProperty, kf);
        }

        private ContextMenu CreateDynamicItemContextMenu(DockItemVisual item)
        {
            var menu = new ContextMenu();
            menu.Opened += (s, e) =>
            {
                CloseWindowPicker();
                _isContextMenuOpen = true;
                HideTooltip();
                PopulateItemContextMenu(menu, item);
            };
            menu.Closed += (s, e) =>
            {
                _isContextMenuOpen = false;
                _mouseLeftAt = DateTime.UtcNow;
            };
            // Seed once so first-open layout sizing is ready immediately
            PopulateItemContextMenu(menu, item);
            return menu;
        }

        private void PopulateItemContextMenu(ContextMenu menu, DockItemVisual item)
        {
            menu.Items.Clear();

            if (item.Kind == DockItemKind.Launcher)
            {
                var mOpen = new MenuItem { Header = "打开全屏分组收纳篮 (" + _config.HotkeyName + ")" };
                mOpen.Click += (s, e) => _controller.ToggleLaunchpad();
                menu.Items.Add(mOpen);

                var mDesk = new MenuItem { Header = "一键显隐原生桌面图标 (" + _config.ToggleIconsHotkey + ")" };
                mDesk.Click += (s, e) => _controller.ToggleDesktopIconsWithRefresh();
                menu.Items.Add(mDesk);

                menu.Items.Add(new Separator());

                var mMag = new MenuItem { Header = "鼠标滑过波浪放大", IsCheckable = true, IsChecked = _config.DockMagnification };
                mMag.Click += (s, e) => SetMagnificationEnabled(mMag.IsChecked);
                menu.Items.Add(mMag);

                var mHide = new MenuItem { Header = "Dock 避让模式" };
                AddHideModeItem(mHide, "智能避让（窗口遮挡自动隐藏）", DockHideMode.IntelliHide);
                AddHideModeItem(mHide, "始终常驻底部", DockHideMode.AlwaysVisible);
                AddHideModeItem(mHide, "始终自动隐藏", DockHideMode.AlwaysAutoHide);
                menu.Items.Add(mHide);

                var mReplace = new MenuItem
                {
                    Header = "隐藏原生 Windows 任务栏（由本 Dock 取代）",
                    IsCheckable = true,
                    IsChecked = _config.HideNativeTaskbar
                };
                mReplace.Click += (s, e) => SetReplaceNativeTaskbar(mReplace.IsChecked);
                menu.Items.Add(mReplace);

                menu.Items.Add(new Separator());
                var mRefresh = new MenuItem { Header = "刷新界面（重置渲染 / 修复黑块）" };
                mRefresh.Click += (s, e) => _controller.TriggerSeamlessRelaunch();
                menu.Items.Add(mRefresh);

                var mExit = new MenuItem { Header = "退出收纳篮与 Dock（自动恢复原生任务栏）" };
                mExit.Click += (s, e) => Application.Current.Shutdown();
                menu.Items.Add(mExit);

                return;
            }

            List<IntPtr> validWindows = item.IsRunning ? GetValidAppWindows(item.Running) : new List<IntPtr>();

            if (item.Pin != null && string.Equals(item.Pin.Target, "action:taskview", StringComparison.OrdinalIgnoreCase))
            {
                var mTv = new MenuItem { Header = "打开任务视图 / 虚拟桌面 (Win+Tab)" };
                mTv.Click += (s, e) => DockWin32.TriggerWinChord(DockWin32.VK_TAB, false);
                menu.Items.Add(mTv);

                var mPrev = new MenuItem { Header = "切换到上一个虚拟桌面" };
                mPrev.Click += (s, e) => DockWin32.TriggerWinChord(DockWin32.VK_LEFT, true);
                menu.Items.Add(mPrev);

                var mNext = new MenuItem { Header = "切换到下一个虚拟桌面" };
                mNext.Click += (s, e) => DockWin32.TriggerWinChord(DockWin32.VK_RIGHT, true);
                menu.Items.Add(mNext);

                var mShowDesk = new MenuItem { Header = "一键显示桌面 (Win+D)" };
                mShowDesk.Click += (s, e) => DockWin32.TriggerWinChord(DockWin32.VK_D, false);
                menu.Items.Add(mShowDesk);
                menu.Items.Add(new Separator());
            }
            else
            {
                if (validWindows.Count >= 2)
                {
                    IntPtr fg = DockWin32.GetForegroundWindow();
                    for (int i = 0; i < validWindows.Count; i++)
                    {
                        IntPtr targetHwnd = validWindows[i];
                        string title = DockWin32.GetWindowTitleSafe(targetHwnd, item.DisplayName);
                        if (title.Length > 42) title = title.Substring(0, 41) + "…";
                        if (DockWin32.IsIconic(targetHwnd)) title += "（最小化）";
                        var mWin = new MenuItem
                        {
                            Header = title,
                            IsChecked = (targetHwnd == fg)
                        };
                        mWin.Click += (s, e) => ActivateSingleWindow(targetHwnd);
                        menu.Items.Add(mWin);
                    }
                    menu.Items.Add(new Separator());
                }

                var mLaunch = new MenuItem { Header = validWindows.Count > 0 ? "打开新窗口" : "打开 " + item.DisplayName };
                mLaunch.Click += (s, e) =>
                {
                    if (item.Pin != null) LaunchTarget(item.Pin.Target);
                    else if (item.Running != null && !string.IsNullOrEmpty(item.Running.ExePath)) LaunchTarget(item.Running.ExePath);
                };
                menu.Items.Add(mLaunch);
            }

            if (item.Kind == DockItemKind.RunningDynamic && item.Running != null)
            {
                var mPin = new MenuItem { Header = "固定到右侧常用区" };
                mPin.Click += (s, e) => PinRunningApp(item.Running);
                menu.Items.Add(mPin);
            }

            if (item.Kind == DockItemKind.Pinned && item.Pin != null)
            {
                var mLeft = new MenuItem { Header = "向左移动一位" };
                mLeft.Click += (s, e) => MovePinOrder(item.Pin, -1);
                menu.Items.Add(mLeft);

                var mRight = new MenuItem { Header = "向右移动一位" };
                mRight.Click += (s, e) => MovePinOrder(item.Pin, 1);
                menu.Items.Add(mRight);

                var mUnpin = new MenuItem { Header = "从常用区移除" };
                mUnpin.Click += (s, e) =>
                {
                    _pins.Remove(item.Pin);
                    DockConfigStore.SavePins(_pins);
                    ForceRebuild();
                };
                menu.Items.Add(mUnpin);
            }

            if (validWindows.Count > 0)
            {
                menu.Items.Add(new Separator());
                var mClose = new MenuItem
                {
                    Header = validWindows.Count >= 2
                        ? ("关闭全部 " + validWindows.Count + " 个窗口")
                        : "关闭窗口"
                };
                mClose.Click += (s, e) =>
                {
                    foreach (var h in validWindows)
                        DockWin32.PostMessage(h, DockWin32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                };
                menu.Items.Add(mClose);
            }
        }

        private void AddHideModeItem(MenuItem parent, string title, DockHideMode mode)
        {
            var sub = new MenuItem { Header = title, IsCheckable = true, IsChecked = _config.DockHideMode == mode };
            sub.Click += (s, e) => SetHideMode(mode);
            parent.Items.Add(sub);
        }

        private void PinRunningApp(RunningAppGroup app)
        {
            if (app == null || string.IsNullOrEmpty(app.ExePath)) return;
            if (_pins.Any(p => (!string.IsNullOrEmpty(p.ResolvedExePath) && p.ResolvedExePath.Equals(app.ExePath, StringComparison.OrdinalIgnoreCase)) ||
                               p.MatchKey.Equals(app.Key, StringComparison.OrdinalIgnoreCase))) return;
            _pins.Add(new DockPinEntry
            {
                Id = "pin_" + DateTime.UtcNow.Ticks.ToString("x"),
                Name = app.DisplayName,
                Target = app.ExePath,
                MatchKey = app.ProcessName.ToLowerInvariant(),
                ResolvedExePath = DockWin32.ResolveShortcutTarget(app.ExePath)
            });
            DockConfigStore.SavePins(_pins);
            ForceRebuild();
        }

        private void MovePinOrder(DockPinEntry pin, int delta)
        {
            int idx = _pins.IndexOf(pin);
            int dst = idx + delta;
            if (idx < 0 || dst < 0 || dst >= _pins.Count) return;
            _pins.RemoveAt(idx);
            _pins.Insert(dst, pin);
            DockConfigStore.SavePins(_pins);
            ForceRebuild();
        }

        private void OnDockDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDockDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;

            foreach (var f in files)
            {
                if (string.IsNullOrWhiteSpace(f) || (!File.Exists(f) && !Directory.Exists(f))) continue;
                string name = Path.GetFileNameWithoutExtension(f);
                string match = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                if (Directory.Exists(f)) { name = new DirectoryInfo(f).Name; match = ""; }
                _pins.Add(new DockPinEntry
                {
                    Id = "pin_" + DateTime.UtcNow.Ticks.ToString("x"),
                    Name = name,
                    Target = f,
                    MatchKey = match,
                    ResolvedExePath = DockWin32.ResolveShortcutTarget(f)
                });
            }
            DockConfigStore.SavePins(_pins);
            ForceRebuild();
        }

        private void EnsureRenderingHook(bool attach)
        {
            if (attach && !_isRenderingHooked)
            {
                _isRenderingHooked = true;
                _lastRenderSec = _renderClock.Elapsed.TotalSeconds;
                CompositionTarget.Rendering += OnCompositionRendering;
            }
            else if (!attach && _isRenderingHooked)
            {
                _isRenderingHooked = false;
                CompositionTarget.Rendering -= OnCompositionRendering;
            }
        }

        private void OnCompositionRendering(object sender, EventArgs e)
        {
            if (_itemVisuals.Count == 0) { EnsureRenderingHook(false); return; }

            double nowSec = _renderClock.Elapsed.TotalSeconds;
            double dt = nowSec - _lastRenderSec;
            _lastRenderSec = nowSec;
            if (dt <= 0.0 || dt > 0.08) dt = 0.016;

            // Frame-rate independent exponential smoothing (silky at 60Hz, 120Hz, 165Hz, 240Hz)
            double alpha = 1.0 - Math.Exp(-dt * 26.0);

            bool magEnabled = _config.DockMagnification && _isHovered && !_isHiddenByIntelli;
            double dockCenterX = Width / 2.0;
            double mouseOffset = -99999.0;

            if (magEnabled)
            {
                DockWin32.POINT pt;
                if (DockWin32.GetCursorPos(out pt))
                    mouseOffset = ((pt.X / _dpiScale) - Left) - dockCenterX;
            }

            bool anyAnimating = false;
            for (int i = 0; i < _itemVisuals.Count; i++)
            {
                var item = _itemVisuals[i];
                double target = 1.0;

                if (magEnabled)
                {
                    // CRITICAL: compute Gaussian strictly from STATIC BaseCenterOffset!
                    // Using post-layout TranslatePoint created a positive feedback loop that made the Dock jitter violently.
                    double dx = mouseOffset - item.BaseCenterOffset;
                    double gauss = Math.Exp(-(dx * dx) / (2.0 * MagSigma * MagSigma));
                    target = 1.0 + MaxScaleBoost * gauss;
                }

                item.TargetScale = target;
                double diff = item.TargetScale - item.CurrentScale;
                if (Math.Abs(diff) > 0.0012)
                {
                    item.CurrentScale += diff * alpha;
                    anyAnimating = true;
                }
                else
                {
                    item.CurrentScale = item.TargetScale;
                }
            }

            ApplyStripTransforms();

            if (_hoveredItem != null && _tooltipPill.Opacity > 0.05)
                UpdateTooltipPosition(_hoveredItem);

            if (!_isHovered && !anyAnimating)
                EnsureRenderingHook(false);
        }

        private void UpdateHoveredTooltipFromCursor(double mouseXWindow)
        {
            double dockCenterX = Width / 2.0;
            DockItemVisual best = null;
            double bestDist = double.MaxValue;

            for (int i = 0; i < _itemVisuals.Count; i++)
            {
                var it = _itemVisuals[i];
                double itemCenterX = dockCenterX + it.BaseCenterOffset + it.SlotShift.X;
                double halfHit = (BaseSlotWidth + (it.CurrentScale - 1.0) * BaseIconSize * 1.02) / 2.0;
                double d = Math.Abs(mouseXWindow - itemCenterX);
                if (d <= halfHit && d < bestDist)
                {
                    bestDist = d;
                    best = it;
                }
            }

            if (best != _hoveredItem)
            {
                _hoveredItem = best;
                if (best != null) ShowTooltipForItem(best);
                else HideTooltip();
            }
        }

        private void ShowTooltipForItem(DockItemVisual item)
        {
            string label = item.DisplayName;
            if (item.IsRunning && item.Running != null && item.Running.Hwnds.Count >= 2)
            {
                int count = GetValidAppWindows(item.Running).Count;
                if (count >= 2) label = item.DisplayName + " · " + count + " 个窗口";
            }
            _tooltipText.Text = label;
            _tooltipPill.UpdateLayout();
            UpdateTooltipPosition(item);
            _tooltipPill.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(85)));
        }

        private void UpdateTooltipPosition(DockItemVisual item)
        {
            if (item == null) return;
            try
            {
                double centerX = (Width / 2.0) + item.BaseCenterOffset + item.SlotShift.X;
                double tipW = _tooltipPill.ActualWidth > 0 ? _tooltipPill.ActualWidth : 70;
                double x = centerX - tipW / 2.0;
                if (x < 8) x = 8;
                if (x + tipW > Width - 8) x = Width - tipW - 8;
                _tooltipMove.X = x;
                _tooltipMove.Y = -Math.Max(0, (item.CurrentScale - 1.0) * BaseIconSize * 1.10);
            }
            catch { }
        }

        private void HideTooltip()
        {
            _tooltipPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(75)));
        }

        public void SetStandbyPaused(bool paused)
        {
            if (paused)
            {
                CloseWindowPicker();
                EnsureRenderingHook(false);
                _pollTimer.Stop();
                _edgeTimer.Stop();
                _isHovered = false;
                _hoveredItem = null;
                HideTooltip();
            }
            else
            {
                _pollTimer.Start();
                _edgeTimer.Start();
                RefreshRunningAndIntelliHide();
            }
        }

        public void ShutdownDock()
        {
            ShutdownDock(true);
        }

        public void ShutdownDock(bool restoreNativeTaskbar)
        {
            CloseWindowPicker();
            EnsureRenderingHook(false);
            _pollTimer.Stop();
            _edgeTimer.Stop();
            // Restore Windows native taskbar when genuinely exiting; skip during seamless hot-relaunch to avoid flicker!
            if (restoreNativeTaskbar && _config.HideNativeTaskbar)
                DockWin32.SetNativeTaskbarHidden(false);
            try { Close(); } catch { }
        }
    }

    // Lightweight on-demand frosted-glass window picker for multi-window Dock apps (zero persistent bitmaps/surfaces)
    class DockWindowPickerFlyout : Window
    {
        private const double PickerWidthDip = 316.0;

        private static readonly Brush CardBg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(236, 20, 24, 36)));
        private static readonly Brush CardBorder = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(105, 255, 255, 255)));
        private static readonly Brush DividerBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(38, 255, 255, 255)));
        private static readonly Brush HitCatchBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(1, 0, 0, 0)));
        private static readonly Brush RowHoverBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(44, 255, 255, 255)));
        private static readonly Brush RowActiveBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(42, 56, 189, 248)));
        private static readonly Brush RowActiveHoverBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(68, 56, 189, 248)));
        private static readonly Brush DotActiveBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(56, 189, 248)));
        private static readonly Brush DotNormalBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(190, 226, 232, 240)));
        private static readonly Brush DotMinBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(115, 148, 163, 184)));
        private static readonly Brush BadgeBg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(40, 56, 189, 248)));
        private static readonly Brush BadgeFg = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(125, 211, 252)));
        private static readonly Brush MinTagBg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(32, 255, 255, 255)));
        private static readonly Brush MinTagFg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(185, 203, 213, 225)));
        private static readonly Brush CloseHoverBg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(210, 239, 68, 68)));
        private static readonly Brush CloseIdleFg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(170, 203, 213, 225)));
        private static readonly Brush TitleNormalFg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(242, 248, 250, 252)));
        private static readonly Brush TitleMinFg = FreezeBrush(new SolidColorBrush(MediaColor.FromArgb(175, 203, 213, 225)));
        private static readonly MediaFontFamily UiFont = new MediaFontFamily("Microsoft YaHei UI");

        private static Brush FreezeBrush(Brush b)
        {
            if (b != null && b.CanFreeze) b.Freeze();
            return b;
        }

        public string AnchorKey { get; private set; }

        private readonly string _appName;
        private readonly double _anchorCenterX;
        private readonly double _bottomAnchorY;
        private readonly double _screenLeft;
        private readonly double _screenWidth;
        private readonly Action<IntPtr> _onActivate;
        private readonly Action<IntPtr> _onCloseWindow;
        private readonly Func<List<IntPtr>> _getLatestWindows;
        private readonly Action _onClosed;

        private readonly Border _card;
        private readonly TranslateTransform _slide = new TranslateTransform(0, 8);
        private readonly TextBlock _countBadgeText;
        private readonly StackPanel _rowsPanel;
        private DispatcherTimer _postCloseRefreshTimer;
        private bool _closing = false;

        public DockWindowPickerFlyout(
            string anchorKey,
            string appName,
            BitmapSource iconSource,
            List<IntPtr> windows,
            IntPtr foregroundHwnd,
            double anchorCenterX,
            double bottomAnchorY,
            double screenLeft,
            double screenWidth,
            Action<IntPtr> onActivate,
            Action<IntPtr> onCloseWindow,
            Func<List<IntPtr>> getLatestWindows,
            Action onClosed)
        {
            AnchorKey = anchorKey;
            _appName = appName ?? "";
            _anchorCenterX = anchorCenterX;
            _bottomAnchorY = bottomAnchorY;
            _screenLeft = screenLeft;
            _screenWidth = screenWidth;
            _onActivate = onActivate;
            _onCloseWindow = onCloseWindow;
            _getLatestWindows = getLatestWindows;
            _onClosed = onClosed;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = PickerWidthDip;
            SizeToContent = SizeToContent.Height;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            Title = "DesktopGlassBoxWindowPicker";

            var headerGrid = new Grid { Margin = new Thickness(4, 2, 4, 7) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (iconSource != null)
            {
                var iconImg = new System.Windows.Controls.Image
                {
                    Source = iconSource,
                    Width = 16,
                    Height = 16,
                    Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 7, 0)
                };
                RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
                Grid.SetColumn(iconImg, 0);
                headerGrid.Children.Add(iconImg);
            }

            var headerTitle = new TextBlock
            {
                Text = _appName,
                FontFamily = UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = System.Windows.Media.Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(headerTitle, 1);
            headerGrid.Children.Add(headerTitle);

            _countBadgeText = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Foreground = BadgeFg
            };
            var countBadge = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6.5, 1.5, 6.5, 2),
                Background = BadgeBg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                Child = _countBadgeText
            };
            Grid.SetColumn(countBadge, 2);
            headerGrid.Children.Add(countBadge);

            var sep = new Border
            {
                Height = 1,
                Background = DividerBrush,
                Margin = new Thickness(2, 0, 2, 6)
            };

            _rowsPanel = new StackPanel { Orientation = Orientation.Vertical };
            var scroller = new ScrollViewer
            {
                Content = _rowsPanel,
                MaxHeight = 308,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var body = new StackPanel { Orientation = Orientation.Vertical };
            body.Children.Add(headerGrid);
            body.Children.Add(sep);
            body.Children.Add(scroller);

            _card = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = CardBg,
                BorderBrush = CardBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 8, 8, 8),
                Opacity = 0.0,
                RenderTransform = _slide,
                Child = body
            };

            Content = _card;

            SourceInitialized += (s, e) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int ex = DockWin32.GetWindowLong(hwnd, DockWin32.GWL_EXSTYLE);
                ex |= DockWin32.WS_EX_TOOLWINDOW;
                DockWin32.SetWindowLong(hwnd, DockWin32.GWL_EXSTYLE, ex);
            };

            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    DismissAndNotify();
                }
            };

            Deactivated += (s, e) =>
            {
                if (!_closing) DismissAndNotify();
            };

            PopulateRows(windows, foregroundHwnd);
        }

        public void ShowAndAnimate()
        {
            PositionAboveAnchor();
            Show();
            Activate();
            PositionAboveAnchor();

            var opAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(115))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var slideAnim = new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(125))
            {
                EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut }
            };
            Timeline.SetDesiredFrameRate(opAnim, Program.NativeRefreshRate);
            Timeline.SetDesiredFrameRate(slideAnim, Program.NativeRefreshRate);
            _card.BeginAnimation(OpacityProperty, opAnim);
            _slide.BeginAnimation(TranslateTransform.YProperty, slideAnim);
        }

        public void RefreshEntries(List<IntPtr> windows, IntPtr foregroundHwnd)
        {
            if (_closing) return;
            if (windows == null || windows.Count < 2)
            {
                DismissAndNotify();
                return;
            }
            PopulateRows(windows, foregroundHwnd);
            PositionAboveAnchor();
        }

        public void DismissSilently()
        {
            if (_closing) return;
            _closing = true;
            StopPostCloseTimer();
            _rowsPanel.Children.Clear();
            try { Close(); } catch { }
        }

        private void DismissAndNotify()
        {
            if (_closing) return;
            _closing = true;
            StopPostCloseTimer();
            _rowsPanel.Children.Clear();
            try { Close(); } catch { }
            try { if (_onClosed != null) _onClosed(); } catch { }
        }

        private void StopPostCloseTimer()
        {
            if (_postCloseRefreshTimer != null)
            {
                _postCloseRefreshTimer.Stop();
                _postCloseRefreshTimer = null;
            }
        }

        private void SchedulePostCloseRefresh()
        {
            StopPostCloseTimer();
            _postCloseRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(170) };
            _postCloseRefreshTimer.Tick += (s, e) =>
            {
                StopPostCloseTimer();
                if (_closing) return;
                var latest = _getLatestWindows != null ? _getLatestWindows() : null;
                if (latest == null || latest.Count < 2)
                {
                    DismissAndNotify();
                }
                else
                {
                    PopulateRows(latest, DockWin32.GetForegroundWindow());
                    PositionAboveAnchor();
                }
            };
            _postCloseRefreshTimer.Start();
        }

        private void PositionAboveAnchor()
        {
            try
            {
                if (IsLoaded) UpdateLayout();
                _card.Measure(new System.Windows.Size(PickerWidthDip, 420));
                double h = (IsLoaded && ActualHeight > 10) ? ActualHeight : _card.DesiredSize.Height;
                if (h < 50) h = 100;

                double left = _anchorCenterX - (PickerWidthDip / 2.0);
                double minLeft = _screenLeft + 10.0;
                double maxLeft = _screenLeft + _screenWidth - PickerWidthDip - 10.0;
                if (left < minLeft) left = minLeft;
                if (left > maxLeft) left = maxLeft;

                Left = Math.Round(left);
                Top = Math.Round(Math.Max(12.0, _bottomAnchorY - h));
            }
            catch { }
        }

        private void PopulateRows(List<IntPtr> windows, IntPtr foregroundHwnd)
        {
            _rowsPanel.Children.Clear();
            int count = windows != null ? windows.Count : 0;
            _countBadgeText.Text = count + " 个窗口";
            if (count == 0) return;

            for (int i = 0; i < count; i++)
            {
                IntPtr hwnd = windows[i];
                bool isFg = (hwnd == foregroundHwnd);
                bool isMin = DockWin32.IsIconic(hwnd);
                string title = DockWin32.GetWindowTitleSafe(hwnd, _appName);

                var rowGrid = new Grid { MinHeight = 34 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var dot = new Border
                {
                    Width = isFg ? 6.5 : 5.0,
                    Height = isFg ? 6.5 : 5.0,
                    CornerRadius = new CornerRadius(3.5),
                    Background = isFg ? DotActiveBrush : (isMin ? DotMinBrush : DotNormalBrush),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(dot, 0);
                rowGrid.Children.Add(dot);

                var titleTb = new TextBlock
                {
                    Text = title,
                    ToolTip = title,
                    FontFamily = UiFont,
                    FontSize = 12.2,
                    FontWeight = isFg ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = isMin ? TitleMinFg : TitleNormalFg,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(4, 0, 6, 0)
                };
                Grid.SetColumn(titleTb, 1);
                rowGrid.Children.Add(titleTb);

                if (isMin)
                {
                    var minTag = new Border
                    {
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(5, 1, 5, 1.5),
                        Background = MinTagBg,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0),
                        Child = new TextBlock
                        {
                            Text = "最小化",
                            FontFamily = UiFont,
                            FontSize = 9.5,
                            Foreground = MinTagFg
                        }
                    };
                    Grid.SetColumn(minTag, 2);
                    rowGrid.Children.Add(minTag);
                }

                var closeGlyph = new TextBlock
                {
                    Text = "×",
                    FontFamily = UiFont,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = CloseIdleFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, -1, 0, 0)
                };
                var closeBtn = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(6),
                    Background = HitCatchBrush,
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "关闭此窗口",
                    Child = closeGlyph
                };
                closeBtn.MouseEnter += (s, e) =>
                {
                    closeBtn.Background = CloseHoverBg;
                    closeGlyph.Foreground = System.Windows.Media.Brushes.White;
                };
                closeBtn.MouseLeave += (s, e) =>
                {
                    closeBtn.Background = HitCatchBrush;
                    closeGlyph.Foreground = CloseIdleFg;
                };
                closeBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                closeBtn.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (_onCloseWindow != null) _onCloseWindow(hwnd);
                    SchedulePostCloseRefresh();
                };
                Grid.SetColumn(closeBtn, 3);
                rowGrid.Children.Add(closeBtn);

                Brush baseRowBg = isFg ? RowActiveBrush : HitCatchBrush;
                var rowBorder = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(5, 2, 6, 2),
                    Margin = new Thickness(0, 1, 0, 1),
                    Background = baseRowBg,
                    Cursor = Cursors.Hand,
                    Child = rowGrid
                };
                rowBorder.MouseEnter += (s, e) => rowBorder.Background = isFg ? RowActiveHoverBrush : RowHoverBrush;
                rowBorder.MouseLeave += (s, e) => rowBorder.Background = baseRowBg;
                rowBorder.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (_onActivate != null) _onActivate(hwnd);
                };

                _rowsPanel.Children.Add(rowBorder);
            }
        }
    }
}
