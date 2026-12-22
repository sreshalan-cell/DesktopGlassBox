using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;
using MediaPoint = System.Windows.Point;

namespace DesktopGlassBox
{
    public static class Program
    {
        private static Mutex _mutex;
        public static int NativeRefreshRate = 120;

        [STAThread]
        public static void Main(string[] args)
        {
            bool isRelaunch = args != null && args.Any(a => string.Equals(a, "--relaunch", StringComparison.OrdinalIgnoreCase));
            bool createdNew = false;
            for (int attempt = 0; attempt < (isRelaunch ? 35 : 1); attempt++)
            {
                _mutex = new Mutex(true, "Local\\DesktopGlassBox_SingleInstance_v2", out createdNew);
                if (createdNew) break;
                try { _mutex.Dispose(); } catch { }
                _mutex = null;
                if (isRelaunch) Thread.Sleep(120);
            }
            if (!createdNew)
            {
                if (!isRelaunch)
                {
                    IntPtr existing = NativeMethods.FindWindow(null, "DesktopGlassBoxHost");
                    if (existing != IntPtr.Zero)
                        NativeMethods.PostMessage(existing, NativeMethods.WM_TOGGLE_GLASSBOX, IntPtr.Zero, IntPtr.Zero);
                }
                return;
            }

            try { NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); }
            catch { try { NativeMethods.SetProcessDPIAware(); } catch { } }

            bool startVisible = args != null && args.Any(a => string.Equals(a, "--show", StringComparison.OrdinalIgnoreCase));

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            NativeRefreshRate = NativeMethods.GetPrimaryDisplayRefreshRate();
            Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(Timeline),
                new FrameworkPropertyMetadata { DefaultValue = NativeRefreshRate });

            var controller = new LaunchpadController(app, startVisible);
            app.Exit += (s, e) =>
            {
                controller.Dispose();
                if (_mutex != null)
                {
                    try { _mutex.ReleaseMutex(); } catch { }
                    try { _mutex.Dispose(); } catch { }
                    _mutex = null;
                }
            };
            app.Run();
            GC.KeepAlive(_mutex);
        }
    }

    enum GlassStyleMode
    {
        Frosted = 0,
        Light = 1,
        Dark = 2
    }

    class GroupModel
    {
        public string Id;
        public string Name;
        public string AccentHex;
        public bool IsInbox; // Special "新加入 / 未分组" island
        public int CustomRows = 0; // 0 = auto, 1..8 = user-defined row count for this basket
        public List<string> ItemPaths = new List<string>();
    }

    class AppConfig
    {
        public string HotkeyName = "F4";
        public string ToggleIconsHotkey = "Shift+F4";
        public GlassStyleMode GlassMode = GlassStyleMode.Frosted;
        public bool DockEnabled = true;
        public DockHideMode DockHideMode = DockHideMode.IntelliHide;
        public bool DockMagnification = true;
        public bool HideNativeTaskbar = true;
        public bool TopBarEnabled = true;
        public TopBarLayoutMode TopBarMode = TopBarLayoutMode.IntelliHide;
        public TopBarVisualStyle TopBarStyle = TopBarVisualStyle.Transparent;
        public TopBarInkMode TopBarInk = TopBarInkMode.Auto;
        public bool TopBarShowSeconds = false;
        public int LaunchpadScalePercent = 100;

        public static int ClampLaunchpadScale(int pct)
        {
            if (pct < 70) return 70;
            if (pct > 135) return 135;
            return (int)(Math.Round(pct / 5.0) * 5);
        }

        private static string ConfigPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini"); } }
        private static string GroupsPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "groups.txt"); } }

        public static AppConfig Load()
        {
            var cfg = new AppConfig();
            try
            {
                if (File.Exists(ConfigPath))
                {
                    foreach (var line in File.ReadAllLines(ConfigPath, Encoding.UTF8))
                    {
                        var t = line.Trim();
                        if (string.IsNullOrEmpty(t) || t.StartsWith("#")) continue;
                        int idx = t.IndexOf('=');
                        if (idx <= 0) continue;
                        string key = t.Substring(0, idx).Trim();
                        string val = t.Substring(idx + 1).Trim();
                        if (key.Equals("Hotkey", StringComparison.OrdinalIgnoreCase)) cfg.HotkeyName = val;
                        else if (key.Equals("ToggleIconsHotkey", StringComparison.OrdinalIgnoreCase)) cfg.ToggleIconsHotkey = val;
                        else if (key.Equals("GlassMode", StringComparison.OrdinalIgnoreCase))
                        {
                            GlassStyleMode gm;
                            if (Enum.TryParse(val, true, out gm)) cfg.GlassMode = gm;
                        }
                        else if (key.Equals("DockEnabled", StringComparison.OrdinalIgnoreCase))
                        {
                            bool b;
                            if (bool.TryParse(val, out b)) cfg.DockEnabled = b;
                        }
                        else if (key.Equals("DockHideMode", StringComparison.OrdinalIgnoreCase))
                        {
                            DockHideMode dm;
                            if (Enum.TryParse(val, true, out dm)) cfg.DockHideMode = dm;
                        }
                        else if (key.Equals("DockMagnification", StringComparison.OrdinalIgnoreCase))
                        {
                            bool b;
                            if (bool.TryParse(val, out b)) cfg.DockMagnification = b;
                        }
                        else if (key.Equals("HideNativeTaskbar", StringComparison.OrdinalIgnoreCase))
                        {
                            bool b;
                            if (bool.TryParse(val, out b)) cfg.HideNativeTaskbar = b;
                        }
                        else if (key.Equals("TopBarEnabled", StringComparison.OrdinalIgnoreCase))
                        {
                            bool b;
                            if (bool.TryParse(val, out b)) cfg.TopBarEnabled = b;
                        }
                        else if (key.Equals("TopBarMode", StringComparison.OrdinalIgnoreCase))
                        {
                            TopBarLayoutMode tm;
                            if (Enum.TryParse(val, true, out tm)) cfg.TopBarMode = tm;
                        }
                        else if (key.Equals("TopBarStyle", StringComparison.OrdinalIgnoreCase))
                        {
                            TopBarVisualStyle ts;
                            if (Enum.TryParse(val, true, out ts)) cfg.TopBarStyle = ts;
                        }
                        else if (key.Equals("TopBarInk", StringComparison.OrdinalIgnoreCase))
                        {
                            TopBarInkMode ti;
                            if (Enum.TryParse(val, true, out ti)) cfg.TopBarInk = ti;
                        }
                        else if (key.Equals("TopBarShowSeconds", StringComparison.OrdinalIgnoreCase))
                        {
                            bool b;
                            if (bool.TryParse(val, out b)) cfg.TopBarShowSeconds = b;
                        }
                        else if (key.Equals("LaunchpadScalePercent", StringComparison.OrdinalIgnoreCase))
                        {
                            int sp;
                            if (int.TryParse(val, out sp)) cfg.LaunchpadScalePercent = ClampLaunchpadScale(sp);
                        }
                    }
                }
            }
            catch { }
            return cfg;
        }

        public void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# DesktopGlassBox v3 Bento Configuration");
                sb.AppendLine("Hotkey=" + HotkeyName);
                sb.AppendLine("ToggleIconsHotkey=" + ToggleIconsHotkey);
                sb.AppendLine("GlassMode=" + GlassMode.ToString());
                sb.AppendLine("DockEnabled=" + DockEnabled.ToString());
                sb.AppendLine("DockHideMode=" + DockHideMode.ToString());
                sb.AppendLine("DockMagnification=" + DockMagnification.ToString());
                sb.AppendLine("HideNativeTaskbar=" + HideNativeTaskbar.ToString());
                sb.AppendLine("TopBarEnabled=" + TopBarEnabled.ToString());
                sb.AppendLine("TopBarMode=" + TopBarMode.ToString());
                sb.AppendLine("TopBarStyle=" + TopBarStyle.ToString());
                sb.AppendLine("TopBarInk=" + TopBarInk.ToString());
                sb.AppendLine("TopBarShowSeconds=" + TopBarShowSeconds.ToString());
                sb.AppendLine("LaunchpadScalePercent=" + ClampLaunchpadScale(LaunchpadScalePercent).ToString());
                File.WriteAllText(ConfigPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        public static bool HasSavedGroups()
        {
            return File.Exists(GroupsPath);
        }

        public static List<GroupModel> LoadGroups()
        {
            var groups = new List<GroupModel>();
            if (!File.Exists(GroupsPath)) return groups;
            try
            {
                GroupModel current = null;
                foreach (var raw in File.ReadAllLines(GroupsPath, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                    if (line.StartsWith("[GROUP|") && line.EndsWith("]"))
                    {
                        string inner = line.Substring(7, line.Length - 8);
                        string[] parts = inner.Split('|');
                        if (parts.Length >= 3)
                        {
                            int customRows = 0;
                            if (parts.Length >= 4)
                            {
                                int parsedRows;
                                if (int.TryParse(parts[3], out parsedRows) && parsedRows >= 1 && parsedRows <= 8)
                                    customRows = parsedRows;
                            }
                            current = new GroupModel
                            {
                                Id = parts[0],
                                Name = parts[1],
                                AccentHex = parts[2],
                                IsInbox = parts[0].Equals("inbox", StringComparison.OrdinalIgnoreCase),
                                CustomRows = customRows
                            };
                            groups.Add(current);
                        }
                    }
                    else if (current != null)
                    {
                        if (line.Equals("__EMPTY__", StringComparison.OrdinalIgnoreCase))
                            current.ItemPaths.Add("");
                        else
                            current.ItemPaths.Add(line);
                    }
                }
            }
            catch { }
            return groups;
        }

        public static void SaveGroups(List<GroupModel> groups)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# DesktopGlassBox v3 Bento Groups (desktop files are NEVER moved)");
                foreach (var g in groups)
                {
                    string safeName = (g.Name ?? "未命名分组").Replace("|", " ").Replace("]", "").Trim();
                    if (string.IsNullOrEmpty(safeName)) safeName = "未命名分组";
                    if (!g.IsInbox && g.CustomRows >= 1 && g.CustomRows <= 8)
                        sb.AppendLine(string.Format("[GROUP|{0}|{1}|{2}|{3}]", g.Id, safeName, g.AccentHex ?? "#60C3FF", g.CustomRows));
                    else
                        sb.AppendLine(string.Format("[GROUP|{0}|{1}|{2}]", g.Id, safeName, g.AccentHex ?? "#60C3FF"));
                    foreach (var p in g.ItemPaths)
                    {
                        if (string.IsNullOrWhiteSpace(p)) sb.AppendLine("__EMPTY__");
                        else sb.AppendLine(p);
                    }
                }
                File.WriteAllText(GroupsPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        public static void ClearGroups()
        {
            try { if (File.Exists(GroupsPath)) File.Delete(GroupsPath); } catch { }
        }
    }

    class DesktopEntry
    {
        public string FullPath;
        public string DisplayName;
        public string SearchAliases = "";
        public bool IsVirtualSystem;
        public bool IsRecycleBin;
        public bool IsDirectory;
        public bool IsShortcut;
        public BitmapSource IconImage;
    }

    class LaunchpadController : IDisposable
    {
        private const int HOTKEY_ID = 0x51A0;
        private const int HOTKEY_TOGGLE_ICONS_ID = 0x51A1;
        private const string AUTOSTART_REG = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AUTOSTART_NAME = "DesktopGlassBox";

        private static readonly string[] PaletteColors =
        {
            "#5CE1E6", "#4ADE80", "#C084FC", "#FBBF24", "#FB7185", "#93C5FD", "#38BDF8", "#F472B6"
        };

        private readonly Application _app;
        private readonly AppConfig _config;
        private readonly HwndSource _hotkeyHost;
        private readonly Forms.NotifyIcon _trayIcon;
        private readonly Forms.ContextMenuStrip _trayMenu;
        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private readonly DispatcherTimer _refreshDebounce;
        private readonly DispatcherTimer _memoryTrimTimer;
        private readonly DispatcherTimer _idleTrimTimer;
        private readonly DispatcherTimer _recoveryTimer;
        private IntPtr _suspendNotifyHandle = IntPtr.Zero;
        private IntPtr _displayPowerNotifyHandle = IntPtr.Zero;
        private bool _isStandbyPaused = false;
        private bool _isDisplayOff = false;
        private bool _pendingProcessRespawn = false;
        private bool _skipRestoreSystemOnDispose = false;
        private DateTime _standbyEnteredUtc = DateTime.MinValue;
        private DateTime _lastRecoveryUtc = DateTime.MinValue;

        private readonly Dictionary<string, DesktopEntry> _entryMap = new Dictionary<string, DesktopEntry>(StringComparer.OrdinalIgnoreCase);
        private List<GroupModel> _groups = new List<GroupModel>();
        private bool _iconsLoaded = false;
        private BentoWindow _window;
        private MacDockWindow _dock;
        private MacTopBarWindow _topBar;
        private DateTime _lastToggle = DateTime.MinValue;

        public bool IsLaunchpadOpen { get { return _window != null && _window.IsOpen; } }

        public LaunchpadController(Application app, bool startVisible)
        {
            _app = app;
            _config = AppConfig.Load();

            var p = new HwndSourceParameters("DesktopGlassBoxHost")
            {
                Width = 0, Height = 0, PositionX = -32000, PositionY = -32000, WindowStyle = 0
            };
            _hotkeyHost = new HwndSource(p);
            _hotkeyHost.AddHook(HotkeyWndProc);
            RegisterConfiguredHotkey();
            RegisterPowerAndSessionNotifications();

            _recoveryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _recoveryTimer.Tick += (s, e) =>
            {
                _recoveryTimer.Stop();
                ExecuteStandbyRecovery();
            };

            _refreshDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _refreshDebounce.Tick += (s, e) =>
            {
                _refreshDebounce.Stop();
                bool isOpen = _window != null && _window.IsOpen;
                ReloadDesktopItems(isOpen);
                if (isOpen && _window != null) _window.RefreshData(_groups, _entryMap);
            };

            _memoryTrimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _memoryTrimTimer.Tick += (s, e) =>
            {
                _memoryTrimTimer.Stop();
                if (_window == null || !_window.IsOpen)
                {
                    ReleaseHeavyAssets();
                    TrimMemory();
                }
            };

            _trayMenu = BuildTrayMenu();
            _trayIcon = new Forms.NotifyIcon
            {
                Text = "桌面液态玻璃分组收纳篮 (" + _config.HotkeyName + " 呼出)",
                Icon = CreateTrayIcon(),
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) ToggleLaunchpad();
            };

            SetupWatchers();
            ReloadDesktopItems(false);

            _dock = new MacDockWindow(this, _config);
            if (_config.DockEnabled) _dock.Show();

            _topBar = new MacTopBarWindow(this, _config);
            if (_config.TopBarEnabled) _topBar.Show();

            _idleTrimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(120) };
            _idleTrimTimer.Tick += (s, e) =>
            {
                if (_window == null || !_window.IsOpen) TrimMemoryLight();
            };
            _idleTrimTimer.Start();

            if (startVisible)
                _app.Dispatcher.BeginInvoke((Action)(() => OpenLaunchpad()), DispatcherPriority.ApplicationIdle);
            else
            {
                // Trim one-time startup cold pages once so Task Manager stays ~8-12 MB, without recurring 22s page eviction!
                var initTrim = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
                initTrim.Tick += (s, e) => { initTrim.Stop(); TrimMemory(); };
                initTrim.Start();
            }
        }

        private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
            {
                ToggleLaunchpad();
                handled = true;
            }
            else if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HOTKEY_TOGGLE_ICONS_ID)
            {
                ToggleDesktopIconsWithRefresh();
                handled = true;
            }
            else if (msg == (int)NativeMethods.WM_TOGGLE_GLASSBOX)
            {
                ToggleLaunchpad();
                handled = true;
            }
            else if (msg == NativeMethods.WM_POWERBROADCAST)
            {
                int ev = wParam.ToInt32();
                if (ev == NativeMethods.PBT_APMSUSPEND)
                {
                    EnterStandbyPause();
                }
                else if (ev == NativeMethods.PBT_APMRESUMEAUTOMATIC || ev == NativeMethods.PBT_APMRESUMESUSPEND)
                {
                    // Exiting Modern Standby (S0ix) or Sleep: full seamless process relaunch resets WPF D3D9 device cleanly!
                    // If still in dark-wake (display off), defer relaunch until the monitor actually powers on.
                    _pendingProcessRespawn = true;
                    if (!_isDisplayOff) ScheduleStandbyRecovery(true);
                }
                else if (ev == NativeMethods.PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
                {
                    try
                    {
                        var ps = (NativeMethods.POWERBROADCAST_SETTING)Marshal.PtrToStructure(lParam, typeof(NativeMethods.POWERBROADCAST_SETTING));
                        if (ps.PowerSetting == NativeMethods.GUID_CONSOLE_DISPLAY_STATE)
                        {
                            if (ps.Data == 0)
                            {
                                _isDisplayOff = true;
                                EnterStandbyPause();
                            }
                            else if (ps.Data == 1)
                            {
                                _isDisplayOff = false;
                                if (_pendingProcessRespawn)
                                {
                                    ScheduleStandbyRecovery(true);
                                }
                                else if (_isStandbyPaused)
                                {
                                    double pausedSec = _standbyEnteredUtc == DateTime.MinValue ? 0 : (DateTime.UtcNow - _standbyEnteredUtc).TotalSeconds;
                                    if (pausedSec >= 180.0) ScheduleStandbyRecovery(true);
                                    else if (pausedSec >= 25.0) ScheduleStandbyRecovery(false);
                                    else ResumeTimersWithoutRebuild();
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            else if (msg == NativeMethods.WM_DISPLAYCHANGE || msg == NativeMethods.WM_DWMCOMPOSITIONCHANGED)
            {
                ScheduleStandbyRecovery(false);
            }
            return IntPtr.Zero;
        }

        private void RegisterPowerAndSessionNotifications()
        {
            try { _suspendNotifyHandle = NativeMethods.RegisterSuspendResumeNotification(_hotkeyHost.Handle, 0); } catch { }
            try
            {
                Guid g = NativeMethods.GUID_CONSOLE_DISPLAY_STATE;
                _displayPowerNotifyHandle = NativeMethods.RegisterPowerSettingNotification(_hotkeyHost.Handle, ref g, 0);
            }
            catch { }

            SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
            SystemEvents.SessionSwitch += OnSystemSessionSwitch;
            SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
        }

        private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
                _app.Dispatcher.BeginInvoke((Action)(() => EnterStandbyPause()));
            else if (e.Mode == PowerModes.Resume)
                _app.Dispatcher.BeginInvoke((Action)(() => ScheduleStandbyRecovery(true)));
        }

        private void OnSystemSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect)
            {
                _app.Dispatcher.BeginInvoke((Action)(() => EnterStandbyPause()));
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect)
            {
                _app.Dispatcher.BeginInvoke((Action)(() =>
                {
                    double pausedSec = _standbyEnteredUtc == DateTime.MinValue ? 0 : (DateTime.UtcNow - _standbyEnteredUtc).TotalSeconds;
                    ScheduleStandbyRecovery(pausedSec >= 180.0);
                }));
            }
        }

        private void OnSystemDisplaySettingsChanged(object sender, EventArgs e)
        {
            _app.Dispatcher.BeginInvoke((Action)(() => ScheduleStandbyRecovery(false)));
        }

        private void EnterStandbyPause()
        {
            if (!_isStandbyPaused)
            {
                _isStandbyPaused = true;
                _standbyEnteredUtc = DateTime.UtcNow;
            }
            _recoveryTimer.Stop();
            if (_idleTrimTimer != null) _idleTrimTimer.Stop();
            if (_dock != null) _dock.SetStandbyPaused(true);
            if (_topBar != null) _topBar.SetStandbyPaused(true);
            if (_window != null && _window.IsOpen)
            {
                try { _window.Hide(); } catch { }
            }
        }

        private void ResumeTimersWithoutRebuild()
        {
            _isStandbyPaused = false;
            _standbyEnteredUtc = DateTime.MinValue;
            if (_dock != null) _dock.SetStandbyPaused(false);
            if (_topBar != null) _topBar.SetStandbyPaused(false);
            if (_idleTrimTimer != null) _idleTrimTimer.Start();
        }

        private void ScheduleStandbyRecovery(bool requireProcessRespawn)
        {
            if (requireProcessRespawn) _pendingProcessRespawn = true;
            _recoveryTimer.Stop();
            _recoveryTimer.Start();
        }

        private void ExecuteStandbyRecovery()
        {
            bool doRespawn = _pendingProcessRespawn;
            _pendingProcessRespawn = false;
            _isStandbyPaused = false;
            _standbyEnteredUtc = DateTime.MinValue;

            // Debounce burst recovery notifications within 4 seconds
            if ((DateTime.UtcNow - _lastRecoveryUtc).TotalSeconds < 4.0 && !doRespawn)
            {
                ResumeTimersWithoutRebuild();
                return;
            }
            _lastRecoveryUtc = DateTime.UtcNow;

            if (doRespawn)
            {
                TriggerSeamlessRelaunch();
                return;
            }

            RecoverUiSurfacesInPlace();
        }

        // Seamless zero-UAC self-relaunch: completely resets WPF's Direct3D 9 MediaContext/MilCore after deep Modern Standby (S0ix)
        // without flashing the native Windows taskbar!
        public void TriggerSeamlessRelaunch()
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                {
                    _skipRestoreSystemOnDispose = true;
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = "--relaunch",
                        WorkingDirectory = Path.GetDirectoryName(exe),
                        UseShellExecute = false
                    });
                    _app.Shutdown();
                    return;
                }
            }
            catch
            {
                _skipRestoreSystemOnDispose = false;
            }
            RecoverUiSurfacesInPlace();
        }

        // Fast in-place window recreation for display/lock transitions without flashing native taskbar
        public void RecoverUiSurfacesInPlace()
        {
            try
            {
                Program.NativeRefreshRate = NativeMethods.GetPrimaryDisplayRefreshRate();
                RegisterConfiguredHotkey();

                if (_topBar != null) { _topBar.ShutdownTopBar(false); _topBar = null; }
                if (_dock != null) { _dock.ShutdownDock(false); _dock = null; }
                ReleaseHeavyAssets();

                _dock = new MacDockWindow(this, _config);
                if (_config.DockEnabled) _dock.Show();

                _topBar = new MacTopBarWindow(this, _config);
                if (_config.TopBarEnabled) _topBar.Show();

                if (_config.HideNativeTaskbar)
                    DockWin32.SetNativeTaskbarHidden(true);

                if (_idleTrimTimer != null) _idleTrimTimer.Start();

                var postTrim = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
                postTrim.Tick += (s, e) => { postTrim.Stop(); TrimMemory(); };
                postTrim.Start();
            }
            catch { }
        }

        public void ToggleDesktopIconsWithRefresh()
        {
            NativeMethods.ToggleNativeDesktopIcons();
            if (_window != null) _window.UpdateDesktopIconsToggleButton();
        }

        private bool RegisterConfiguredHotkey()
        {
            NativeMethods.UnregisterHotKey(_hotkeyHost.Handle, HOTKEY_ID);
            uint mods = NativeMethods.MOD_NOREPEAT;
            uint vk = (uint)Forms.Keys.F4;

            switch (_config.HotkeyName.ToUpperInvariant())
            {
                case "F3": vk = (uint)Forms.Keys.F3; break;
                case "F4": vk = (uint)Forms.Keys.F4; break;
                case "F8": vk = (uint)Forms.Keys.F8; break;
                case "~":
                case "`": vk = (uint)Forms.Keys.Oemtilde; break;
                case "ALT+SPACE": mods |= NativeMethods.MOD_ALT; vk = (uint)Forms.Keys.Space; break;
                case "WIN+Q": mods |= NativeMethods.MOD_WIN; vk = (uint)Forms.Keys.Q; break;
                default: _config.HotkeyName = "F4"; vk = (uint)Forms.Keys.F4; break;
            }

            bool ok = NativeMethods.RegisterHotKey(_hotkeyHost.Handle, HOTKEY_ID, mods, vk);
            if (!ok && vk != (uint)Forms.Keys.F4)
            {
                _config.HotkeyName = "F4";
                ok = NativeMethods.RegisterHotKey(_hotkeyHost.Handle, HOTKEY_ID, NativeMethods.MOD_NOREPEAT, (uint)Forms.Keys.F4);
            }

            RegisterToggleIconsHotkey();
            if (_trayIcon != null)
                _trayIcon.Text = "桌面液态玻璃分组收纳篮 (" + _config.HotkeyName + " 呼出)";
            return ok;
        }

        private void RegisterToggleIconsHotkey()
        {
            NativeMethods.UnregisterHotKey(_hotkeyHost.Handle, HOTKEY_TOGGLE_ICONS_ID);
            if (string.IsNullOrEmpty(_config.ToggleIconsHotkey) ||
                _config.ToggleIconsHotkey.Equals("OFF", StringComparison.OrdinalIgnoreCase)) return;

            uint mods = NativeMethods.MOD_NOREPEAT;
            uint vk = (uint)Forms.Keys.F4;

            switch (_config.ToggleIconsHotkey.ToUpperInvariant())
            {
                case "SHIFT+F4": mods |= NativeMethods.MOD_SHIFT; vk = (uint)Forms.Keys.F4; break;
                case "F3": vk = (uint)Forms.Keys.F3; break;
                case "F9": vk = (uint)Forms.Keys.F9; break;
                case "ALT+H": mods |= NativeMethods.MOD_ALT; vk = (uint)Forms.Keys.H; break;
                default:
                    _config.ToggleIconsHotkey = "Shift+F4";
                    mods |= NativeMethods.MOD_SHIFT; vk = (uint)Forms.Keys.F4;
                    break;
            }
            NativeMethods.RegisterHotKey(_hotkeyHost.Handle, HOTKEY_TOGGLE_ICONS_ID, mods, vk);
        }

        private void SetupWatchers()
        {
            var dirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            }.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var dir in dirs)
            {
                try
                {
                    var w = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onChange = (s, e) => ScheduleRefresh();
                    RenamedEventHandler onRename = (s, e) => ScheduleRefresh();
                    w.Created += onChange;
                    w.Deleted += onChange;
                    w.Changed += onChange;
                    w.Renamed += onRename;
                    _watchers.Add(w);
                }
                catch { }
            }
        }

        private void ScheduleRefresh()
        {
            try
            {
                _app.Dispatcher.BeginInvoke((Action)(() =>
                {
                    _refreshDebounce.Stop();
                    _refreshDebounce.Start();
                }));
            }
            catch { }
        }

        public void ReloadDesktopItems(bool loadIcons)
        {
            _entryMap.Clear();
            _iconsLoaded = loadIcons;

            var discovered = new List<DesktopEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Windows built-in virtual desktop icons
            AddVirtualSystemIcons(loadIcons, seen, discovered);

            // 2. Real desktop directories & files (Personal + Public)
            var dirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };

            foreach (var dir in dirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;

                try
                {
                    foreach (var d in Directory.GetDirectories(dir))
                    {
                        var info = new DirectoryInfo(d);
                        if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if (!seen.Add(info.FullName)) continue;

                        discovered.Add(new DesktopEntry
                        {
                            FullPath = info.FullName,
                            DisplayName = info.Name,
                            IsDirectory = true,
                            IsShortcut = false,
                            IconImage = loadIcons ? IconHelper.ExtractWpfIcon(info.FullName, 128) : null
                        });
                    }
                }
                catch { }

                try
                {
                    foreach (var f in Directory.GetFiles(dir))
                    {
                        var info = new FileInfo(f);
                        if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if (info.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!seen.Add(info.FullName)) continue;

                        string ext = info.Extension.ToLowerInvariant();
                        bool isShortcut = ext == ".lnk" || ext == ".url" || ext == ".appref-ms";
                        string name = isShortcut ? Path.GetFileNameWithoutExtension(info.Name) : info.Name;
                        name = CleanDisplayName(name);

                        discovered.Add(new DesktopEntry
                        {
                            FullPath = info.FullName,
                            DisplayName = name,
                            IsDirectory = false,
                            IsShortcut = isShortcut,
                            IconImage = loadIcons ? IconHelper.ExtractWpfIcon(info.FullName, 128) : null
                        });
                    }
                }
                catch { }
            }

            foreach (var item in discovered) _entryMap[item.FullPath] = item;

            ReconcileGroups(discovered);
        }

        private void ReconcileGroups(List<DesktopEntry> discovered)
        {
            if (!AppConfig.HasSavedGroups())
            {
                // First run: smart one-click pre-grouping!
                _groups = BuildSmartInitialGroups(discovered);
                AppConfig.SaveGroups(_groups);
                return;
            }

            var loaded = AppConfig.LoadGroups();
            if (loaded.Count == 0)
            {
                _groups = BuildSmartInitialGroups(discovered);
                AppConfig.SaveGroups(_groups);
                return;
            }

            // Ensure inbox group exists (always first, auto-hidden when empty)
            GroupModel inbox = loaded.FirstOrDefault(g => g.IsInbox);
            if (inbox == null)
            {
                inbox = new GroupModel { Id = "inbox", Name = "新加入", AccentHex = "#38BDF8", IsInbox = true };
                loaded.Insert(0, inbox);
            }

            // Preserve sparse empty slots; replace deleted desktop paths with empty slots so user layout never shifts!
            var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;

            foreach (var g in loaded)
            {
                var cleanList = new List<string>(g.ItemPaths.Count);
                foreach (var p in g.ItemPaths)
                {
                    if (string.IsNullOrWhiteSpace(p))
                    {
                        cleanList.Add("");
                    }
                    else if (_entryMap.ContainsKey(p) && assigned.Add(p))
                    {
                        cleanList.Add(p);
                    }
                    else
                    {
                        cleanList.Add("");
                        changed = true;
                    }
                }
                g.ItemPaths = cleanList;
                if (TrimTrailingEmptySlots(g)) changed = true;
            }

            // Any newly installed/created desktop item goes directly into "新加入 / 未分组"!
            foreach (var entry in discovered)
            {
                if (!assigned.Contains(entry.FullPath))
                {
                    PlaceInFirstFreeSlot(inbox, entry.FullPath);
                    assigned.Add(entry.FullPath);
                    changed = true;
                }
            }

            _groups = loaded;
            if (changed) AppConfig.SaveGroups(_groups);
        }

        private List<GroupModel> BuildSmartInitialGroups(List<DesktopEntry> items)
        {
            var inbox = new GroupModel { Id = "inbox", Name = "新加入", AccentHex = "#38BDF8", IsInbox = true };
            var gAi = new GroupModel { Id = "g_ai", Name = "AI 与开发", AccentHex = "#5CE1E6" };
            var gSocial = new GroupModel { Id = "g_social", Name = "社交与常用", AccentHex = "#4ADE80" };
            var gSys = new GroupModel { Id = "g_sys", Name = "系统与文件夹", AccentHex = "#93C5FD" };
            var gTools = new GroupModel { Id = "g_tools", Name = "工具与下载", AccentHex = "#FBBF24" };
            var gMedia = new GroupModel { Id = "g_media", Name = "创作与影音", AccentHex = "#C084FC" };
            var gGame = new GroupModel { Id = "g_game", Name = "游戏娱乐", AccentHex = "#FB7185" };

            foreach (var it in items)
            {
                string n = (it.DisplayName + " " + it.SearchAliases).ToLowerInvariant();

                if (it.IsVirtualSystem || it.IsDirectory)
                {
                    gSys.ItemPaths.Add(it.FullPath);
                }
                else if (MatchAny(n, "antigravity", "gemini", "chatgpt", "comfy", "deepseek", "visual studio", "vscode", "code", "keil", "python", "git", "cursor", "claude", "ollama", "docker", "idea", "pycharm"))
                {
                    gAi.ItemPaths.Add(it.FullPath);
                }
                else if (MatchAny(n, "weixin", "wechat", "微信", "qq", "discord", "chrome", "edge", "firefox", "browser", "telegram", "slack", "uu远程", "todesk", "sunlogin", "vpn", "ikuuu", "clash", "atrust", "飞书", "钉钉"))
                {
                    gSocial.ItemPaths.Add(it.FullPath);
                }
                else if (MatchAny(n, "photoshop", "premiere", "after effects", "illustrator", "blender", "obs", "cloudmusic", "网易云", "spotify", "music", "ani", "potplayer", "vlc", "剪映", "bilibili", "哔哩"))
                {
                    gMedia.ItemPaths.Add(it.FullPath);
                }
                else if (MatchAny(n, "鹰角", "hypergryph", "steam", "epic", "wegame", "deadlock", "jasm", "skin manager", "genshin", "原神", "星穹", "明日方舟", "game", "riot", "xbox", "minecraft", "mod manager"))
                {
                    gGame.ItemPaths.Add(it.FullPath);
                }
                else
                {
                    gTools.ItemPaths.Add(it.FullPath);
                }
            }

            var result = new List<GroupModel> { inbox };
            foreach (var g in new[] { gAi, gSocial, gSys, gTools, gMedia, gGame })
            {
                if (g.ItemPaths.Count > 0) result.Add(g);
            }
            return result;
        }

        private static bool MatchAny(string text, params string[] keywords)
        {
            foreach (var kw in keywords)
                if (text.Contains(kw)) return true;
            return false;
        }

        private void AddVirtualSystemIcons(bool loadIcons, HashSet<string> seen, List<DesktopEntry> target)
        {
            var sysItems = new[]
            {
                new { Clsid = "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", Name = "此电脑", Aliases = "我的电脑 This PC Computer", DefaultShow = true, IsBin = false },
                new { Clsid = "{645FF040-5081-101B-9F08-00AA002F954E}", Name = "回收站", Aliases = "Recycle Bin Trash 垃圾桶", DefaultShow = true, IsBin = true },
                new { Clsid = "{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", Name = "控制面板", Aliases = "Control Panel 设置", DefaultShow = false, IsBin = false },
                new { Clsid = "{59031a47-3f72-44a7-89c5-5595fe6b30ee}", Name = Environment.UserName, Aliases = "用户文件 User Home", DefaultShow = false, IsBin = false },
                new { Clsid = "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", Name = "网络", Aliases = "Network 网上邻居", DefaultShow = false, IsBin = false }
            };

            RegistryKey hideKey = null;
            try
            {
                hideKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel", false);
                foreach (var s in sysItems)
                {
                    bool visible = s.DefaultShow;
                    if (hideKey != null)
                    {
                        object v = hideKey.GetValue(s.Clsid);
                        if (v is int) visible = ((int)v) == 0;
                    }
                    if (!visible) continue;

                    string shellPath = "shell:::" + s.Clsid;
                    if (!seen.Add(shellPath)) continue;

                    target.Add(new DesktopEntry
                    {
                        FullPath = shellPath,
                        DisplayName = s.Name,
                        SearchAliases = s.Aliases,
                        IsVirtualSystem = true,
                        IsRecycleBin = s.IsBin,
                        IsDirectory = true,
                        IsShortcut = false,
                        IconImage = loadIcons ? IconHelper.ExtractWpfIcon(shellPath, 128) : null
                    });
                }
            }
            catch { }
            finally { if (hideKey != null) hideKey.Dispose(); }
        }

        private void EnsureIconsLoaded()
        {
            if (_iconsLoaded) return;
            foreach (var kv in _entryMap)
            {
                if (kv.Value.IconImage == null)
                    kv.Value.IconImage = IconHelper.ExtractWpfIcon(kv.Value.FullPath, 128);
            }
            _iconsLoaded = true;
        }

        private void ReleaseHeavyAssets()
        {
            if (_window != null)
            {
                try { _window.ReleaseVisualBuffers(); } catch { }
                try { _window.Close(); } catch { }
                _window = null;
            }
            foreach (var kv in _entryMap) kv.Value.IconImage = null;
            _iconsLoaded = false;
        }

        private static string CleanDisplayName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            string s = raw;
            string[] suffixes = { " - 快捷方式", " - Shortcut", ".exe" };
            foreach (var suf in suffixes)
            {
                if (s.EndsWith(suf, StringComparison.OrdinalIgnoreCase) && s.Length > suf.Length)
                    s = s.Substring(0, s.Length - suf.Length);
            }
            return s.Trim();
        }

        public void SaveGroupsState()
        {
            AppConfig.SaveGroups(_groups);
        }

        public GroupModel CreateGroup(string name)
        {
            string id = "g_" + DateTime.UtcNow.Ticks.ToString("x");
            string color = PaletteColors[_groups.Count % PaletteColors.Length];
            var g = new GroupModel { Id = id, Name = name, AccentHex = color, IsInbox = false };
            _groups.Add(g);
            SaveGroupsState();
            return g;
        }

        public void RenameGroup(GroupModel g, string newName)
        {
            if (g == null || string.IsNullOrWhiteSpace(newName)) return;
            g.Name = newName.Trim();
            SaveGroupsState();
        }

        public void SetGroupRows(GroupModel g, int customRows)
        {
            if (g == null || g.IsInbox) return;
            g.CustomRows = (customRows <= 0) ? 0 : Math.Max(1, Math.Min(8, customRows));
            SaveGroupsState();
        }

        public void MoveGroupOrder(GroupModel g, int delta)
        {
            if (g == null || g.IsInbox) return;
            int idx = _groups.IndexOf(g);
            int target = idx + delta;
            if (idx < 0 || target < 1 || target >= _groups.Count) return; // keep inbox at index 0
            _groups.RemoveAt(idx);
            _groups.Insert(target, g);
            SaveGroupsState();
        }

        public void DeleteGroup(GroupModel g)
        {
            if (g == null || g.IsInbox) return;
            var inbox = _groups.FirstOrDefault(x => x.IsInbox);
            if (inbox == null)
            {
                inbox = new GroupModel { Id = "inbox", Name = "新加入", AccentHex = "#38BDF8", IsInbox = true };
                _groups.Insert(0, inbox);
            }
            // Safely return items to "新加入" so nothing is ever lost
            foreach (var p in g.ItemPaths)
            {
                if (!string.IsNullOrWhiteSpace(p) && !inbox.ItemPaths.Contains(p, StringComparer.OrdinalIgnoreCase))
                    PlaceInFirstFreeSlot(inbox, p);
            }
            _groups.Remove(g);
            SaveGroupsState();
        }

        private static bool TrimTrailingEmptySlots(GroupModel g)
        {
            if (g == null) return false;
            bool trimmed = false;
            while (g.ItemPaths.Count > 0 && string.IsNullOrWhiteSpace(g.ItemPaths[g.ItemPaths.Count - 1]))
            {
                g.ItemPaths.RemoveAt(g.ItemPaths.Count - 1);
                trimmed = true;
            }
            return trimmed;
        }

        private static void PlaceInFirstFreeSlot(GroupModel g, string path)
        {
            if (g == null || string.IsNullOrWhiteSpace(path)) return;
            for (int i = 0; i < g.ItemPaths.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(g.ItemPaths[i]))
                {
                    g.ItemPaths[i] = path;
                    return;
                }
            }
            g.ItemPaths.Add(path);
        }

        public bool MoveOrSwapSlot(GroupModel srcGroup, int srcSlot, GroupModel dstGroup, int dstSlot, out string swappedOtherPath)
        {
            swappedOtherPath = null;
            if (srcGroup == null || dstGroup == null || srcSlot < 0 || dstSlot < 0) return false;
            if (srcGroup == dstGroup && srcSlot == dstSlot) return false;
            if (srcSlot >= srcGroup.ItemPaths.Count) return false;

            string srcPath = srcGroup.ItemPaths[srcSlot];
            if (string.IsNullOrWhiteSpace(srcPath)) return false;

            while (dstGroup.ItemPaths.Count <= dstSlot) dstGroup.ItemPaths.Add("");
            string dstPath = dstGroup.ItemPaths[dstSlot];

            if (string.IsNullOrWhiteSpace(dstPath))
            {
                // Drop onto any FREE empty slot (same island or cross island!)
                dstGroup.ItemPaths[dstSlot] = srcPath;
                srcGroup.ItemPaths[srcSlot] = "";
            }
            else
            {
                // Drop onto an occupied slot -> clean 1-to-1 SWAP without shifting anything else!
                swappedOtherPath = dstPath;
                dstGroup.ItemPaths[dstSlot] = srcPath;
                srcGroup.ItemPaths[srcSlot] = dstPath;
            }

            TrimTrailingEmptySlots(srcGroup);
            TrimTrailingEmptySlots(dstGroup);
            SaveGroupsState();
            return true;
        }

        public void MoveItemToGroupFirstFreeSlot(string sourcePath, GroupModel srcGroup, GroupModel dstGroup)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || srcGroup == null || dstGroup == null || srcGroup == dstGroup) return;

            for (int i = 0; i < srcGroup.ItemPaths.Count; i++)
            {
                if (string.Equals(srcGroup.ItemPaths[i], sourcePath, StringComparison.OrdinalIgnoreCase))
                    srcGroup.ItemPaths[i] = "";
            }
            for (int i = 0; i < dstGroup.ItemPaths.Count; i++)
            {
                if (string.Equals(dstGroup.ItemPaths[i], sourcePath, StringComparison.OrdinalIgnoreCase))
                    dstGroup.ItemPaths[i] = "";
            }

            PlaceInFirstFreeSlot(dstGroup, sourcePath);
            TrimTrailingEmptySlots(srcGroup);
            TrimTrailingEmptySlots(dstGroup);
            SaveGroupsState();
        }

        public void ResetSmartGroups()
        {
            AppConfig.ClearGroups();
            ReloadDesktopItems(_window != null && _window.IsOpen);
            if (_window != null && _window.IsOpen) _window.RefreshData(_groups, _entryMap);
        }

        public void ToggleLaunchpad()
        {
            if ((DateTime.UtcNow - _lastToggle).TotalMilliseconds < 180) return;
            _lastToggle = DateTime.UtcNow;

            if (_window != null && _window.IsOpen)
                _window.CloseAnimated();
            else
                OpenLaunchpad();
        }

        private void OpenLaunchpad()
        {
            _memoryTrimTimer.Stop();
            EnsureIconsLoaded();

            Forms.Screen targetScreen = Forms.Screen.FromPoint(Forms.Cursor.Position);
            BitmapSource rawScreen;
            BitmapSource blurredBackdrop = BackdropHelper.CaptureScreenPair(targetScreen.Bounds, out rawScreen);

            if (_window == null)
            {
                _window = new BentoWindow(this, _config);
                _window.ClosedToHidden += () =>
                {
                    if (_dock != null) _dock.RefreshRunningAndIntelliHide();
                    if (_topBar != null) _topBar.RefreshForLaunchpadState();
                    _memoryTrimTimer.Stop();
                    _memoryTrimTimer.Start();
                };
            }

            // Open Launchpad first, then defer Dock/TopBar visibility sync so EnumWindows never stalls the first animation frames
            _window.OpenFullscreen(targetScreen, rawScreen, blurredBackdrop, _groups, _entryMap, _config.GlassMode);
            _app.Dispatcher.BeginInvoke((Action)(() =>
            {
                if (_dock != null) _dock.RefreshRunningAndIntelliHide();
                if (_topBar != null) _topBar.RefreshForLaunchpadState();
            }), DispatcherPriority.Background);
        }

        public void ToggleNativeTaskbarFromTopBar()
        {
            bool next = !DockWin32.IsNativeTaskbarHidden();
            if (_dock != null) _dock.SetReplaceNativeTaskbar(next);
            else
            {
                _config.HideNativeTaskbar = next;
                _config.Save();
                DockWin32.SetNativeTaskbarHidden(next);
            }
        }

        public void RequestRefreshFromWindow()
        {
            ReloadDesktopItems(true);
            if (_window != null && _window.IsOpen) _window.RefreshData(_groups, _entryMap);
        }

        public static void TrimMemoryNow()
        {
            TrimMemory();
        }

        // Gentle GC without evicting WPF hot rendering pages from physical working set (prevents animation page-fault stutter!)
        public static void TrimMemoryLight()
        {
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
            }
            catch { }
        }

        private static void TrimMemory()
        {
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                NativeMethods.SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }

        private Forms.ContextMenuStrip BuildTrayMenu()
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开全屏分组收纳篮", null, (s, e) => OpenLaunchpad());
            menu.Items.Add("刷新界面（重建顶栏与底栏）", null, (s, e) => TriggerSeamlessRelaunch());
            menu.Items.Add("刷新桌面图标列表", null, (s, e) =>
            {
                ReloadDesktopItems(_window != null && _window.IsOpen);
                if (_window != null && _window.IsOpen) _window.RefreshData(_groups, _entryMap);
            });
            menu.Items.Add("重新一键智能分组", null, (s, e) => ResetSmartGroups());
            menu.Items.Add(new Forms.ToolStripSeparator());

            var hkMenu = new Forms.ToolStripMenuItem("呼出收纳篮快捷键");
            foreach (var hk in new[] { "F4", "F3", "F8", "~", "Alt+Space", "Win+Q" })
            {
                string keyName = hk;
                var mi = new Forms.ToolStripMenuItem(keyName)
                {
                    Checked = string.Equals(_config.HotkeyName, keyName, StringComparison.OrdinalIgnoreCase)
                };
                mi.Click += (s, e) =>
                {
                    _config.HotkeyName = keyName;
                    _config.Save();
                    RegisterConfiguredHotkey();
                    foreach (Forms.ToolStripMenuItem sub in hkMenu.DropDownItems)
                        sub.Checked = string.Equals(sub.Text, _config.HotkeyName, StringComparison.OrdinalIgnoreCase);
                };
                hkMenu.DropDownItems.Add(mi);
            }
            menu.Items.Add(hkMenu);

            var toggleHkMenu = new Forms.ToolStripMenuItem("一键显隐桌面图标快捷键");
            foreach (var hk in new[] { "Shift+F4", "F3", "F9", "Alt+H", "OFF" })
            {
                string keyName = hk;
                string label = hk == "OFF" ? "关闭快捷键" : hk;
                var mi = new Forms.ToolStripMenuItem(label)
                {
                    Tag = keyName,
                    Checked = string.Equals(_config.ToggleIconsHotkey, keyName, StringComparison.OrdinalIgnoreCase)
                };
                mi.Click += (s, e) =>
                {
                    _config.ToggleIconsHotkey = keyName;
                    _config.Save();
                    RegisterToggleIconsHotkey();
                    foreach (Forms.ToolStripMenuItem sub in toggleHkMenu.DropDownItems)
                        sub.Checked = string.Equals((string)sub.Tag, _config.ToggleIconsHotkey, StringComparison.OrdinalIgnoreCase);
                    if (_window != null) _window.UpdateDesktopIconsToggleButton();
                };
                toggleHkMenu.DropDownItems.Add(mi);
            }
            menu.Items.Add(toggleHkMenu);

            var glassMenu = new Forms.ToolStripMenuItem("全屏毛玻璃色调");
            var modes = new[]
            {
                Tuple.Create("经典 macOS 柔雾毛玻璃", GlassStyleMode.Frosted),
                Tuple.Create("浅透冰霜毛玻璃", GlassStyleMode.Light),
                Tuple.Create("深空熏黑毛玻璃", GlassStyleMode.Dark)
            };
            foreach (var m in modes)
            {
                var mode = m.Item2;
                var mi = new Forms.ToolStripMenuItem(m.Item1) { Checked = _config.GlassMode == mode, Tag = mode };
                mi.Click += (s, e) =>
                {
                    _config.GlassMode = mode;
                    _config.Save();
                    foreach (Forms.ToolStripMenuItem sub in glassMenu.DropDownItems)
                        sub.Checked = ((GlassStyleMode)sub.Tag) == _config.GlassMode;
                    if (_window != null && _window.IsOpen) _window.ApplyGlassMode(_config.GlassMode);
                    if (_dock != null) _dock.ApplyGlassTheme(_config.GlassMode);
                    if (_topBar != null) _topBar.ApplyVisualStyle();
                };
                glassMenu.DropDownItems.Add(mi);
            }
            menu.Items.Add(glassMenu);

            var dockMenu = new Forms.ToolStripMenuItem("底部 macOS 液态玻璃 Dock");
            var dockToggle = new Forms.ToolStripMenuItem("启用底部 Dock") { Checked = _config.DockEnabled };
            dockToggle.Click += (s, e) =>
            {
                _config.DockEnabled = !_config.DockEnabled;
                _config.Save();
                dockToggle.Checked = _config.DockEnabled;
                if (_dock != null)
                {
                    if (_config.DockEnabled) { _dock.Show(); _dock.ForceRebuild(); }
                    else _dock.Hide();
                }
            };
            dockMenu.DropDownItems.Add(dockToggle);

            var dockMag = new Forms.ToolStripMenuItem("鼠标滑过波浪放大") { Checked = _config.DockMagnification };
            dockMag.Click += (s, e) =>
            {
                bool next = !_config.DockMagnification;
                dockMag.Checked = next;
                if (_dock != null) _dock.SetMagnificationEnabled(next);
            };
            dockMenu.DropDownItems.Add(dockMag);

            var dockNativeHide = new Forms.ToolStripMenuItem("隐藏原生 Windows 任务栏（由本 Dock 取代）") { Checked = _config.HideNativeTaskbar };
            dockNativeHide.Click += (s, e) =>
            {
                bool next = !_config.HideNativeTaskbar;
                dockNativeHide.Checked = next;
                if (_dock != null) _dock.SetReplaceNativeTaskbar(next);
            };
            dockMenu.DropDownItems.Add(dockNativeHide);
            menu.Items.Add(dockMenu);

            var topBarMenu = new Forms.ToolStripMenuItem("顶部 macOS 极简状态栏");
            var topBarToggle = new Forms.ToolStripMenuItem("启用顶部状态栏") { Checked = _config.TopBarEnabled };
            topBarToggle.Click += (s, e) =>
            {
                _config.TopBarEnabled = !_config.TopBarEnabled;
                _config.Save();
                topBarToggle.Checked = _config.TopBarEnabled;
                if (_topBar != null)
                {
                    if (_config.TopBarEnabled) { _topBar.Show(); _topBar.SyncAppBarRegistration(); }
                    else { _topBar.Hide(); _topBar.SyncAppBarRegistration(); }
                }
            };
            topBarMenu.DropDownItems.Add(topBarToggle);

            var topBarStyleToggle = new Forms.ToolStripMenuItem("微透玻璃状态条样式") { Checked = _config.TopBarStyle == TopBarVisualStyle.Frosted };
            topBarStyleToggle.Click += (s, e) =>
            {
                var next = _config.TopBarStyle == TopBarVisualStyle.Frosted ? TopBarVisualStyle.Transparent : TopBarVisualStyle.Frosted;
                topBarStyleToggle.Checked = next == TopBarVisualStyle.Frosted;
                if (_topBar != null) _topBar.SetVisualStyle(next);
            };
            topBarMenu.DropDownItems.Add(topBarStyleToggle);

            var topBarModeToggle = new Forms.ToolStripMenuItem("顶部留白常驻（不遮挡窗口标签）") { Checked = _config.TopBarMode == TopBarLayoutMode.AppBar };
            topBarModeToggle.Click += (s, e) =>
            {
                var next = _config.TopBarMode == TopBarLayoutMode.AppBar ? TopBarLayoutMode.IntelliHide : TopBarLayoutMode.AppBar;
                topBarModeToggle.Checked = next == TopBarLayoutMode.AppBar;
                if (_topBar != null) _topBar.SetLayoutMode(next);
            };
            topBarMenu.DropDownItems.Add(topBarModeToggle);
            menu.Items.Add(topBarMenu);

            menu.Items.Add("一键显示 / 隐藏原生桌面图标", null, (s, e) => ToggleDesktopIconsWithRefresh());

            var autoItem = new Forms.ToolStripMenuItem("开机自动启动") { Checked = IsAutostartEnabled() };
            autoItem.Click += (s, e) =>
            {
                bool next = !IsAutostartEnabled();
                SetAutostart(next);
                autoItem.Checked = next;
            };
            menu.Items.Add(autoItem);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出收纳篮", null, (s, e) =>
            {
                _trayIcon.Visible = false;
                _app.Shutdown();
            });
            return menu;
        }

        private static bool IsAutostartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AUTOSTART_REG, false))
                    return key != null && key.GetValue(AUTOSTART_NAME) != null;
            }
            catch { return false; }
        }

        private static void SetAutostart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AUTOSTART_REG, true))
                {
                    if (key == null) return;
                    string exe = Process.GetCurrentProcess().MainModule.FileName;
                    if (enable) key.SetValue(AUTOSTART_NAME, "\"" + exe + "\"");
                    else key.DeleteValue(AUTOSTART_NAME, false);
                }
            }
            catch { }
        }

        private static Icon CreateTrayIcon()
        {
            using (var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);
                using (var p = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    int r = 14;
                    p.AddArc(2, 2, r, r, 180, 90);
                    p.AddArc(29 - r, 2, r, r, 270, 90);
                    p.AddArc(29 - r, 29 - r, r, r, 0, 90);
                    p.AddArc(2, 29 - r, r, r, 90, 90);
                    p.CloseFigure();
                    using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(
                        new Rectangle(2, 2, 27, 27),
                        System.Drawing.Color.FromArgb(240, 96, 195, 255),
                        System.Drawing.Color.FromArgb(240, 128, 108, 255), 45f))
                    using (var rim = new System.Drawing.Pen(System.Drawing.Color.FromArgb(230, 255, 255, 255), 1.4f))
                    {
                        g.FillPath(br, p);
                        g.DrawPath(rim, p);
                    }
                }
                using (var br = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(245, 255, 255, 255)))
                {
                    // Bento mini-cards glyph
                    g.FillRectangle(br, 8, 8, 7, 7);
                    g.FillRectangle(br, 17, 8, 7, 7);
                    g.FillRectangle(br, 8, 17, 7, 7);
                    g.FillRectangle(br, 17, 17, 7, 7);
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (var tmp = Icon.FromHandle(hIcon)) return (Icon)tmp.Clone();
                }
                finally { NativeMethods.DestroyIcon(hIcon); }
            }
        }

        public void Dispose()
        {
            try { SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged; } catch { }
            try { SystemEvents.SessionSwitch -= OnSystemSessionSwitch; } catch { }
            try { SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged; } catch { }
            if (_suspendNotifyHandle != IntPtr.Zero)
            {
                try { NativeMethods.UnregisterSuspendResumeNotification(_suspendNotifyHandle); } catch { }
                _suspendNotifyHandle = IntPtr.Zero;
            }
            if (_displayPowerNotifyHandle != IntPtr.Zero)
            {
                try { NativeMethods.UnregisterPowerSettingNotification(_displayPowerNotifyHandle); } catch { }
                _displayPowerNotifyHandle = IntPtr.Zero;
            }
            if (_recoveryTimer != null) _recoveryTimer.Stop();
            if (_hotkeyHost != null)
            {
                NativeMethods.UnregisterHotKey(_hotkeyHost.Handle, HOTKEY_ID);
                NativeMethods.UnregisterHotKey(_hotkeyHost.Handle, HOTKEY_TOGGLE_ICONS_ID);
                _hotkeyHost.Dispose();
            }
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            if (_trayMenu != null) _trayMenu.Dispose();
            if (_idleTrimTimer != null) _idleTrimTimer.Stop();
            bool restoreSys = !_skipRestoreSystemOnDispose;
            if (_topBar != null) _topBar.ShutdownTopBar(restoreSys);
            if (_dock != null) _dock.ShutdownDock(restoreSys);
            if (_window != null) { try { _window.Close(); } catch { } }
        }
    }

    class BentoWindow : Window
    {
        private class IslandVisual
        {
            public GroupModel Group;
            public Border CardBorder;
            public MediaColor NormalBorderColor;
            public MediaColor NormalBgColor;
            public List<SlotVisual> Slots = new List<SlotVisual>();
            public List<TileVisual> Tiles = new List<TileVisual>();
        }

        private class SlotVisual
        {
            public GroupModel Group;
            public int SlotIndex;
            public Grid HostGrid;
            public Border SlotGuideBorder;
            public Border DropOutline;
            public TileVisual Tile;
        }

        private class TileVisual
        {
            public DesktopEntry Entry;
            public GroupModel Group;
            public int SlotIndex;
            public Grid Container;
            public TranslateTransform SwapSlide;
            public Border HoverHalo;
            public ScaleTransform IconScale;
            public TranslateTransform IconLift;
        }

        private readonly LaunchpadController _controller;
        private readonly AppConfig _config;

        private readonly Grid _rootGrid;
        private readonly System.Windows.Controls.Image _rawBackdropImage;
        private readonly Grid _blurOverlayGroup;
        private readonly System.Windows.Controls.Image _backdropImage;
        private readonly Border _frostTintLayer;
        private readonly Grid _contentLayout;

        private readonly Border _searchPill;
        private readonly TextBox _searchBox;
        private readonly TextBlock _searchPlaceholder;
        private readonly Border _clearBtn;
        private readonly Border _scaleBtn;
        private readonly TextBlock _scaleBtnLabel;
        private readonly Border _scalePopover;
        private readonly TextBlock _scaleValueText;
        private readonly Slider _scaleSlider;
        private readonly Dictionary<int, Border> _scalePresetButtons = new Dictionary<int, Border>();
        private readonly DispatcherTimer _scaleSaveDebounce;
        private bool _updatingScaleUi = false;
        private string _hoveredGroupId = null;
        private readonly Border _newGroupBtn;
        private readonly TextBlock _newGroupLabel;
        private readonly Border _desktopToggleBtn;
        private readonly TextBlock _desktopToggleLabel;

        private readonly ScrollViewer _bentoScroller;
        private readonly StackPanel _bentoRootStack;
        private readonly Border _inboxHost;
        private readonly Grid _islandsGrid;
        private int _islandCols = 3;
        private readonly TextBlock _emptyLabel;
        private readonly Canvas _dragCanvas;

        // Inline modal dialog for Create / Rename Group (stays inside fullscreen frosted UI!)
        private readonly Grid _dialogOverlay;
        private readonly Border _dialogCard;
        private readonly TextBlock _dialogTitle;
        private readonly TextBox _dialogInput;
        private Action<string> _dialogOnConfirm;

        private readonly ScaleTransform _stageScale = new ScaleTransform(1.0, 1.0);
        private readonly TranslateTransform _headerTranslate = new TranslateTransform(0, 0);

        private List<GroupModel> _groups = new List<GroupModel>();
        private Dictionary<string, DesktopEntry> _entryMap = new Dictionary<string, DesktopEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly List<IslandVisual> _islandVisuals = new List<IslandVisual>();
        private GlassStyleMode _glassMode = GlassStyleMode.Frosted;

        // Drag state (silky ghost on topmost GPU canvas + glowing island/slot drop targets)
        private TileVisual _dragCandidate;
        private MediaPoint _dragStartPt;
        private bool _isDragging = false;
        private bool _isSearchFiltering = false;
        private Border _dragGhost;
        private IslandVisual _hoverTargetIsland;
        private SlotVisual _hoverTargetSlot;
        private DateTime _lastDropTime = DateTime.MinValue;

        private bool _isOpen = false;
        private bool _isClosing = false;
        private bool _suppressDeactivate = false;
        private DateTime _openedAt = DateTime.MinValue;
        private DateTime _lastMenuClosedAt = DateTime.MinValue;

        public bool IsOpen { get { return _isOpen && !_isClosing; } }
        public event Action ClosedToHidden;

        public BentoWindow(LaunchpadController controller, AppConfig config)
        {
            _controller = controller;
            _config = config;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = false; // 100% pure DirectX GPU hardware path -> 120fps silky smooth!
            Background = System.Windows.Media.Brushes.Black;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = true;
            Title = "DesktopGlassBoxBento";
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            _rootGrid = new Grid { Background = System.Windows.Media.Brushes.Black };

            // Layer 0: Fast half-resolution screen snapshot underneath for seamless blur-in (saves 75% bitmap memory!)
            _rawBackdropImage = new System.Windows.Controls.Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(_rawBackdropImage, BitmapScalingMode.Linear);
            _rootGrid.Children.Add(_rawBackdropImage);

            // Layer 1+2: Blurred frosted glass layer
            _blurOverlayGroup = new Grid { Opacity = 0, IsHitTestVisible = false };
            _backdropImage = new System.Windows.Controls.Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(_backdropImage, BitmapScalingMode.Fant);
            _frostTintLayer = new Border { IsHitTestVisible = false };
            _blurOverlayGroup.Children.Add(_backdropImage);
            _blurOverlayGroup.Children.Add(_frostTintLayer);
            _rootGrid.Children.Add(_blurOverlayGroup);

            // Layer 3: Interactive Bento layout
            _contentLayout = new Grid { Opacity = 0, Background = System.Windows.Media.Brushes.Transparent };
            _contentLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(86) });
            _contentLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _contentLayout.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (_isDragging || _dragCandidate != null || _suppressDeactivate || _dialogOverlay.Visibility == Visibility.Visible) return;
                if ((DateTime.UtcNow - _lastMenuClosedAt).TotalMilliseconds < 220) return;
                var src = e.OriginalSource as DependencyObject;
                if (_scalePopover.Visibility == Visibility.Visible)
                {
                    if (!IsDescendantOf(src, _scalePopover) && !IsDescendantOf(src, _scaleBtn))
                    {
                        HideScalePopover();
                        e.Handled = true;
                        return;
                    }
                }
                if (!IsClickInsideInteractiveArea(src))
                {
                    e.Handled = true;
                    CloseAnimated();
                }
            };

            // Top bar: Centered search pill + Top-right quick glass pills
            var headerGrid = new Grid { RenderTransform = _headerTranslate };

            _searchPill = new Border
            {
                Width = 310,
                Height = 38,
                CornerRadius = new CornerRadius(19),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 10),
                BorderThickness = new Thickness(1)
            };
            var searchInner = new Grid();
            _searchPlaceholder = new TextBlock
            {
                Text = "🔍  搜索应用、文件夹或分组",
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 13.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _searchBox = new TextBox
            {
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 14,
                Padding = new Thickness(18, 0, 34, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CaretBrush = System.Windows.Media.Brushes.Transparent
            };
            _searchBox.TextChanged += OnSearchChanged;

            _clearBtn = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(MediaColor.FromArgb(65, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text = "×", FontSize = 13, FontWeight = FontWeights.SemiBold,
                    Foreground = System.Windows.Media.Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, -1, 0, 0)
                }
            };
            _clearBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; _searchBox.Text = ""; _searchBox.Focus(); };
            searchInner.Children.Add(_searchPlaceholder);
            searchInner.Children.Add(_searchBox);
            searchInner.Children.Add(_clearBtn);
            _searchPill.Child = searchInner;
            headerGrid.Children.Add(_searchPill);

            // Top-right action pills: [大小 100%] & [+ 新建分组] & [显示/隐藏桌面图标]
            var rightActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 44, 13)
            };

            _scaleBtnLabel = new TextBlock
            {
                Text = "大小 " + AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent) + "%",
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            _scaleBtn = CreateHeaderPill(_scaleBtnLabel, () => ToggleScalePopover());
            _scaleBtn.ToolTip = "调节收纳篮整体大小（也支持 Ctrl + 滚轮缩放）";
            _scaleBtn.Margin = new Thickness(0, 0, 10, 0);

            _newGroupLabel = new TextBlock
            {
                Text = "+ 新建分组",
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            _newGroupBtn = CreateHeaderPill(_newGroupLabel, () =>
            {
                HideScalePopover();
                OpenGroupDialog("新建分组", "", name =>
                {
                    _controller.CreateGroup(name);
                    RenderBento();
                });
            });
            _newGroupBtn.Margin = new Thickness(0, 0, 10, 0);

            _desktopToggleLabel = new TextBlock
            {
                Text = "显示桌面图标",
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            _desktopToggleBtn = CreateHeaderPill(_desktopToggleLabel, () => _controller.ToggleDesktopIconsWithRefresh());

            rightActions.Children.Add(_scaleBtn);
            rightActions.Children.Add(_newGroupBtn);
            rightActions.Children.Add(_desktopToggleBtn);
            headerGrid.Children.Add(rightActions);

            Grid.SetRow(headerGrid, 0);
            _contentLayout.Children.Add(headerGrid);

            // Main Bento stage
            var stageHost = new Grid
            {
                Background = System.Windows.Media.Brushes.Transparent,
                RenderTransformOrigin = new MediaPoint(0.5, 0.5),
                RenderTransform = _stageScale
            };

            _bentoScroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Background = System.Windows.Media.Brushes.Transparent,
                Padding = new Thickness(44, 8, 44, 28)
            };

            _bentoRootStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                Background = System.Windows.Media.Brushes.Transparent
            };

            // Dynamic "新加入" island host (auto-collapsed when empty!)
            _inboxHost = new Border
            {
                Margin = new Thickness(8, 0, 8, 16),
                Visibility = Visibility.Collapsed
            };
            _bentoRootStack.Children.Add(_inboxHost);

            // Bento 3-column glass islands grid (per-row Auto height so 2-row and 3-row rows stay compact & balanced!)
            _islandsGrid = new Grid
            {
                Background = System.Windows.Media.Brushes.Transparent
            };
            _bentoRootStack.Children.Add(_islandsGrid);

            _bentoScroller.Content = _bentoRootStack;

            _emptyLabel = new TextBlock
            {
                Text = "没有找到匹配的桌面应用或文件夹",
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };

            stageHost.Children.Add(_bentoScroller);
            stageHost.Children.Add(_emptyLabel);
            Grid.SetRow(stageHost, 1);
            _contentLayout.Children.Add(stageHost);

            // Inline floating scale popover anchored beneath top-right header pills (zero extra HWND!)
            _scaleSaveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            _scaleSaveDebounce.Tick += (s, e) => { _scaleSaveDebounce.Stop(); _config.Save(); };
            _scalePopover = BuildScalePopover(out _scaleValueText, out _scaleSlider);
            Grid.SetRowSpan(_scalePopover, 2);
            _contentLayout.Children.Add(_scalePopover);

            _rootGrid.Children.Add(_contentLayout);

            // Layer 4: Topmost GPU canvas for silky drag ghost
            _dragCanvas = new Canvas { IsHitTestVisible = false, Background = System.Windows.Media.Brushes.Transparent };
            _rootGrid.Children.Add(_dragCanvas);

            // Layer 5: Inline glass dialog for Create / Rename Group
            _dialogOverlay = BuildInlineDialog(out _dialogCard, out _dialogTitle, out _dialogInput);
            _rootGrid.Children.Add(_dialogOverlay);

            Content = _rootGrid;

            PreviewKeyDown += OnWindowKeyDown;
            PreviewMouseWheel += OnWindowPreviewMouseWheel;
            PreviewMouseMove += OnWindowMouseMove;
            PreviewMouseLeftButtonUp += OnWindowMouseUp;
            Deactivated += (s, e) =>
            {
                CancelDrag();
                if ((DateTime.UtcNow - _openedAt).TotalMilliseconds < 400) return;
                if (_isOpen && !_isClosing && !_suppressDeactivate) CloseAnimated();
            };

            ApplyGlassMode(_config.GlassMode);
        }

        private static bool IsDescendantOf(DependencyObject source, DependencyObject ancestor)
        {
            DependencyObject cur = source;
            while (cur != null)
            {
                if (cur == ancestor) return true;
                DependencyObject parent = (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D)
                    ? VisualTreeHelper.GetParent(cur)
                    : null;
                if (parent == null) parent = LogicalTreeHelper.GetParent(cur);
                cur = parent;
            }
            return false;
        }

        private bool IsClickInsideInteractiveArea(DependencyObject source)
        {
            DependencyObject cur = source;
            while (cur != null)
            {
                if (cur == _searchPill || cur == _scaleBtn || cur == _scalePopover || cur == _newGroupBtn || cur == _desktopToggleBtn)
                    return true;
                if (cur is ScrollBar)
                    return true;
                for (int i = 0; i < _islandVisuals.Count; i++)
                {
                    if (cur == _islandVisuals[i].CardBorder)
                        return true;
                }
                if (cur == _contentLayout)
                    break;

                DependencyObject parent = (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D)
                    ? VisualTreeHelper.GetParent(cur)
                    : null;
                if (parent == null)
                    parent = LogicalTreeHelper.GetParent(cur);
                cur = parent;
            }
            return false;
        }

        private Border CreateHeaderPill(TextBlock label, Action onClick)
        {
            var btn = new Border
            {
                Height = 32,
                Padding = new Thickness(14, 0, 14, 0),
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Opacity = 0.85,
                Child = label
            };
            btn.MouseEnter += (s, e) => AnimateDoubleSmooth(btn, OpacityProperty, 1.0, 120, null);
            btn.MouseLeave += (s, e) => AnimateDoubleSmooth(btn, OpacityProperty, 0.85, 140, null);
            btn.MouseLeftButtonDown += (s, e) => { e.Handled = true; onClick(); };
            return btn;
        }

        private Border BuildScalePopover(out TextBlock valText, out Slider slider)
        {
            var uiFont = new MediaFontFamily("Microsoft YaHei UI");
            var stack = new StackPanel { Orientation = Orientation.Vertical };

            var topRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleTb = new TextBlock
            {
                Text = "收纳篮大小",
                FontFamily = uiFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = System.Windows.Media.Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleTb, 0);
            topRow.Children.Add(titleTb);

            valText = new TextBlock
            {
                Text = AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent) + "%",
                FontFamily = uiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(125, 211, 252))
            };
            var valBadge = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(7, 1.5, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                Background = new SolidColorBrush(MediaColor.FromArgb(42, 56, 189, 248)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = valText
            };
            Grid.SetColumn(valBadge, 1);
            topRow.Children.Add(valBadge);

            var resetTb = new TextBlock
            {
                Text = "恢复默认",
                FontFamily = uiFont,
                FontSize = 11.2,
                Foreground = new SolidColorBrush(MediaColor.FromArgb(195, 210, 224, 245)),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            resetTb.MouseEnter += (s, e) => resetTb.Foreground = System.Windows.Media.Brushes.White;
            resetTb.MouseLeave += (s, e) => resetTb.Foreground = new SolidColorBrush(MediaColor.FromArgb(195, 210, 224, 245));
            resetTb.MouseLeftButtonDown += (s, e) => { e.Handled = true; ApplyLaunchpadScale(100, true); };
            Grid.SetColumn(resetTb, 2);
            topRow.Children.Add(resetTb);
            stack.Children.Add(topRow);

            // 4 Quick preset buttons
            var presetGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            int[] presets = { 80, 100, 115, 130 };
            string[] labels = { "紧凑", "标准", "舒适", "大号" };
            for (int i = 0; i < presets.Length; i++)
            {
                presetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                int pct = presets[i];
                var pStack = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
                pStack.Children.Add(new TextBlock
                {
                    Text = labels[i],
                    FontFamily = uiFont,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = System.Windows.Media.Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                pStack.Children.Add(new TextBlock
                {
                    Text = pct + "%",
                    FontFamily = uiFont,
                    FontSize = 10,
                    Foreground = new SolidColorBrush(MediaColor.FromArgb(180, 215, 226, 245)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 1, 0, 0)
                });
                var pb = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(4, 6, 4, 6),
                    Margin = new Thickness(i == 0 ? 0 : 3, 0, i == presets.Length - 1 ? 0 : 3, 0),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = pStack
                };
                pb.MouseLeftButtonDown += (s, e) => { e.Handled = true; ApplyLaunchpadScale(pct, true); };
                Grid.SetColumn(pb, i);
                presetGrid.Children.Add(pb);
                _scalePresetButtons[pct] = pb;
            }
            stack.Children.Add(presetGrid);

            // Slider row: [-]  Slider(70..135)  [+]
            var sliderRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnMinus = CreateScaleStepBtn("−", () => ApplyLaunchpadScale(_config.LaunchpadScalePercent - 5, true));
            Grid.SetColumn(btnMinus, 0);
            sliderRow.Children.Add(btnMinus);

            slider = new Slider
            {
                Minimum = 70,
                Maximum = 135,
                Value = AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent),
                SmallChange = 5,
                LargeChange = 10,
                TickFrequency = 5,
                IsSnapToTickEnabled = true,
                IsMoveToPointEnabled = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0)
            };
            slider.ValueChanged += (s, e) =>
            {
                if (_updatingScaleUi) return;
                ApplyLaunchpadScale((int)Math.Round(e.NewValue), false);
            };
            Grid.SetColumn(slider, 1);
            sliderRow.Children.Add(slider);

            var btnPlus = CreateScaleStepBtn("+", () => ApplyLaunchpadScale(_config.LaunchpadScalePercent + 5, true));
            Grid.SetColumn(btnPlus, 2);
            sliderRow.Children.Add(btnPlus);
            stack.Children.Add(sliderRow);

            stack.Children.Add(new TextBlock
            {
                Text = "提示：也可按住 Ctrl + 滚轮随时缩放，Ctrl + 0 还原",
                FontFamily = uiFont,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(MediaColor.FromArgb(155, 200, 214, 236)),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var card = new Border
            {
                Width = 286,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14, 12, 14, 11),
                Background = new SolidColorBrush(MediaColor.FromArgb(238, 18, 22, 34)),
                BorderBrush = new SolidColorBrush(MediaColor.FromArgb(115, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 78, 44, 0),
                Visibility = Visibility.Collapsed,
                Child = stack
            };
            UpdateScalePresetHighlights();
            return card;
        }

        private static Border CreateScaleStepBtn(string glyph, Action onClick)
        {
            var idle = new SolidColorBrush(MediaColor.FromArgb(28, 255, 255, 255));
            var hover = new SolidColorBrush(MediaColor.FromArgb(56, 255, 255, 255));
            var b = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(7),
                Background = idle,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = System.Windows.Media.Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, -1, 0, 0)
                }
            };
            b.MouseEnter += (s, e) => b.Background = hover;
            b.MouseLeave += (s, e) => b.Background = idle;
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private void ToggleScalePopover()
        {
            if (_scalePopover.Visibility == Visibility.Visible)
                HideScalePopover();
            else
            {
                SyncScaleControls();
                _scalePopover.Visibility = Visibility.Visible;
            }
        }

        private void HideScalePopover()
        {
            if (_scalePopover != null && _scalePopover.Visibility == Visibility.Visible)
                _scalePopover.Visibility = Visibility.Collapsed;
        }

        private void SyncScaleControls()
        {
            int pct = AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent);
            _updatingScaleUi = true;
            _scaleBtnLabel.Text = "大小 " + pct + "%";
            if (_scaleValueText != null) _scaleValueText.Text = pct + "%";
            if (_scaleSlider != null) _scaleSlider.Value = pct;
            UpdateScalePresetHighlights();
            _updatingScaleUi = false;
        }

        private void UpdateScalePresetHighlights()
        {
            int cur = AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent);
            foreach (var kv in _scalePresetButtons)
            {
                bool active = kv.Key == cur;
                kv.Value.Background = new SolidColorBrush(active
                    ? MediaColor.FromArgb(95, 56, 189, 248)
                    : MediaColor.FromArgb(24, 255, 255, 255));
                kv.Value.BorderBrush = new SolidColorBrush(active
                    ? MediaColor.FromArgb(185, 125, 211, 252)
                    : MediaColor.FromArgb(35, 255, 255, 255));
            }
        }

        private void ApplyLaunchpadScale(int requestedPercent, bool saveImmediately)
        {
            int clamped = AppConfig.ClampLaunchpadScale(requestedPercent);
            bool changed = clamped != _config.LaunchpadScalePercent;
            _config.LaunchpadScalePercent = clamped;
            SyncScaleControls();
            if (changed)
            {
                if (_isOpen) RenderBento();
                if (saveImmediately)
                {
                    _scaleSaveDebounce.Stop();
                    _config.Save();
                }
                else
                {
                    _scaleSaveDebounce.Stop();
                    _scaleSaveDebounce.Start();
                }
            }
        }

        private void OnWindowPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
                _dialogOverlay.Visibility != Visibility.Visible && !_isDragging)
            {
                e.Handled = true;
                int delta = e.Delta > 0 ? 5 : -5;
                ApplyLaunchpadScale(_config.LaunchpadScalePercent + delta, false);
            }
        }

        private Grid BuildInlineDialog(out Border card, out TextBlock title, out TextBox input)
        {
            var overlay = new Grid
            {
                Background = new SolidColorBrush(MediaColor.FromArgb(115, 0, 0, 0)),
                Visibility = Visibility.Collapsed
            };
            overlay.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource == overlay) CloseGroupDialog();
            };

            card = new Border
            {
                Width = 340,
                Padding = new Thickness(24, 20, 24, 20),
                CornerRadius = new CornerRadius(22),
                Background = new SolidColorBrush(MediaColor.FromArgb(232, 28, 33, 48)),
                BorderBrush = new SolidColorBrush(MediaColor.FromArgb(130, 255, 255, 255)),
                BorderThickness = new Thickness(1.2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var stack = new StackPanel();
            title = new TextBlock
            {
                Text = "新建分组",
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = System.Windows.Media.Brushes.White,
                Margin = new Thickness(0, 0, 0, 14)
            };

            var inputWrap = new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(MediaColor.FromArgb(38, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(MediaColor.FromArgb(110, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Height = 38,
                Margin = new Thickness(0, 0, 0, 16)
            };
            input = new TextBox
            {
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = System.Windows.Media.Brushes.White,
                CaretBrush = System.Windows.Media.Brushes.White,
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = 14,
                Padding = new Thickness(12, 0, 12, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            inputWrap.Child = input;

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancel = new Border
            {
                Height = 32, Padding = new Thickness(16, 0, 16, 0), CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(MediaColor.FromArgb(35, 255, 255, 255)),
                Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = "取消", FontFamily = new MediaFontFamily("Microsoft YaHei UI"), FontSize = 13,
                    Foreground = new SolidColorBrush(MediaColor.FromArgb(220, 255, 255, 255)),
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            btnCancel.MouseLeftButtonDown += (s, e) => { e.Handled = true; CloseGroupDialog(); };

            var btnOk = new Border
            {
                Height = 32, Padding = new Thickness(18, 0, 18, 0), CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(MediaColor.FromRgb(70, 155, 255)),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = "确定", FontFamily = new MediaFontFamily("Microsoft YaHei UI"), FontSize = 13,
                    FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            btnOk.MouseLeftButtonDown += (s, e) => { e.Handled = true; ConfirmGroupDialog(); };

            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(btnOk);

            stack.Children.Add(title);
            stack.Children.Add(inputWrap);
            stack.Children.Add(btnRow);
            card.Child = stack;
            overlay.Children.Add(card);
            return overlay;
        }

        private void OpenGroupDialog(string titleText, string initialValue, Action<string> onConfirm)
        {
            _suppressDeactivate = true;
            _dialogTitle.Text = titleText;
            _dialogInput.Text = initialValue ?? "";
            _dialogOnConfirm = onConfirm;
            _dialogOverlay.Visibility = Visibility.Visible;
            _dialogInput.Focus();
            _dialogInput.SelectAll();
        }

        private void ConfirmGroupDialog()
        {
            string val = (_dialogInput.Text ?? "").Trim();
            var cb = _dialogOnConfirm;
            CloseGroupDialog();
            if (!string.IsNullOrEmpty(val) && cb != null) cb(val);
        }

        private void CloseGroupDialog()
        {
            _dialogOverlay.Visibility = Visibility.Collapsed;
            _dialogOnConfirm = null;
            _suppressDeactivate = false;
            _searchBox.Focus();
        }

        public void ApplyGlassMode(GlassStyleMode mode)
        {
            _glassMode = mode;
            if (mode == GlassStyleMode.Light)
            {
                _frostTintLayer.Background = new LinearGradientBrush(
                    MediaColor.FromArgb(128, 245, 248, 255),
                    MediaColor.FromArgb(148, 232, 238, 248), 90);
                StyleHeaderPill(_searchPill, 140, 205, 26, 34, 48);
                StyleHeaderPill(_scaleBtn, 128, 195, 26, 34, 48);
                StyleHeaderPill(_newGroupBtn, 128, 195, 26, 34, 48);
                StyleHeaderPill(_desktopToggleBtn, 128, 195, 26, 34, 48);
                _searchBox.Foreground = new SolidColorBrush(MediaColor.FromRgb(22, 28, 42));
                _searchBox.CaretBrush = string.IsNullOrEmpty(_searchBox.Text) ? System.Windows.Media.Brushes.Transparent : new SolidColorBrush(MediaColor.FromRgb(22, 28, 42));
                _searchPlaceholder.Foreground = new SolidColorBrush(MediaColor.FromArgb(170, 45, 56, 75));
                _emptyLabel.Foreground = new SolidColorBrush(MediaColor.FromArgb(175, 35, 45, 62));
            }
            else if (mode == GlassStyleMode.Dark)
            {
                _frostTintLayer.Background = new RadialGradientBrush(
                    MediaColor.FromArgb(146, 14, 18, 30),
                    MediaColor.FromArgb(202, 7, 9, 16));
                StyleHeaderPill(_searchPill, 42, 92, 242, 246, 255);
                StyleHeaderPill(_scaleBtn, 38, 86, 235, 242, 255);
                StyleHeaderPill(_newGroupBtn, 38, 86, 235, 242, 255);
                StyleHeaderPill(_desktopToggleBtn, 38, 86, 235, 242, 255);
                _searchBox.Foreground = System.Windows.Media.Brushes.White;
                _searchBox.CaretBrush = string.IsNullOrEmpty(_searchBox.Text) ? System.Windows.Media.Brushes.Transparent : System.Windows.Media.Brushes.White;
                _searchPlaceholder.Foreground = new SolidColorBrush(MediaColor.FromArgb(180, 235, 240, 250));
                _emptyLabel.Foreground = new SolidColorBrush(MediaColor.FromArgb(190, 235, 240, 255));
            }
            else
            {
                _frostTintLayer.Background = new RadialGradientBrush(
                    MediaColor.FromArgb(92, 16, 20, 32),
                    MediaColor.FromArgb(148, 9, 12, 22));
                StyleHeaderPill(_searchPill, 52, 118, 248, 250, 255);
                StyleHeaderPill(_scaleBtn, 44, 102, 242, 248, 255);
                StyleHeaderPill(_newGroupBtn, 44, 102, 242, 248, 255);
                StyleHeaderPill(_desktopToggleBtn, 44, 102, 242, 248, 255);
                _searchBox.Foreground = System.Windows.Media.Brushes.White;
                _searchBox.CaretBrush = string.IsNullOrEmpty(_searchBox.Text) ? System.Windows.Media.Brushes.Transparent : System.Windows.Media.Brushes.White;
                _searchPlaceholder.Foreground = new SolidColorBrush(MediaColor.FromArgb(195, 242, 246, 255));
                _emptyLabel.Foreground = new SolidColorBrush(MediaColor.FromArgb(210, 245, 248, 255));
            }

            if (_isOpen) RenderBento();
        }

        private void StyleHeaderPill(Border pill, byte bgA, byte rimA, byte r, byte g, byte b)
        {
            pill.Background = new SolidColorBrush(MediaColor.FromArgb(bgA, 255, 255, 255));
            pill.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(rimA, 255, 255, 255));
            var tb = pill.Child as TextBlock;
            if (tb != null) tb.Foreground = new SolidColorBrush(MediaColor.FromRgb(r, g, b));
        }

        public void OpenFullscreen(Forms.Screen screen, BitmapSource rawBackdrop, BitmapSource blurredBackdrop,
            List<GroupModel> groups, Dictionary<string, DesktopEntry> entryMap, GlassStyleMode mode)
        {
            _isClosing = false;
            _isOpen = true;
            _openedAt = DateTime.UtcNow;
            _groups = groups;
            _entryMap = entryMap;
            _rawBackdropImage.Source = rawBackdrop;
            _backdropImage.Source = blurredBackdrop;
            ApplyGlassMode(mode);

            double dpiScale = GetMonitorDpiScale(screen);
            Left = screen.Bounds.Left / dpiScale;
            Top = screen.Bounds.Top / dpiScale;
            Width = screen.Bounds.Width / dpiScale;
            Height = screen.Bounds.Height / dpiScale;

            // Responsive column count for Bento islands
            _islandCols = Width >= 1180 ? 3 : 2;
            double sidePad = Math.Max(28, Width * 0.036);
            _bentoScroller.Padding = new Thickness(sidePad, 8, sidePad, 26);

            _searchBox.Text = "";
            _searchPlaceholder.Visibility = Visibility.Visible;
            _clearBtn.Visibility = Visibility.Collapsed;
            _searchBox.CaretBrush = System.Windows.Media.Brushes.Transparent;
            _dialogOverlay.Visibility = Visibility.Collapsed;
            HideScalePopover();
            SyncScaleControls();
            UpdateDesktopIconsToggleButton();
            RenderBento();

            _blurOverlayGroup.BeginAnimation(OpacityProperty, null);
            _contentLayout.BeginAnimation(OpacityProperty, null);
            _stageScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _stageScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _headerTranslate.BeginAnimation(TranslateTransform.YProperty, null);

            _blurOverlayGroup.Opacity = 0.0;
            _contentLayout.Opacity = 0.0;
            _stageScale.ScaleX = 1.07;
            _stageScale.ScaleY = 1.07;
            _headerTranslate.Y = -12;

            Show();
            Topmost = true;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.ForceForegroundWindow(hwnd);
            Activate();
            _searchBox.Focus();

            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var quintOut = new QuinticEase { EasingMode = EasingMode.EaseOut };

            _blurOverlayGroup.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = easeOut });
            _contentLayout.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(185)) { EasingFunction = easeOut });
            _stageScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.07, 1.0, TimeSpan.FromMilliseconds(230)) { EasingFunction = quintOut });
            _stageScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.07, 1.0, TimeSpan.FromMilliseconds(230)) { EasingFunction = quintOut });
            _headerTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = quintOut });
        }

        public void ReleaseVisualBuffers()
        {
            _rawBackdropImage.Source = null;
            _backdropImage.Source = null;
            _inboxHost.Child = null;
            _islandsGrid.Children.Clear();
            _islandVisuals.Clear();
        }

        public void CloseAnimated()
        {
            if (!_isOpen || _isClosing) return;
            if (_scaleSaveDebounce != null && _scaleSaveDebounce.IsEnabled)
            {
                _scaleSaveDebounce.Stop();
                _config.Save();
            }
            _hoveredGroupId = null;
            HideScalePopover();
            CancelDrag();
            _isClosing = true;

            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fadeBlur = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(145)) { EasingFunction = easeIn };
            var fadeUi = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(125)) { EasingFunction = easeIn };
            var sx = new DoubleAnimation(1.05, TimeSpan.FromMilliseconds(145)) { EasingFunction = easeIn };
            var sy = new DoubleAnimation(1.05, TimeSpan.FromMilliseconds(145)) { EasingFunction = easeIn };

            fadeBlur.Completed += (s, e) =>
            {
                _isOpen = false;
                _isClosing = false;
                Hide();
                if (ClosedToHidden != null) ClosedToHidden();
            };

            _blurOverlayGroup.BeginAnimation(OpacityProperty, fadeBlur);
            _contentLayout.BeginAnimation(OpacityProperty, fadeUi);
            _stageScale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            _stageScale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
        }

        public void RefreshData(List<GroupModel> groups, Dictionary<string, DesktopEntry> entryMap)
        {
            _groups = groups;
            _entryMap = entryMap;
            RenderBento();
        }

        public void UpdateDesktopIconsToggleButton()
        {
            bool hidden = NativeMethods.AreNativeDesktopIconsHidden();
            string hk = (string.IsNullOrEmpty(_config.ToggleIconsHotkey) || _config.ToggleIconsHotkey.Equals("OFF", StringComparison.OrdinalIgnoreCase))
                ? ""
                : " (" + _config.ToggleIconsHotkey + ")";
            _desktopToggleLabel.Text = (hidden ? "显示桌面图标" : "隐藏桌面图标") + hk;
        }

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(_searchBox.Text);
            _searchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            _clearBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            _searchBox.CaretBrush = empty
                ? System.Windows.Media.Brushes.Transparent
                : (_glassMode == GlassStyleMode.Light ? new SolidColorBrush(MediaColor.FromRgb(22, 28, 42)) : System.Windows.Media.Brushes.White);
            RenderBento();
        }

        private bool MatchesQuery(DesktopEntry entry, GroupModel group, string query)
        {
            if (string.IsNullOrEmpty(query)) return true;
            if (entry.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (!string.IsNullOrEmpty(entry.SearchAliases) && entry.SearchAliases.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (!entry.IsVirtualSystem && Path.GetFileName(entry.FullPath).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (group != null && group.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private void RenderBento()
        {
            _islandVisuals.Clear();
            _inboxHost.Child = null;
            _inboxHost.Visibility = Visibility.Collapsed;
            _islandsGrid.Children.Clear();
            _islandsGrid.RowDefinitions.Clear();
            _islandsGrid.ColumnDefinitions.Clear();

            string q = (_searchBox.Text ?? "").Trim();
            bool searching = !string.IsNullOrEmpty(q);
            _isSearchFiltering = searching;
            bool lightText = _glassMode != GlassStyleMode.Light;
            int totalVisibleItems = 0;

            double scale = AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent) / 100.0;
            double sidePad = Math.Max(20.0, Width * (scale > 1.0 ? Math.Max(0.018, 0.036 - (scale - 1.0) * 0.045) : 0.036));
            _bentoScroller.Padding = new Thickness(sidePad, 8, sidePad, 26);

            double contentSpan = Math.Max(600.0, Width - 2.0 * sidePad);
            if (scale < 1.0)
            {
                _bentoRootStack.MaxWidth = Math.Max(680.0, Math.Round(contentSpan * (0.48 + 0.52 * scale)));
                _bentoRootStack.HorizontalAlignment = HorizontalAlignment.Center;
            }
            else
            {
                _bentoRootStack.MaxWidth = double.PositiveInfinity;
                _bentoRootStack.HorizontalAlignment = HorizontalAlignment.Stretch;
            }

            double effectiveWidth = Math.Min(contentSpan, _bentoRootStack.MaxWidth);
            double tileMinW = Math.Round(92.0 * scale);
            double cardPadX = Math.Round(18.0 * (0.55 + 0.45 * scale));
            double cardMargin = Math.Round(10.0 * (0.60 + 0.40 * scale));
            int normalSlotCols = Width >= 980 ? 4 : 3;

            double minIslandW = tileMinW * normalSlotCols + cardPadX * 2.0 + cardMargin * 2.0;
            if (Width >= 1180 && effectiveWidth + 48.0 >= minIslandW * 3.0)
                _islandCols = 3;
            else if (effectiveWidth + 36.0 >= minIslandW * 2.0)
                _islandCols = 2;
            else
                _islandCols = 1;

            int islandCols = Math.Max(1, _islandCols);
            for (int c = 0; c < islandCols; c++)
                _islandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int inboxSlotCols = Math.Max(4, Math.Min(14, (int)((effectiveWidth - 40.0) / Math.Max(74.0, 114.0 * scale))));

            // Pre-collect visible normal groups so auto rows align cleanly while custom-row baskets keep independent heights!
            var visibleNormalGroups = new List<GroupModel>();
            var visibleNormalAutoRows = new List<int>();
            var visibleNormalMinRows = new List<int>();
            GroupModel visibleInbox = null;

            foreach (var g in _groups)
            {
                int matchCount = 0;
                int maxOccupiedIdx = -1;
                for (int i = 0; i < g.ItemPaths.Count; i++)
                {
                    string path = g.ItemPaths[i];
                    DesktopEntry entry;
                    if (!string.IsNullOrWhiteSpace(path) && _entryMap.TryGetValue(path, out entry) && MatchesQuery(entry, g, q))
                    {
                        matchCount++;
                        maxOccupiedIdx = i;
                    }
                }

                if (g.IsInbox && matchCount == 0) continue;
                if (searching && matchCount == 0) continue;

                totalVisibleItems += matchCount;

                if (g.IsInbox)
                {
                    visibleInbox = g;
                }
                else
                {
                    visibleNormalGroups.Add(g);
                    int minOccupiedRows = maxOccupiedIdx >= 0 ? (maxOccupiedIdx / normalSlotCols) + 1 : 1;
                    // Auto mode guarantees at least 2 rows and at least 1 open slot for easy dragging
                    int autoRows = Math.Max(2, (maxOccupiedIdx + 1) / normalSlotCols + 1);
                    visibleNormalMinRows.Add(minOccupiedRows);
                    visibleNormalAutoRows.Add(autoRows);
                }
            }

            if (visibleInbox != null)
            {
                int maxInboxIdx = -1;
                for (int i = 0; i < visibleInbox.ItemPaths.Count; i++)
                {
                    string path = visibleInbox.ItemPaths[i];
                    DesktopEntry entry;
                    if (!string.IsNullOrWhiteSpace(path) && _entryMap.TryGetValue(path, out entry) && MatchesQuery(entry, visibleInbox, q))
                        maxInboxIdx = i;
                }
                int inboxRows = Math.Max(1, (maxInboxIdx + 1) / inboxSlotCols + 1);
                var iv = BuildGlassIsland(visibleInbox, q, searching, lightText, inboxSlotCols, inboxRows, 1, false);
                _islandVisuals.Add(iv);
                _inboxHost.Child = iv.CardBorder;
                _inboxHost.Visibility = Visibility.Visible;
            }

            int totalRows = (visibleNormalGroups.Count + islandCols - 1) / islandCols;
            for (int r = 0; r < totalRows; r++)
                _islandsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int idx = 0; idx < visibleNormalGroups.Count; idx++)
            {
                int rowIdx = idx / islandCols;
                int colIdx = idx % islandCols;
                int rowStart = rowIdx * islandCols;
                int rowEnd = Math.Min(visibleNormalGroups.Count, rowStart + islandCols);

                bool anyCustomInRow = false;
                int alignedAutoRows = 2;
                for (int k = rowStart; k < rowEnd; k++)
                {
                    if (visibleNormalGroups[k].CustomRows > 0) anyCustomInRow = true;
                    if (visibleNormalAutoRows[k] > alignedAutoRows) alignedAutoRows = visibleNormalAutoRows[k];
                }

                GroupModel g = visibleNormalGroups[idx];
                int minRows = visibleNormalMinRows[idx];
                int finalRows = anyCustomInRow
                    ? (g.CustomRows > 0 ? Math.Max(g.CustomRows, minRows) : visibleNormalAutoRows[idx])
                    : alignedAutoRows;

                var iv = BuildGlassIsland(g, q, searching, lightText, normalSlotCols, finalRows, minRows, anyCustomInRow);
                _islandVisuals.Add(iv);
                Grid.SetRow(iv.CardBorder, rowIdx);
                Grid.SetColumn(iv.CardBorder, colIdx);
                _islandsGrid.Children.Add(iv.CardBorder);
            }

            _emptyLabel.Visibility = (searching && totalVisibleItems == 0) ? Visibility.Visible : Visibility.Collapsed;
        }

        private IslandVisual BuildGlassIsland(GroupModel group, string query, bool searching, bool lightText, int slotCols, int slotRows, int minOccupiedRows, bool independentHeight)
        {
            var matchedEntries = new List<DesktopEntry>();
            for (int i = 0; i < group.ItemPaths.Count; i++)
            {
                string path = group.ItemPaths[i];
                DesktopEntry entry;
                if (!string.IsNullOrWhiteSpace(path) && _entryMap.TryGetValue(path, out entry) && MatchesQuery(entry, group, query))
                    matchedEntries.Add(entry);
            }

            MediaColor accent = ParseHexColor(group.AccentHex, MediaColor.FromRgb(96, 195, 255));
            MediaColor bgTop = group.IsInbox
                ? (lightText ? MediaColor.FromArgb(62, 56, 189, 248) : MediaColor.FromArgb(148, 224, 242, 254))
                : (lightText ? MediaColor.FromArgb(52, 255, 255, 255) : MediaColor.FromArgb(158, 255, 255, 255));
            MediaColor bgBot = group.IsInbox
                ? (lightText ? MediaColor.FromArgb(34, 30, 120, 195) : MediaColor.FromArgb(118, 210, 235, 255))
                : (lightText ? MediaColor.FromArgb(26, 220, 232, 255) : MediaColor.FromArgb(124, 240, 246, 255));
            MediaColor rimCol = group.IsInbox
                ? MediaColor.FromArgb(175, 110, 215, 255)
                : (lightText ? MediaColor.FromArgb(92, 255, 255, 255) : MediaColor.FromArgb(225, 255, 255, 255));

            double scale = AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent) / 100.0;
            double cardRadius = Math.Round(24.0 * (0.65 + 0.35 * scale));
            double cardMargin = Math.Round(10.0 * (0.60 + 0.40 * scale));
            double cardPadX = Math.Round(18.0 * (0.55 + 0.45 * scale));
            double cardPadY = Math.Round(15.0 * (0.55 + 0.45 * scale));
            double titleFont = Math.Round(14.0 * (0.50 + 0.50 * scale), 1);

            var card = new Border
            {
                CornerRadius = new CornerRadius(cardRadius),
                Margin = group.IsInbox ? new Thickness(0) : new Thickness(cardMargin),
                Padding = new Thickness(cardPadX, cardPadY, cardPadX, Math.Max(10, cardPadY - 1)),
                Background = new LinearGradientBrush(bgTop, bgBot, 125),
                BorderBrush = new SolidColorBrush(rimCol),
                BorderThickness = new Thickness(1.2),
                VerticalAlignment = independentHeight ? VerticalAlignment.Top : VerticalAlignment.Stretch
            };

            var iv = new IslandVisual
            {
                Group = group,
                CardBorder = card,
                NormalBorderColor = rimCol,
                NormalBgColor = bgTop
            };

            var outer = new DockPanel { LastChildFill = true };

            // Island Header: Accent dot + Title + Count + Subtle [...] action menu
            var header = new Grid { Margin = new Thickness(4, 0, 2, 8) };
            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var dot = new Border
            {
                Width = 9, Height = 9, CornerRadius = new CornerRadius(4.5),
                Background = new SolidColorBrush(accent),
                Margin = new Thickness(0, 1, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var titleText = new TextBlock
            {
                Text = group.IsInbox ? "✨ " + group.Name + "（拖进下方任意格子即可归类）" : group.Name,
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = titleFont,
                FontWeight = FontWeights.SemiBold,
                Foreground = lightText
                    ? new SolidColorBrush(MediaColor.FromArgb(242, 255, 255, 255))
                    : new SolidColorBrush(MediaColor.FromRgb(22, 30, 46)),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = group.IsInbox ? Cursors.Arrow : Cursors.Hand
            };
            if (!group.IsInbox)
            {
                titleText.MouseLeftButtonDown += (s, e) =>
                {
                    if (e.ClickCount == 2)
                    {
                        e.Handled = true;
                        OpenGroupDialog("重命名分组", group.Name, newName =>
                        {
                            _controller.RenameGroup(group, newName);
                            RenderBento();
                        });
                    }
                };
            }

            var countBadge = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(9, 1, 0, 0),
                Background = new SolidColorBrush(lightText ? MediaColor.FromArgb(38, 255, 255, 255) : MediaColor.FromArgb(24, 20, 30, 50)),
                Child = new TextBlock
                {
                    Text = matchedEntries.Count.ToString(),
                    FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                    FontSize = 11,
                    Foreground = lightText
                        ? new SolidColorBrush(MediaColor.FromArgb(200, 240, 245, 255))
                        : new SolidColorBrush(MediaColor.FromArgb(180, 35, 45, 65))
                }
            };

            titleStack.Children.Add(dot);
            titleStack.Children.Add(titleText);
            titleStack.Children.Add(countBadge);
            header.Children.Add(titleStack);

            if (!group.IsInbox)
            {
                var actionBar = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                System.Windows.Media.Brush btnFg = lightText ? (System.Windows.Media.Brush)System.Windows.Media.Brushes.White : new SolidColorBrush(MediaColor.FromRgb(30, 40, 58));
                System.Windows.Media.Brush hoverBg = new SolidColorBrush(lightText ? MediaColor.FromArgb(46, 255, 255, 255) : MediaColor.FromArgb(32, 20, 30, 50));

                // Subtle hover-only [- / +] quick row stepper for this individual basket (hidden during search)
                if (!searching)
                {
                    var rowStepper = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 4, 0),
                        Opacity = string.Equals(_hoveredGroupId, group.Id, StringComparison.Ordinal) ? 1.0 : 0.0
                    };
                    bool canShrink = slotRows > minOccupiedRows;
                    bool canGrow = slotRows < 8;

                    var btnLess = new Border
                    {
                        Width = 22, Height = 22, CornerRadius = new CornerRadius(6),
                        Background = System.Windows.Media.Brushes.Transparent,
                        Cursor = canShrink ? Cursors.Hand : Cursors.Arrow,
                        Opacity = canShrink ? 0.92 : 0.30,
                        ToolTip = canShrink ? ("减少 1 行（当前 " + slotRows + " 行）") : ("已有 " + minOccupiedRows + " 行图标，无法继续缩小"),
                        Child = new TextBlock
                        {
                            Text = "−",
                            FontSize = 13, FontWeight = FontWeights.SemiBold,
                            Foreground = btnFg,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, -1, 0, 0)
                        }
                    };
                    if (canShrink)
                    {
                        btnLess.MouseEnter += (s, e) => btnLess.Background = hoverBg;
                        btnLess.MouseLeave += (s, e) => btnLess.Background = System.Windows.Media.Brushes.Transparent;
                        btnLess.MouseLeftButtonDown += (s, e) =>
                        {
                            e.Handled = true;
                            _hoveredGroupId = group.Id;
                            _controller.SetGroupRows(group, Math.Max(minOccupiedRows, slotRows - 1));
                            RenderBento();
                        };
                    }
                    else
                    {
                        btnLess.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                    }

                    var btnMoreRows = new Border
                    {
                        Width = 22, Height = 22, CornerRadius = new CornerRadius(6),
                        Margin = new Thickness(2, 0, 0, 0),
                        Background = System.Windows.Media.Brushes.Transparent,
                        Cursor = canGrow ? Cursors.Hand : Cursors.Arrow,
                        Opacity = canGrow ? 0.92 : 0.30,
                        ToolTip = canGrow ? ("增加 1 行（当前 " + slotRows + " 行）") : "已达最大 8 行",
                        Child = new TextBlock
                        {
                            Text = "+",
                            FontSize = 13, FontWeight = FontWeights.SemiBold,
                            Foreground = btnFg,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, -1, 0, 0)
                        }
                    };
                    if (canGrow)
                    {
                        btnMoreRows.MouseEnter += (s, e) => btnMoreRows.Background = hoverBg;
                        btnMoreRows.MouseLeave += (s, e) => btnMoreRows.Background = System.Windows.Media.Brushes.Transparent;
                        btnMoreRows.MouseLeftButtonDown += (s, e) =>
                        {
                            e.Handled = true;
                            _hoveredGroupId = group.Id;
                            _controller.SetGroupRows(group, Math.Min(8, slotRows + 1));
                            RenderBento();
                        };
                    }
                    else
                    {
                        btnMoreRows.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                    }

                    rowStepper.Children.Add(btnLess);
                    rowStepper.Children.Add(btnMoreRows);
                    actionBar.Children.Add(rowStepper);

                    card.MouseEnter += (s, e) =>
                    {
                        _hoveredGroupId = group.Id;
                        AnimateDoubleSmooth(rowStepper, OpacityProperty, 1.0, 120, null);
                    };
                    card.MouseLeave += (s, e) =>
                    {
                        if (string.Equals(_hoveredGroupId, group.Id, StringComparison.Ordinal)) _hoveredGroupId = null;
                        AnimateDoubleSmooth(rowStepper, OpacityProperty, 0.0, 140, null);
                    };
                }

                var moreBtn = new Border
                {
                    Width = 28, Height = 24, CornerRadius = new CornerRadius(8),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = System.Windows.Media.Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Opacity = 0.55,
                    Child = new TextBlock
                    {
                        Text = "···",
                        FontSize = 15, FontWeight = FontWeights.Bold,
                        Foreground = btnFg,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, -3, 0, 0)
                    }
                };
                var gMenu = BuildGroupContextMenu(group, slotRows, minOccupiedRows);
                moreBtn.MouseEnter += (s, e) =>
                {
                    moreBtn.Background = hoverBg;
                    AnimateDoubleSmooth(moreBtn, OpacityProperty, 1.0, 110, null);
                };
                moreBtn.MouseLeave += (s, e) =>
                {
                    moreBtn.Background = System.Windows.Media.Brushes.Transparent;
                    AnimateDoubleSmooth(moreBtn, OpacityProperty, 0.55, 130, null);
                };
                moreBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    gMenu.PlacementTarget = moreBtn;
                    gMenu.IsOpen = true;
                };
                actionBar.Children.Add(moreBtn);
                header.Children.Add(actionBar);
            }

            DockPanel.SetDock(header, Dock.Top);
            outer.Children.Add(header);

            if (searching)
            {
                // Compact match view while searching
                var wrap = new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    Background = System.Windows.Media.Brushes.Transparent
                };
                for (int i = 0; i < matchedEntries.Count; i++)
                {
                    var tv = BuildBentoTile(matchedEntries[i], group, i, lightText);
                    iv.Tiles.Add(tv);
                    wrap.Children.Add(tv.Container);
                }
                outer.Children.Add(wrap);
            }
            else
            {
                // Free-slot grid inside the Bento glass island!
                var bodyHost = new Grid { Background = System.Windows.Media.Brushes.Transparent };

                if (matchedEntries.Count == 0)
                {
                    bodyHost.Children.Add(new TextBlock
                    {
                        Text = "把任意图标拖到任意格子即可归组",
                        FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                        FontSize = 12,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = lightText
                            ? new SolidColorBrush(MediaColor.FromArgb(125, 240, 245, 255))
                            : new SolidColorBrush(MediaColor.FromArgb(125, 40, 50, 70)),
                        IsHitTestVisible = false
                    });
                }

                var slotGrid = new UniformGrid
                {
                    Columns = slotCols,
                    Rows = slotRows,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = System.Windows.Media.Brushes.Transparent
                };

                int totalSlots = slotCols * slotRows;
                double slotHeight = Math.Round(104.0 * scale);
                double slotRadius = Math.Round(16.0 * (0.65 + 0.35 * scale));
                for (int slotIdx = 0; slotIdx < totalSlots; slotIdx++)
                {
                    var slotHost = new Grid
                    {
                        Height = slotHeight,
                        Margin = new Thickness(2, 2, 2, 3),
                        Background = System.Windows.Media.Brushes.Transparent
                    };

                    var slotGuide = new Border
                    {
                        CornerRadius = new CornerRadius(slotRadius),
                        Margin = new Thickness(3),
                        Opacity = 0.0,
                        Background = new SolidColorBrush(lightText
                            ? MediaColor.FromArgb(24, 255, 255, 255)
                            : MediaColor.FromArgb(52, 255, 255, 255)),
                        BorderBrush = new SolidColorBrush(lightText
                            ? MediaColor.FromArgb(72, 255, 255, 255)
                            : MediaColor.FromArgb(120, 120, 145, 185)),
                        BorderThickness = new Thickness(1),
                        IsHitTestVisible = false
                    };

                    var dropOutline = new Border
                    {
                        CornerRadius = new CornerRadius(slotRadius),
                        Margin = new Thickness(2),
                        Opacity = 0.0,
                        Background = new SolidColorBrush(MediaColor.FromArgb(52, 96, 195, 255)),
                        BorderBrush = new SolidColorBrush(MediaColor.FromArgb(240, 145, 220, 255)),
                        BorderThickness = new Thickness(2),
                        IsHitTestVisible = false
                    };

                    slotHost.Children.Add(slotGuide);
                    slotHost.Children.Add(dropOutline);

                    TileVisual tv = null;
                    if (slotIdx < group.ItemPaths.Count && !string.IsNullOrWhiteSpace(group.ItemPaths[slotIdx]))
                    {
                        DesktopEntry entry;
                        if (_entryMap.TryGetValue(group.ItemPaths[slotIdx], out entry))
                        {
                            tv = BuildBentoTile(entry, group, slotIdx, lightText);
                            iv.Tiles.Add(tv);
                            slotHost.Children.Add(tv.Container);
                        }
                    }

                    var sv = new SlotVisual
                    {
                        Group = group,
                        SlotIndex = slotIdx,
                        HostGrid = slotHost,
                        SlotGuideBorder = slotGuide,
                        DropOutline = dropOutline,
                        Tile = tv
                    };
                    iv.Slots.Add(sv);
                    slotGrid.Children.Add(slotHost);
                }

                bodyHost.Children.Add(slotGrid);
                outer.Children.Add(bodyHost);
            }

            card.Child = outer;
            return iv;
        }

        private ContextMenu BuildGroupContextMenu(GroupModel group, int currentRows, int minOccupiedRows)
        {
            var menu = new ContextMenu();
            menu.Opened += (s, e) => _suppressDeactivate = true;
            menu.Closed += (s, e) => { _suppressDeactivate = false; _lastMenuClosedAt = DateTime.UtcNow; };

            var mRows = new MenuItem
            {
                Header = group.CustomRows > 0
                    ? ("调整此收纳篮行数（当前 " + currentRows + " 行）")
                    : ("调整此收纳篮行数（自动 · " + currentRows + " 行）")
            };
            var mAuto = new MenuItem
            {
                Header = "自动（按图标自适应）",
                IsCheckable = true,
                IsChecked = group.CustomRows == 0
            };
            mAuto.Click += (s, e) => { _controller.SetGroupRows(group, 0); RenderBento(); };
            mRows.Items.Add(mAuto);
            mRows.Items.Add(new Separator());
            for (int r = 1; r <= 8; r++)
            {
                int targetR = r;
                bool blocked = targetR < minOccupiedRows;
                var mR = new MenuItem
                {
                    Header = blocked ? (targetR + " 行（已有 " + minOccupiedRows + " 行图标）") : (targetR + " 行"),
                    IsCheckable = !blocked,
                    IsChecked = !blocked && group.CustomRows == targetR,
                    IsEnabled = !blocked
                };
                if (!blocked)
                    mR.Click += (s, e) => { _controller.SetGroupRows(group, targetR); RenderBento(); };
                mRows.Items.Add(mR);
            }
            menu.Items.Add(mRows);
            menu.Items.Add(new Separator());

            var mRen = new MenuItem { Header = "重命名分组" };
            mRen.Click += (s, e) => OpenGroupDialog("重命名分组", group.Name, newName =>
            {
                _controller.RenameGroup(group, newName);
                RenderBento();
            });
            menu.Items.Add(mRen);

            var mPrev = new MenuItem { Header = "向前移动分组" };
            mPrev.Click += (s, e) => { _controller.MoveGroupOrder(group, -1); RenderBento(); };
            menu.Items.Add(mPrev);

            var mNext = new MenuItem { Header = "向后移动分组" };
            mNext.Click += (s, e) => { _controller.MoveGroupOrder(group, 1); RenderBento(); };
            menu.Items.Add(mNext);

            menu.Items.Add(new Separator());
            var mDel = new MenuItem { Header = "删除此分组（图标移至「新加入」）" };
            mDel.Click += (s, e) => { _controller.DeleteGroup(group); RenderBento(); };
            menu.Items.Add(mDel);

            return menu;
        }

        private TileVisual BuildBentoTile(DesktopEntry entry, GroupModel group, int slotIndex, bool lightText)
        {
            double scale = AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent) / 100.0;
            double tileMinW = Math.Round(92.0 * scale);
            double tileHeight = Math.Round(104.0 * scale);
            double iconSize = Math.Round(52.0 * scale);
            double labelFont = Math.Round(11.5 * (0.45 + 0.55 * scale), 1);
            double labelMaxH = Math.Round(32.0 * (0.50 + 0.50 * scale));
            double haloRadius = Math.Round(16.0 * (0.65 + 0.35 * scale));

            var swapSlide = new TranslateTransform(0, 0);
            var container = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                MinWidth = tileMinW,
                Height = tileHeight,
                Cursor = Cursors.Hand,
                Background = System.Windows.Media.Brushes.Transparent,
                RenderTransform = swapSlide
            };

            var hoverHalo = new Border
            {
                CornerRadius = new CornerRadius(haloRadius),
                Margin = new Thickness(2),
                Opacity = 0.0,
                Background = new SolidColorBrush(lightText
                    ? MediaColor.FromArgb(46, 255, 255, 255)
                    : MediaColor.FromArgb(140, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(lightText
                    ? MediaColor.FromArgb(120, 255, 255, 255)
                    : MediaColor.FromArgb(225, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false
            };

            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var iconScale = new ScaleTransform(1.0, 1.0);
            var iconLift = new TranslateTransform(0, 0);
            var iconTg = new TransformGroup();
            iconTg.Children.Add(iconScale);
            iconTg.Children.Add(iconLift);

            var img = new System.Windows.Controls.Image
            {
                Source = entry.IconImage,
                Width = iconSize,
                Height = iconSize,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, Math.Round(3.0 * scale), 0, Math.Round(6.0 * scale)),
                RenderTransformOrigin = new MediaPoint(0.5, 0.5),
                RenderTransform = iconTg
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var labelGrid = new Grid { Width = tileMinW, MaxHeight = labelMaxH };
            if (lightText)
            {
                labelGrid.Children.Add(new TextBlock
                {
                    Text = entry.DisplayName,
                    FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                    FontSize = labelFont,
                    Foreground = new SolidColorBrush(MediaColor.FromArgb(145, 0, 0, 0)),
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = labelMaxH,
                    Margin = new Thickness(0, 1, 0, 0),
                    IsHitTestVisible = false
                });
            }
            labelGrid.Children.Add(new TextBlock
            {
                Text = entry.DisplayName,
                FontFamily = new MediaFontFamily("Microsoft YaHei UI"),
                FontSize = labelFont,
                Foreground = lightText
                    ? System.Windows.Media.Brushes.White
                    : new SolidColorBrush(MediaColor.FromRgb(18, 24, 38)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = labelMaxH
            });

            stack.Children.Add(img);
            stack.Children.Add(labelGrid);

            container.Children.Add(hoverHalo);
            container.Children.Add(stack);

            var tv = new TileVisual
            {
                Entry = entry,
                Group = group,
                SlotIndex = slotIndex,
                Container = container,
                SwapSlide = swapSlide,
                HoverHalo = hoverHalo,
                IconScale = iconScale,
                IconLift = iconLift
            };

            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var backOut = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.24 };

            container.MouseEnter += (s, e) =>
            {
                if (_isDragging || (DateTime.UtcNow - _lastDropTime).TotalMilliseconds < 260) return;
                AnimateDoubleSmooth(hoverHalo, OpacityProperty, 1.0, 125, easeOut);
                AnimateDoubleSmooth(iconScale, ScaleTransform.ScaleXProperty, 1.15, 165, backOut);
                AnimateDoubleSmooth(iconScale, ScaleTransform.ScaleYProperty, 1.15, 165, backOut);
                AnimateDoubleSmooth(iconLift, TranslateTransform.YProperty, -4, 150, easeOut);
            };
            container.MouseLeave += (s, e) =>
            {
                if (_isDragging) return;
                AnimateDoubleSmooth(hoverHalo, OpacityProperty, 0.0, 150, easeOut);
                AnimateDoubleSmooth(iconScale, ScaleTransform.ScaleXProperty, 1.0, 150, easeOut);
                AnimateDoubleSmooth(iconScale, ScaleTransform.ScaleYProperty, 1.0, 150, easeOut);
                AnimateDoubleSmooth(iconLift, TranslateTransform.YProperty, 0, 150, easeOut);
            };
            container.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                AnimateDoubleSmooth(iconScale, ScaleTransform.ScaleXProperty, 0.92, 70, easeOut);
                AnimateDoubleSmooth(iconScale, ScaleTransform.ScaleYProperty, 0.92, 70, easeOut);
                _dragCandidate = tv;
                _dragStartPt = e.GetPosition(this);
                _isDragging = false;
            };

            container.ContextMenu = BuildTileContextMenu(entry, group);
            return tv;
        }

        private ContextMenu BuildTileContextMenu(DesktopEntry entry, GroupModel currentGroup)
        {
            var ctx = new ContextMenu();
            ctx.Opened += (s, e) => _suppressDeactivate = true;
            ctx.Closed += (s, e) => { _suppressDeactivate = false; _lastMenuClosedAt = DateTime.UtcNow; };

            var mOpen = new MenuItem { Header = "打开" };
            mOpen.Click += (s, e) => LaunchEntry(entry, false);
            ctx.Items.Add(mOpen);

            if (entry.IsRecycleBin)
            {
                var mEmpty = new MenuItem { Header = "清空回收站" };
                mEmpty.Click += (s, e) =>
                {
                    _suppressDeactivate = true;
                    try { NativeMethods.SHEmptyRecycleBin(new WindowInteropHelper(this).Handle, null, 0); }
                    catch { }
                    finally { _suppressDeactivate = false; }
                    _controller.RequestRefreshFromWindow();
                };
                ctx.Items.Add(mEmpty);
            }
            else if (!entry.IsDirectory && !entry.IsVirtualSystem)
            {
                var mAdmin = new MenuItem { Header = "以管理员身份运行" };
                mAdmin.Click += (s, e) => LaunchEntry(entry, true);
                ctx.Items.Add(mAdmin);
            }

            // Quick "移动到分组" submenu
            var moveMenu = new MenuItem { Header = "移动到分组" };
            foreach (var g in _groups)
            {
                if (g.IsInbox || g == currentGroup) continue;
                var targetG = g;
                var sub = new MenuItem { Header = g.Name };
                sub.Click += (s, e) =>
                {
                    _controller.MoveItemToGroupFirstFreeSlot(entry.FullPath, currentGroup, targetG);
                    RenderBento();
                };
                moveMenu.Items.Add(sub);
            }
            if (moveMenu.Items.Count > 0) ctx.Items.Add(moveMenu);

            if (!entry.IsVirtualSystem)
            {
                var mLoc = new MenuItem { Header = "打开原文件所在位置" };
                mLoc.Click += (s, e) =>
                {
                    CloseAnimated();
                    try { Process.Start("explorer.exe", "/select,\"" + entry.FullPath + "\""); } catch { }
                };
                ctx.Items.Add(mLoc);
            }

            ctx.Items.Add(new Separator());
            var mRef = new MenuItem { Header = "刷新桌面列表 (F5)" };
            mRef.Click += (s, e) => _controller.RequestRefreshFromWindow();
            ctx.Items.Add(mRef);

            var mSmart = new MenuItem { Header = "重新一键智能分组" };
            mSmart.Click += (s, e) => _controller.ResetSmartGroups();
            ctx.Items.Add(mSmart);

            return ctx;
        }

        private void OnWindowMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragCandidate == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { CancelDrag(); return; }
            if (_isSearchFiltering) return; // keep sparse slots intact while searching

            MediaPoint pt = e.GetPosition(this);
            if (!_isDragging)
            {
                double dx = pt.X - _dragStartPt.X;
                double dy = pt.Y - _dragStartPt.Y;
                if (dx * dx + dy * dy < 64.0) return; // 8px drag threshold
                StartDrag(_dragCandidate, pt);
            }

            UpdateDrag(pt);
        }

        private void StartDrag(TileVisual tv, MediaPoint pt)
        {
            _isDragging = true;
            AnimateDoubleSmooth(tv.Container, OpacityProperty, 0.22, 100, null);
            AnimateDoubleSmooth(tv.HoverHalo, OpacityProperty, 0.0, 90, null);

            // Fade in subtle glass slot guides for every free slot (and source slot) so drop targets are crystal clear
            foreach (var iv in _islandVisuals)
            {
                foreach (var sv in iv.Slots)
                {
                    if (sv.Tile == null || sv.Tile == tv)
                        AnimateDoubleSmooth(sv.SlotGuideBorder, OpacityProperty, 0.58, 130, null);
                }
            }

            double scale = AppConfig.ClampLaunchpadScale(_config.LaunchpadScalePercent) / 100.0;
            double ghostSize = Math.Round(86.0 * scale);
            double ghostIcon = Math.Round(64.0 * scale);
            double ghostHalf = ghostSize / 2.0;

            _dragGhost = new Border
            {
                Width = ghostSize, Height = ghostSize, CornerRadius = new CornerRadius(Math.Round(22.0 * (0.65 + 0.35 * scale))),
                Background = new SolidColorBrush(MediaColor.FromArgb(68, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(MediaColor.FromArgb(200, 255, 255, 255)),
                BorderThickness = new Thickness(1.2),
                Opacity = 0.96,
                IsHitTestVisible = false,
                Child = new System.Windows.Controls.Image
                {
                    Source = tv.Entry.IconImage,
                    Width = ghostIcon, Height = ghostIcon,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            _dragCanvas.Children.Clear();
            _dragCanvas.Children.Add(_dragGhost);
            Canvas.SetLeft(_dragGhost, pt.X - ghostHalf);
            Canvas.SetTop(_dragGhost, pt.Y - ghostHalf);
            CaptureMouse();
        }

        private void UpdateDrag(MediaPoint pt)
        {
            if (_dragGhost != null)
            {
                Canvas.SetLeft(_dragGhost, pt.X - (_dragGhost.Width / 2.0));
                Canvas.SetTop(_dragGhost, pt.Y - (_dragGhost.Height / 2.0));
            }

            // Hit test which Bento glass island and exact free/occupied slot cursor is over
            IslandVisual hitIsland = null;
            SlotVisual hitSlot = null;

            foreach (var iv in _islandVisuals)
            {
                if (iv.CardBorder.ActualWidth <= 0 || iv.CardBorder.ActualHeight <= 0) continue;
                MediaPoint tl = iv.CardBorder.TranslatePoint(new MediaPoint(0, 0), this);
                if (pt.X >= tl.X && pt.X <= tl.X + iv.CardBorder.ActualWidth &&
                    pt.Y >= tl.Y && pt.Y <= tl.Y + iv.CardBorder.ActualHeight)
                {
                    hitIsland = iv;
                    SlotVisual exactSlot = null;
                    SlotVisual nearestSlot = null;
                    double bestDist = double.MaxValue;

                    foreach (var sv in iv.Slots)
                    {
                        if (sv.HostGrid.ActualWidth <= 0 || sv.HostGrid.ActualHeight <= 0) continue;
                        MediaPoint stl = sv.HostGrid.TranslatePoint(new MediaPoint(0, 0), this);
                        if (pt.X >= stl.X && pt.X <= stl.X + sv.HostGrid.ActualWidth &&
                            pt.Y >= stl.Y && pt.Y <= stl.Y + sv.HostGrid.ActualHeight)
                        {
                            exactSlot = sv;
                            break;
                        }
                        double cx = stl.X + sv.HostGrid.ActualWidth / 2.0;
                        double cy = stl.Y + sv.HostGrid.ActualHeight / 2.0;
                        double d2 = (pt.X - cx) * (pt.X - cx) + (pt.Y - cy) * (pt.Y - cy);
                        if (d2 < bestDist)
                        {
                            bestDist = d2;
                            nearestSlot = sv;
                        }
                    }

                    hitSlot = exactSlot ?? nearestSlot;
                    if (hitSlot != null && hitSlot.Group == _dragCandidate.Group && hitSlot.SlotIndex == _dragCandidate.SlotIndex)
                        hitSlot = null;
                    break;
                }
            }

            // Highlight target glass island rim smoothly
            if (_hoverTargetIsland != hitIsland)
            {
                if (_hoverTargetIsland != null)
                {
                    _hoverTargetIsland.CardBorder.BorderBrush = new SolidColorBrush(_hoverTargetIsland.NormalBorderColor);
                    _hoverTargetIsland.CardBorder.BorderThickness = new Thickness(1.2);
                }
                _hoverTargetIsland = hitIsland;
                if (_hoverTargetIsland != null && _hoverTargetIsland.Group != _dragCandidate.Group)
                {
                    _hoverTargetIsland.CardBorder.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(235, 110, 210, 255));
                    _hoverTargetIsland.CardBorder.BorderThickness = new Thickness(2.0);
                }
            }

            // Highlight target slot outline smoothly (works for BOTH empty free slots and occupied swap slots!)
            if (_hoverTargetSlot != hitSlot)
            {
                if (_hoverTargetSlot != null) AnimateDoubleSmooth(_hoverTargetSlot.DropOutline, OpacityProperty, 0.0, 100, null);
                _hoverTargetSlot = hitSlot;
                if (_hoverTargetSlot != null) AnimateDoubleSmooth(_hoverTargetSlot.DropOutline, OpacityProperty, 1.0, 100, null);
            }
        }

        private void OnWindowMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragCandidate == null) return;

            var srcTile = _dragCandidate;
            bool wasDragging = _isDragging;
            var dstSlot = _hoverTargetSlot;

            // Capture the displaced tile's exact screen coordinates BEFORE modifying layout (for smooth swap glide!)
            bool hasSwapOther = false;
            MediaPoint oldOtherCenter = new MediaPoint(0, 0);
            if (wasDragging && dstSlot != null && dstSlot.Tile != null && dstSlot.Tile != srcTile)
            {
                hasSwapOther = true;
                oldOtherCenter = dstSlot.Tile.Container.TranslatePoint(
                    new MediaPoint(dstSlot.Tile.Container.ActualWidth / 2.0, dstSlot.Tile.Container.ActualHeight / 2.0), this);
            }

            CancelDrag();
            _lastDropTime = DateTime.UtcNow;

            if (!wasDragging)
            {
                e.Handled = true;
                LaunchEntry(srcTile.Entry, false);
                return;
            }

            e.Handled = true;
            if (dstSlot != null)
            {
                string srcPath = srcTile.Entry.FullPath;
                string swappedOtherPath;
                if (_controller.MoveOrSwapSlot(srcTile.Group, srcTile.SlotIndex, dstSlot.Group, dstSlot.SlotIndex, out swappedOtherPath))
                {
                    RenderBento();
                    UpdateLayout();

                    // Dropped icon settles gently in-place (NO weird flying-across-screen animation!)
                    var placedTile = FindTileByPath(srcPath);
                    if (placedTile != null)
                    {
                        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
                        placedTile.IconScale.ScaleX = 1.07;
                        placedTile.IconScale.ScaleY = 1.07;
                        AnimateDoubleSmooth(placedTile.IconScale, ScaleTransform.ScaleXProperty, 1.0, 130, easeOut);
                        AnimateDoubleSmooth(placedTile.IconScale, ScaleTransform.ScaleYProperty, 1.0, 130, easeOut);
                    }

                    // Swapped partner glides smoothly from its old slot to the newly vacated slot via isolated SwapSlide transform!
                    if (hasSwapOther && !string.IsNullOrEmpty(swappedOtherPath))
                    {
                        var movedOther = FindTileByPath(swappedOtherPath);
                        if (movedOther != null && movedOther.Container.ActualWidth > 0)
                        {
                            MediaPoint newOtherCenter = movedOther.Container.TranslatePoint(
                                new MediaPoint(movedOther.Container.ActualWidth / 2.0, movedOther.Container.ActualHeight / 2.0), this);
                            double dx = oldOtherCenter.X - newOtherCenter.X;
                            double dy = oldOtherCenter.Y - newOtherCenter.Y;
                            if (Math.Abs(dx) > 1.0 || Math.Abs(dy) > 1.0)
                            {
                                var quintOut = new QuinticEase { EasingMode = EasingMode.EaseOut };
                                movedOther.SwapSlide.X = dx;
                                movedOther.SwapSlide.Y = dy;
                                AnimateDoubleSmooth(movedOther.SwapSlide, TranslateTransform.XProperty, 0.0, 230, quintOut);
                                AnimateDoubleSmooth(movedOther.SwapSlide, TranslateTransform.YProperty, 0.0, 230, quintOut);
                            }
                        }
                    }
                }
            }
        }

        private TileVisual FindTileByPath(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return null;
            foreach (var iv in _islandVisuals)
            {
                foreach (var tv in iv.Tiles)
                {
                    if (string.Equals(tv.Entry.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                        return tv;
                }
            }
            return null;
        }

        private void CancelDrag()
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (_dragCandidate != null)
            {
                AnimateDoubleSmooth(_dragCandidate.Container, OpacityProperty, 1.0, 110, null);
                AnimateDoubleSmooth(_dragCandidate.IconScale, ScaleTransform.ScaleXProperty, 1.0, 110, null);
                AnimateDoubleSmooth(_dragCandidate.IconScale, ScaleTransform.ScaleYProperty, 1.0, 110, null);
                AnimateDoubleSmooth(_dragCandidate.IconLift, TranslateTransform.YProperty, 0.0, 110, null);
            }
            foreach (var iv in _islandVisuals)
            {
                foreach (var sv in iv.Slots)
                {
                    if (sv.SlotGuideBorder.Opacity > 0.01)
                        AnimateDoubleSmooth(sv.SlotGuideBorder, OpacityProperty, 0.0, 110, null);
                }
            }
            if (_hoverTargetIsland != null)
            {
                _hoverTargetIsland.CardBorder.BorderBrush = new SolidColorBrush(_hoverTargetIsland.NormalBorderColor);
                _hoverTargetIsland.CardBorder.BorderThickness = new Thickness(1.2);
            }
            if (_hoverTargetSlot != null)
            {
                AnimateDoubleSmooth(_hoverTargetSlot.DropOutline, OpacityProperty, 0.0, 100, null);
            }
            _dragCanvas.Children.Clear();
            _dragGhost = null;
            _dragCandidate = null;
            _hoverTargetIsland = null;
            _hoverTargetSlot = null;
            _isDragging = false;
        }

        private void LaunchEntry(DesktopEntry entry, bool asAdmin)
        {
            if (entry == null) return;
            CloseAnimated();
            if (entry.IsVirtualSystem)
            {
                DockWin32.SafeLaunch(entry.FullPath, false);
                return;
            }
            DockWin32.SafeLaunch(entry.FullPath, asAdmin && !entry.IsDirectory);
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (_dialogOverlay.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) { CloseGroupDialog(); e.Handled = true; }
                else if (e.Key == Key.Enter) { ConfirmGroupDialog(); e.Handled = true; }
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (_isDragging) { CancelDrag(); e.Handled = true; return; }
                if (_scalePopover.Visibility == Visibility.Visible) { HideScalePopover(); e.Handled = true; return; }
                if (!string.IsNullOrEmpty(_searchBox.Text)) _searchBox.Text = "";
                else CloseAnimated();
                e.Handled = true;
            }
            else if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.OemPlus || e.Key == Key.Add)
                {
                    ApplyLaunchpadScale(_config.LaunchpadScalePercent + 5, false);
                    e.Handled = true;
                }
                else if (e.Key == Key.OemMinus || e.Key == Key.Subtract)
                {
                    ApplyLaunchpadScale(_config.LaunchpadScalePercent - 5, false);
                    e.Handled = true;
                }
                else if (e.Key == Key.D0 || e.Key == Key.NumPad0)
                {
                    ApplyLaunchpadScale(100, true);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Enter)
            {
                // Launch first visible item across Bento islands
                foreach (var iv in _islandVisuals)
                {
                    if (iv.Tiles.Count > 0)
                    {
                        bool admin = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift);
                        LaunchEntry(iv.Tiles[0].Entry, admin);
                        break;
                    }
                }
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                _controller.RequestRefreshFromWindow();
                e.Handled = true;
            }
        }

        private static void AnimateDoubleSmooth<T>(T targetObj, DependencyProperty dp, double to, int durationMs, IEasingFunction easing)
            where T : DependencyObject, IAnimatable
        {
            double from = (double)targetObj.GetValue(dp);
            targetObj.SetValue(dp, to);
            var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            };
            targetObj.BeginAnimation(dp, anim);
        }

        private static MediaColor ParseHexColor(string hex, MediaColor fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(hex))
                {
                    object c = System.Windows.Media.ColorConverter.ConvertFromString(hex);
                    if (c is MediaColor) return (MediaColor)c;
                }
            }
            catch { }
            return fallback;
        }

        private static double GetMonitorDpiScale(Forms.Screen screen)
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
    }

    static class BackdropHelper
    {
        public static BitmapSource CaptureScreenPair(Rectangle bounds, out BitmapSource rawScreen)
        {
            rawScreen = null;
            const int smallW = 240;
            int smallH = Math.Max(90, (int)Math.Round(smallW * (bounds.Height / (double)Math.Max(1, bounds.Width))));
            // Capture fade-in raw backdrop at 1/2 dimensions (4 MB instead of 16 MB on 2560x1600 -> 75% less LOH pressure!)
            int rawW = Math.Max(smallW, (bounds.Width + 1) / 2);
            int rawH = Math.Max(smallH, (bounds.Height + 1) / 2);

            IntPtr hdcScreen = IntPtr.Zero;
            IntPtr hdcRaw = IntPtr.Zero, hBmpRaw = IntPtr.Zero, hOldRaw = IntPtr.Zero;
            IntPtr hdcSmall = IntPtr.Zero, hBmpSmall = IntPtr.Zero, hOldSmall = IntPtr.Zero;

            try
            {
                hdcScreen = NativeMethods.GetDC(IntPtr.Zero);

                hdcRaw = NativeMethods.CreateCompatibleDC(hdcScreen);
                hBmpRaw = NativeMethods.CreateCompatibleBitmap(hdcScreen, rawW, rawH);
                hOldRaw = NativeMethods.SelectObject(hdcRaw, hBmpRaw);
                NativeMethods.SetStretchBltMode(hdcRaw, 4);
                NativeMethods.SetBrushOrgEx(hdcRaw, 0, 0, IntPtr.Zero);
                NativeMethods.StretchBlt(hdcRaw, 0, 0, rawW, rawH, hdcScreen, bounds.Left, bounds.Top, bounds.Width, bounds.Height, NativeMethods.SRCCOPY);
                rawScreen = Imaging.CreateBitmapSourceFromHBitmap(hBmpRaw, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                rawScreen.Freeze();

                hdcSmall = NativeMethods.CreateCompatibleDC(hdcScreen);
                hBmpSmall = NativeMethods.CreateCompatibleBitmap(hdcScreen, smallW, smallH);
                hOldSmall = NativeMethods.SelectObject(hdcSmall, hBmpSmall);
                NativeMethods.SetStretchBltMode(hdcSmall, 4);
                NativeMethods.SetBrushOrgEx(hdcSmall, 0, 0, IntPtr.Zero);
                NativeMethods.StretchBlt(hdcSmall, 0, 0, smallW, smallH, hdcRaw, 0, 0, rawW, rawH, NativeMethods.SRCCOPY);

                using (var bmp = System.Drawing.Image.FromHbitmap(hBmpSmall))
                {
                    byte[] pixels = new byte[smallW * smallH * 4];
                    var bd = bmp.LockBits(new Rectangle(0, 0, smallW, smallH), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try { Marshal.Copy(bd.Scan0, pixels, 0, pixels.Length); }
                    finally { bmp.UnlockBits(bd); }

                    FastBoxBlur(pixels, smallW, smallH, 7);
                    FastBoxBlur(pixels, smallW, smallH, 7);
                    FastBoxBlur(pixels, smallW, smallH, 5);
                    for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

                    var bs = BitmapSource.Create(smallW, smallH, 96, 96, PixelFormats.Bgra32, null, pixels, smallW * 4);
                    bs.Freeze();
                    return bs;
                }
            }
            catch { return null; }
            finally
            {
                if (hdcSmall != IntPtr.Zero && hOldSmall != IntPtr.Zero) NativeMethods.SelectObject(hdcSmall, hOldSmall);
                if (hBmpSmall != IntPtr.Zero) NativeMethods.DeleteObject(hBmpSmall);
                if (hdcSmall != IntPtr.Zero) NativeMethods.DeleteDC(hdcSmall);
                if (hdcRaw != IntPtr.Zero && hOldRaw != IntPtr.Zero) NativeMethods.SelectObject(hdcRaw, hOldRaw);
                if (hBmpRaw != IntPtr.Zero) NativeMethods.DeleteObject(hBmpRaw);
                if (hdcRaw != IntPtr.Zero) NativeMethods.DeleteDC(hdcRaw);
                if (hdcScreen != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, hdcScreen);
            }
        }

        private static void FastBoxBlur(byte[] src, int w, int h, int radius)
        {
            int len = w * h * 4;
            byte[] tmp = new byte[len];
            int div = radius * 2 + 1;

            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                int sumB = 0, sumG = 0, sumR = 0;
                for (int i = -radius; i <= radius; i++)
                {
                    int x = Math.Max(0, Math.Min(w - 1, i));
                    int idx = row + x * 4;
                    sumB += src[idx]; sumG += src[idx + 1]; sumR += src[idx + 2];
                }
                for (int x = 0; x < w; x++)
                {
                    int dstIdx = row + x * 4;
                    tmp[dstIdx] = (byte)(sumB / div);
                    tmp[dstIdx + 1] = (byte)(sumG / div);
                    tmp[dstIdx + 2] = (byte)(sumR / div);
                    tmp[dstIdx + 3] = 255;

                    int xOut = Math.Max(0, x - radius);
                    int xIn = Math.Min(w - 1, x + radius + 1);
                    int outIdx = row + xOut * 4;
                    int inIdx = row + xIn * 4;
                    sumB += src[inIdx] - src[outIdx];
                    sumG += src[inIdx + 1] - src[outIdx + 1];
                    sumR += src[inIdx + 2] - src[outIdx + 2];
                }
            }

            for (int x = 0; x < w; x++)
            {
                int sumB = 0, sumG = 0, sumR = 0;
                for (int i = -radius; i <= radius; i++)
                {
                    int y = Math.Max(0, Math.Min(h - 1, i));
                    int idx = (y * w + x) * 4;
                    sumB += tmp[idx]; sumG += tmp[idx + 1]; sumR += tmp[idx + 2];
                }
                for (int y = 0; y < h; y++)
                {
                    int dstIdx = (y * w + x) * 4;
                    src[dstIdx] = (byte)(sumB / div);
                    src[dstIdx + 1] = (byte)(sumG / div);
                    src[dstIdx + 2] = (byte)(sumR / div);
                    src[dstIdx + 3] = 255;

                    int yOut = Math.Max(0, y - radius);
                    int yIn = Math.Min(h - 1, y + radius + 1);
                    int outIdx = (yOut * w + x) * 4;
                    int inIdx = (yIn * w + x) * 4;
                    sumB += tmp[inIdx] - tmp[outIdx];
                    sumG += tmp[inIdx + 1] - tmp[outIdx + 1];
                    sumR += tmp[inIdx + 2] - tmp[outIdx + 2];
                }
            }
        }
    }

    static class IconHelper
    {
        private const uint SHGFI_PIDL = 0x00000008;
        private const uint SHGFI_SYSICONINDEX = 0x00004000;
        private const int SHIL_EXTRALARGE = 0x2;
        private const int SHIL_JUMBO = 0x4;
        private const int ILD_TRANSPARENT = 0x00000001;
        private static Guid IID_IImageList = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");

        [ComImport]
        [Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IImageList
        {
            int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
            int ReplaceIcon(int i, IntPtr hicon, ref int pi);
            int SetOverlayImage(int iImage, int iOverlay);
            int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
            int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
            int Draw(IntPtr pimldp);
            int Remove(int i);
            int GetIcon(int i, int flags, out IntPtr picon);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(IntPtr pidl, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

        [DllImport("shell32.dll")]
        private static extern void ILFree(IntPtr pidl);

        [DllImport("shell32.dll", EntryPoint = "#727")]
        private static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

        public static BitmapSource ExtractWpfIcon(string path, int targetSize)
        {
            try
            {
                SHFILEINFO shfi = new SHFILEINFO();
                IntPtr res = IntPtr.Zero;

                if (path != null && path.StartsWith("shell:::", StringComparison.OrdinalIgnoreCase))
                {
                    IntPtr pidl;
                    uint sfgao;
                    if (SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out sfgao) == 0 && pidl != IntPtr.Zero)
                    {
                        try { res = SHGetFileInfo(pidl, 0, ref shfi, (uint)Marshal.SizeOf(shfi), SHGFI_PIDL | SHGFI_SYSICONINDEX); }
                        finally { ILFree(pidl); }
                    }
                }
                else
                {
                    res = SHGetFileInfo(path, 0, ref shfi, (uint)Marshal.SizeOf(shfi), SHGFI_SYSICONINDEX);
                }

                if (res != IntPtr.Zero)
                {
                    using (Bitmap jumbo = GetFromImageList(SHIL_JUMBO, shfi.iIcon))
                    {
                        if (jumbo != null && IsTrueLargeIcon(jumbo))
                            return ConvertBitmapToFrozenSource(jumbo, targetSize);
                    }
                    using (Bitmap xl = GetFromImageList(SHIL_EXTRALARGE, shfi.iIcon))
                    {
                        if (xl != null) return ConvertBitmapToFrozenSource(xl, xl.Width);
                    }
                }
            }
            catch { }

            try
            {
                using (var ic = Icon.ExtractAssociatedIcon(path))
                {
                    if (ic != null) using (var bmp = ic.ToBitmap()) return ConvertBitmapToFrozenSource(bmp, bmp.Width);
                }
            }
            catch { }

            using (var fb = SystemIcons.Application.ToBitmap())
                return ConvertBitmapToFrozenSource(fb, fb.Width);
        }

        private static Bitmap GetFromImageList(int shil, int iconIndex)
        {
            IImageList iml;
            if (SHGetImageList(shil, ref IID_IImageList, out iml) == 0 && iml != null)
            {
                IntPtr hIcon;
                if (iml.GetIcon(iconIndex, ILD_TRANSPARENT, out hIcon) == 0 && hIcon != IntPtr.Zero)
                {
                    try { using (var ic = Icon.FromHandle(hIcon)) return ic.ToBitmap(); }
                    finally { NativeMethods.DestroyIcon(hIcon); }
                }
            }
            return null;
        }

        private static bool IsTrueLargeIcon(Bitmap bmp)
        {
            if (bmp.Width < 128 || bmp.Height < 128) return true;
            BitmapData data = null;
            try
            {
                data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                int stride = data.Stride;
                int hits = 0;
                for (int y = 96; y < bmp.Height - 16; y += 24)
                {
                    for (int x = 96; x < bmp.Width - 16; x += 24)
                    {
                        if (Marshal.ReadByte(data.Scan0, y * stride + x * 4 + 3) > 20)
                        {
                            hits++;
                            if (hits >= 2) return true;
                        }
                    }
                }
            }
            catch { return false; }
            finally { if (data != null) bmp.UnlockBits(data); }
            return false;
        }

        private static BitmapSource ConvertBitmapToFrozenSource(Bitmap src, int size)
        {
            Bitmap working = src;
            bool disposeWorking = false;
            if (src.Width != size || src.Height != size)
            {
                working = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                disposeWorking = true;
                using (var g = Graphics.FromImage(working))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.Clear(System.Drawing.Color.Transparent);
                    g.DrawImage(src, new Rectangle(0, 0, size, size));
                }
            }

            try
            {
                var bd = working.LockBits(new Rectangle(0, 0, working.Width, working.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    var bs = BitmapSource.Create(working.Width, working.Height, 96, 96, PixelFormats.Bgra32, null, bd.Scan0, bd.Stride * working.Height, bd.Stride);
                    bs.Freeze();
                    return bs;
                }
                finally { working.UnlockBits(bd); }
            }
            finally { if (disposeWorking) working.Dispose(); }
        }
    }

    static class NativeMethods
    {
        public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        public const int WM_HOTKEY = 0x0312;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;
        public const uint MOD_NOREPEAT = 0x4000;
        public const uint SRCCOPY = 0x00CC0020;

        public static readonly uint WM_TOGGLE_GLASSBOX = RegisterWindowMessage("WM_TOGGLE_DESKTOP_GLASS_BOX_V2");

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern uint SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
        [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string lpString);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] public static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr pt);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, uint rop);
        [DllImport("gdi32.dll")] public static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr hObject);
        public const int WM_POWERBROADCAST = 0x0218;
        public const int WM_DISPLAYCHANGE = 0x007E;
        public const int WM_DWMCOMPOSITIONCHANGED = 0x031E;
        public const int PBT_APMSUSPEND = 0x0004;
        public const int PBT_APMRESUMESUSPEND = 0x0007;
        public const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        public const int PBT_POWERSETTINGCHANGE = 0x8013;
        public static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");

        [StructLayout(LayoutKind.Sequential)]
        public struct POWERBROADCAST_SETTING
        {
            public Guid PowerSetting;
            public uint DataLength;
            public byte Data;
        }

        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr RegisterSuspendResumeNotification(IntPtr hRecipient, uint Flags);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool UnregisterSuspendResumeNotification(IntPtr Handle);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid PowerSettingGuid, uint Flags);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool UnregisterPowerSettingNotification(IntPtr Handle);

        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern int GetDeviceCaps(IntPtr hdc, int nIndex);
        [DllImport("kernel32.dll")] public static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

        public static int GetPrimaryDisplayRefreshRate()
        {
            try
            {
                IntPtr hdc = GetDC(IntPtr.Zero);
                if (hdc != IntPtr.Zero)
                {
                    try
                    {
                        int hz = GetDeviceCaps(hdc, 116); // VREFRESH
                        if (hz >= 60 && hz <= 360) return Math.Max(120, Math.Min(240, hz));
                    }
                    finally { ReleaseDC(IntPtr.Zero, hdc); }
                }
            }
            catch { }
            return 120;
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        public static bool AreNativeDesktopIconsHidden()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("HideIcons");
                        if (v is int) return ((int)v) == 1;
                    }
                }
            }
            catch { }
            return true;
        }

        public static void ForceForegroundWindow(IntPtr hWnd)
        {
            ShowWindow(hWnd, 5);
            IntPtr fg = GetForegroundWindow();
            uint dummy;
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out dummy) : 0;
            uint curThread = GetCurrentThreadId();
            if (fgThread != 0 && fgThread != curThread)
            {
                AttachThreadInput(curThread, fgThread, true);
                BringWindowToTop(hWnd);
                SetForegroundWindow(hWnd);
                AttachThreadInput(curThread, fgThread, false);
            }
            else
            {
                BringWindowToTop(hWnd);
                SetForegroundWindow(hWnd);
            }
        }

        public static void ToggleNativeDesktopIcons()
        {
            IntPtr defView = IntPtr.Zero;
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero) defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero)
            {
                EnumWindows((h, l) =>
                {
                    IntPtr p = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (p != IntPtr.Zero) { defView = p; return false; }
                    return true;
                }, IntPtr.Zero);
            }
            if (defView != IntPtr.Zero) SendMessage(defView, 0x0111, (IntPtr)0x7402, IntPtr.Zero);
        }
    }
}
