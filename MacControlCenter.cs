using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;

namespace DesktopGlassBox
{
    static class ControlCenterSystemHelper
    {
        private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        private const int INTERNET_OPTION_REFRESH = 37;

        private static readonly Guid ModeEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private static readonly Guid ModeBalanced = Guid.Empty;
        private static readonly Guid ModePerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");
        private static readonly Guid GuidVideoSubgroup = new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
        private static readonly Guid GuidVideoBrightness = new Guid("aded5e82-b909-4619-9949-f5d71dac0bcb");

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAY_BRIGHTNESS { public byte Policy; public byte AC; public byte DC; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, uint inSz, out DISPLAY_BRIGHTNESS outBuf, uint outSz, out uint ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(IntPtr h, uint code, ref DISPLAY_BRIGHTNESS inBuf, uint inSz, IntPtr outBuf, uint outSz, out uint ret, IntPtr ov);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);
        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr key, out IntPtr activeGuid);
        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr key, ref Guid scheme, ref Guid sub, ref Guid setting, out uint val);
        [DllImport("powrprof.dll")]
        private static extern uint PowerReadDCValueIndex(IntPtr key, ref Guid scheme, ref Guid sub, ref Guid setting, out uint val);
        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(IntPtr key, ref Guid scheme, ref Guid sub, ref Guid setting, uint val);
        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteDCValueIndex(IntPtr key, ref Guid scheme, ref Guid sub, ref Guid setting, uint val);
        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr key, ref Guid scheme);

        [StructLayout(LayoutKind.Sequential)]
        private struct RAMP
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Red;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Green;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Blue;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_FIND_RADIO_PARAMS { public uint dwSize; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public uint dwSize;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_INFO
        {
            public uint dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] stLastSeen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
        }

        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS pbtfrp, out IntPtr phRadio);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern bool BluetoothFindRadioClose(IntPtr hFind);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern bool GetDeviceGammaRamp(IntPtr hDC, ref RAMP lpRamp);

        [DllImport("gdi32.dll")]
        private static extern bool SetDeviceGammaRamp(IntPtr hDC, ref RAMP lpRamp);

        private static bool _warmNightModeOn = false;
        private static bool _hasSavedGamma = false;
        private static RAMP _savedGamma;

        public static bool IsWarmNightModeOn { get { return _warmNightModeOn; } }

        public static bool ToggleWarmNightMode()
        {
            IntPtr hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero) return _warmNightModeOn;
            try
            {
                if (!_warmNightModeOn)
                {
                    if (!_hasSavedGamma)
                    {
                        _savedGamma = new RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                        if (GetDeviceGammaRamp(hdc, ref _savedGamma)) _hasSavedGamma = true;
                    }
                    var warm = new RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                    for (int i = 0; i < 256; i++)
                    {
                        int v = i * 256;
                        warm.Red[i] = (ushort)Math.Min(65535, v);
                        warm.Green[i] = (ushort)Math.Min(65535, (int)(v * 0.88));
                        warm.Blue[i] = (ushort)Math.Min(65535, (int)(v * 0.68));
                    }
                    if (SetDeviceGammaRamp(hdc, ref warm)) _warmNightModeOn = true;
                }
                else
                {
                    RestoreGammaIfNeeded();
                }
            }
            catch { }
            finally { ReleaseDC(IntPtr.Zero, hdc); }
            return _warmNightModeOn;
        }

        public static void RestoreGammaIfNeeded()
        {
            if (!_warmNightModeOn) return;
            IntPtr hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero) return;
            try
            {
                if (_hasSavedGamma)
                {
                    SetDeviceGammaRamp(hdc, ref _savedGamma);
                }
                else
                {
                    var std = new RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                    for (int i = 0; i < 256; i++)
                    {
                        ushort v = (ushort)(i * 256);
                        std.Red[i] = v; std.Green[i] = v; std.Blue[i] = v;
                    }
                    SetDeviceGammaRamp(hdc, ref std);
                }
                _warmNightModeOn = false;
            }
            catch { }
            finally { ReleaseDC(IntPtr.Zero, hdc); }
        }

        public static bool ReadSystemProxy(out string serverSummary)
        {
            serverSummary = "已关闭";
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false))
                {
                    if (key == null) return false;
                    object en = key.GetValue("ProxyEnable");
                    bool enabled = en is int && ((int)en) != 0;
                    string srv = key.GetValue("ProxyServer") as string;
                    if (enabled)
                    {
                        if (!string.IsNullOrWhiteSpace(srv))
                        {
                            int colon = srv.LastIndexOf(':');
                            serverSummary = colon > 0 ? ("已开 " + srv.Substring(colon)) : "已开启";
                        }
                        else serverSummary = "已开启";
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool ToggleSystemProxy(out string serverSummary)
        {
            serverSummary = "已关闭";
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true))
                {
                    if (key == null) return false;
                    object en = key.GetValue("ProxyEnable");
                    bool cur = en is int && ((int)en) != 0;
                    key.SetValue("ProxyEnable", cur ? 0 : 1, RegistryValueKind.DWord);
                    InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                    InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
                }
            }
            catch { }
            return ReadSystemProxy(out serverSummary);
        }

        public static bool QueryBluetoothState(out string subtitle)
        {
            subtitle = "已关闭";
            try
            {
                var p = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_FIND_RADIO_PARAMS)) };
                IntPtr radio;
                IntPtr hFind = BluetoothFindFirstRadio(ref p, out radio);
                if (hFind == IntPtr.Zero) return false;
                try
                {
                    string firstConnected = null;
                    int connCount = 0;
                    try
                    {
                        var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
                        {
                            dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_SEARCH_PARAMS)),
                            fReturnAuthenticated = true,
                            fReturnRemembered = true,
                            fReturnConnected = true,
                            fReturnUnknown = false,
                            fIssueInquiry = false,
                            cTimeoutMultiplier = 0,
                            hRadio = radio
                        };
                        var info = new BLUETOOTH_DEVICE_INFO
                        {
                            dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO)),
                            stLastSeen = new byte[16],
                            stLastUsed = new byte[16]
                        };
                        IntPtr devFind = BluetoothFindFirstDevice(ref sp, ref info);
                        if (devFind != IntPtr.Zero)
                        {
                            try
                            {
                                do
                                {
                                    if (info.fConnected && !string.IsNullOrWhiteSpace(info.szName))
                                    {
                                        connCount++;
                                        if (firstConnected == null) firstConnected = info.szName.Trim();
                                    }
                                } while (BluetoothFindNextDevice(devFind, ref info));
                            }
                            finally { BluetoothFindDeviceClose(devFind); }
                        }
                    }
                    catch { }

                    if (firstConnected != null)
                        subtitle = connCount > 1 ? (firstConnected + " +" + (connCount - 1)) : firstConnected;
                    else
                        subtitle = "已开启";
                    return true;
                }
                finally
                {
                    if (radio != IntPtr.Zero) CloseHandle(radio);
                    BluetoothFindRadioClose(hFind);
                }
            }
            catch { return false; }
        }

        public static string ReadPowerModeName(out int modeIndex)
        {
            modeIndex = 1;
            try
            {
                Guid cur;
                PowerGetEffectiveOverlayScheme(out cur);
                if (cur == ModeEfficiency) { modeIndex = 0; return "最佳能效"; }
                if (cur == ModePerformance) { modeIndex = 2; return "最佳性能"; }
            }
            catch { }
            return "平衡模式";
        }

        public static string CyclePowerMode(out int nextIndex)
        {
            int cur;
            ReadPowerModeName(out cur);
            nextIndex = (cur + 1) % 3;
            Guid target = nextIndex == 0 ? ModeEfficiency : (nextIndex == 2 ? ModePerformance : ModeBalanced);
            try { PowerSetActiveOverlayScheme(target); } catch { }
            return nextIndex == 0 ? "最佳能效" : (nextIndex == 2 ? "最佳性能" : "平衡模式");
        }

        // Zero-WMI native Win32 brightness reader (\\.\LCD IOCTL -> powrprof.dll fallback; eliminates heavy System.Management.dll!)
        public static bool TryReadWmiBrightness(out int level)
        {
            level = 60;
            bool onAc = true;
            try { onAc = Forms.SystemInformation.PowerStatus.PowerLineStatus != Forms.PowerLineStatus.Offline; } catch { }

            try
            {
                IntPtr h = CreateFile(@"\\.\LCD", 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h != IntPtr.Zero && h != new IntPtr(-1))
                {
                    try
                    {
                        DISPLAY_BRIGHTNESS db;
                        uint ret;
                        if (DeviceIoControl(h, 0x230498, IntPtr.Zero, 0, out db, 3, out ret, IntPtr.Zero))
                        {
                            level = Math.Max(0, Math.Min(100, (int)(onAc ? db.AC : db.DC)));
                            return true;
                        }
                    }
                    finally { CloseHandle(h); }
                }
            }
            catch { }

            try
            {
                IntPtr pGuid;
                if (PowerGetActiveScheme(IntPtr.Zero, out pGuid) == 0 && pGuid != IntPtr.Zero)
                {
                    Guid scheme = (Guid)Marshal.PtrToStructure(pGuid, typeof(Guid));
                    LocalFree(pGuid);
                    Guid sub = GuidVideoSubgroup;
                    Guid set = GuidVideoBrightness;
                    uint val;
                    uint rc = onAc
                        ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out val)
                        : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out val);
                    if (rc == 0)
                    {
                        level = Math.Max(0, Math.Min(100, (int)val));
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static int _brightWriteSeq = 0;

        // Zero-WMI native Win32 brightness writer (powrprof.dll syncs Windows brightness slider + hardware backlight!)
        public static void SetWmiBrightnessAsync(int percent)
        {
            byte val = (byte)Math.Max(0, Math.Min(100, percent));
            int seq = Interlocked.Increment(ref _brightWriteSeq);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (seq != Volatile.Read(ref _brightWriteSeq)) return;
                bool written = false;
                try
                {
                    IntPtr pGuid;
                    if (PowerGetActiveScheme(IntPtr.Zero, out pGuid) == 0 && pGuid != IntPtr.Zero)
                    {
                        Guid scheme = (Guid)Marshal.PtrToStructure(pGuid, typeof(Guid));
                        LocalFree(pGuid);
                        Guid sub = GuidVideoSubgroup;
                        Guid set = GuidVideoBrightness;
                        uint r1 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, val);
                        uint r2 = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, val);
                        uint r3 = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                        written = (r1 == 0 || r2 == 0) && r3 == 0;
                    }
                }
                catch { }

                if (!written)
                {
                    try
                    {
                        IntPtr h = CreateFile(@"\\.\LCD", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                        if (h != IntPtr.Zero && h != new IntPtr(-1))
                        {
                            try
                            {
                                var db = new DISPLAY_BRIGHTNESS { Policy = 3, AC = val, DC = val };
                                uint ret;
                                DeviceIoControl(h, 0x23049C, ref db, 3, IntPtr.Zero, 0, out ret, IntPtr.Zero);
                            }
                            finally { CloseHandle(h); }
                        }
                    }
                    catch { }
                }
            });
        }

        public static string GetLocalIpv4()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                        ni.NetworkInterfaceType != NetworkInterfaceType.Ethernet) continue;
                    string desc = (ni.Description ?? "").ToLowerInvariant();
                    if (desc.Contains("virtual") || desc.Contains("wintun") || desc.Contains("tap") || desc.Contains("vmware")) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                            return ua.Address.ToString();
                    }
                }
            }
            catch { }
            return "";
        }

        public static void ReadTotalNetBytes(out long rxBytes, out long txBytes)
        {
            rxBytes = 0; txBytes = 0;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var stats = ni.GetIPv4Statistics();
                    rxBytes += stats.BytesReceived;
                    txBytes += stats.BytesSent;
                }
            }
            catch { }
        }

        public static void TriggerWinShiftS()
        {
            try
            {
                DockWin32.keybd_event(DockWin32.VK_LWIN, 0, 0, UIntPtr.Zero);
                DockWin32.keybd_event(TopBarNative.VK_SHIFT, 0, 0, UIntPtr.Zero);
                DockWin32.keybd_event(TopBarNative.VK_S, 0, 0, UIntPtr.Zero);
                DockWin32.keybd_event(TopBarNative.VK_S, 0, DockWin32.KEYEVENTF_KEYUP, UIntPtr.Zero);
                DockWin32.keybd_event(TopBarNative.VK_SHIFT, 0, DockWin32.KEYEVENTF_KEYUP, UIntPtr.Zero);
                DockWin32.keybd_event(DockWin32.VK_LWIN, 0, DockWin32.KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
            catch { }
        }
    }

    // Full-featured macOS-style Control Center anchored right beneath the top bar Wi-Fi icon!
    // Replicates Win11 Quick Settings (Wi-Fi list, Bluetooth, Night Warmth, Power Mode, Project, Hotspot, Brightness, Volume)
    // + clever extras (System Proxy 1-click toggle, Live Net Speed, Click-to-copy IP, Quick Snip)
    // + tiny corner reminder link for Native Win+A!
    sealed class TopBarControlCenterFlyout : TopBarAnimatedFlyout
    {
        private static readonly Brush TileIdleBg = FreezeBrush(MediaColor.FromArgb(26, 255, 255, 255));
        private static readonly Brush TileHoverBg = FreezeBrush(MediaColor.FromArgb(46, 255, 255, 255));
        private static readonly Brush TileActiveBg = FreezeBrush(MediaColor.FromArgb(115, 56, 165, 255));
        private static readonly Brush TileActiveRim = FreezeBrush(MediaColor.FromArgb(165, 130, 215, 255));
        private static readonly Brush TileWarmBg = FreezeBrush(MediaColor.FromArgb(115, 245, 158, 11));
        private static readonly Brush TileWarmRim = FreezeBrush(MediaColor.FromArgb(165, 253, 224, 118));
        private static readonly Brush TileGreenBg = FreezeBrush(MediaColor.FromArgb(105, 34, 197, 94));
        private static readonly Brush TileGreenRim = FreezeBrush(MediaColor.FromArgb(165, 134, 239, 172));
        private static readonly Brush SubTextBrush = FreezeBrush(MediaColor.FromArgb(182, 206, 220, 242));
        private static readonly Brush DimTextBrush = FreezeBrush(MediaColor.FromArgb(135, 190, 206, 232));
        private static readonly Brush DividerBrush = FreezeBrush(MediaColor.FromArgb(28, 255, 255, 255));

        private readonly SystemAudioHelper _audio;
        private readonly Action _onSystemChanged;
        private readonly Action _onOpenNativeWinA;

        private readonly Border _wifiCard;
        private readonly TextBlock _wifiSub;
        private readonly TextBlock _wifiChevron;
        private readonly Border _wifiDrawer;
        private readonly StackPanel _wifiListPanel;
        private readonly Border _btCard;
        private readonly TextBlock _btSub;

        private readonly Border _proxyTile;
        private readonly TextBlock _proxySub;
        private readonly Border _warmTile;
        private readonly TextBlock _warmSub;
        private readonly Border _powerTile;
        private readonly TextBlock _powerSub;

        private readonly StackPanel _brightSection;
        private readonly Slider _brightSlider;
        private readonly TextBlock _brightPct;
        private readonly Slider _volSlider;
        private readonly TextBlock _volPct;
        private readonly TextBlock _volIcon;

        private readonly TextBlock _netSpeedText;
        private readonly TextBlock _ipCopyText;
        private readonly TextBlock _batFooterText;
        private readonly DispatcherTimer _speedTimer;

        private bool _wifiDrawerExpanded = false;
        private bool _updatingUi = false;
        private string _currentIp = "";
        private long _lastRx = -1, _lastTx = -1;
        private DateTime _lastBrightWrite = DateTime.MinValue;

        public TopBarControlCenterFlyout(SystemAudioHelper audio, Action onSystemChanged, Action onOpenNativeWinA)
        {
            _audio = audio;
            _onSystemChanged = onSystemChanged;
            _onOpenNativeWinA = onOpenNativeWinA;

            var root = new StackPanel();

            // ===== 1. TOP ROW: Wi-Fi Big Card + Bluetooth Big Card =====
            var connGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            connGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            connGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
            connGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _wifiCard = CreateHeroCard("Wi-Fi", "检测中...", out _wifiSub, out _wifiChevron, true);
            _wifiCard.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                ToggleWifiDrawer();
            };
            _wifiCard.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { }
            };
            Grid.SetColumn(_wifiCard, 0);
            connGrid.Children.Add(_wifiCard);

            TextBlock btDummy;
            _btCard = CreateHeroCard("蓝牙", "检测中...", out _btSub, out btDummy, false);
            _btCard.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
            };
            Grid.SetColumn(_btCard, 2);
            connGrid.Children.Add(_btCard);
            root.Children.Add(connGrid);

            // Expandable inline Wi-Fi list drawer (hidden by default to keep panel sleek)
            _wifiDrawer = new Border
            {
                Visibility = Visibility.Collapsed,
                CornerRadius = new CornerRadius(10),
                Background = FreezeBrush(MediaColor.FromArgb(45, 0, 0, 0)),
                BorderBrush = DividerBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var drawerStack = new StackPanel();
            var drawerHeader = new Grid { Margin = new Thickness(2, 0, 2, 5) };
            drawerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            drawerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            drawerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            drawerHeader.Children.Add(new TextBlock
            {
                Text = "附近 Wi-Fi（点击连接或断开）",
                Foreground = SubTextBrush,
                FontFamily = UiFont,
                FontSize = 10.6,
                VerticalAlignment = VerticalAlignment.Center
            });
            var scanLink = new TextBlock
            {
                Text = "刷新",
                Foreground = FreezeBrush(MediaColor.FromRgb(130, 210, 255)),
                FontFamily = UiFont,
                FontSize = 10.6,
                Cursor = Cursors.Hand,
                Margin = new Thickness(8, 0, 8, 0)
            };
            scanLink.MouseLeftButtonUp += (s, e) => { e.Handled = true; RefreshWifiDrawerAsync(); };
            Grid.SetColumn(scanLink, 1);
            drawerHeader.Children.Add(scanLink);

            var moreWifi = new TextBlock
            {
                Text = "设置 ↗",
                Foreground = SubTextBrush,
                FontFamily = UiFont,
                FontSize = 10.6,
                Cursor = Cursors.Hand
            };
            moreWifi.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { }
            };
            Grid.SetColumn(moreWifi, 2);
            drawerHeader.Children.Add(moreWifi);
            drawerStack.Children.Add(drawerHeader);

            var wifiScroller = new ScrollViewer
            {
                MaxHeight = 148,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _wifiListPanel = new StackPanel();
            wifiScroller.Content = _wifiListPanel;
            drawerStack.Children.Add(wifiScroller);
            _wifiDrawer.Child = drawerStack;
            root.Children.Add(_wifiDrawer);

            // ===== 2. QUICK TILES 2x3 (Native parity + clever utilities) =====
            var tileGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            for (int c = 0; c < 3; c++)
            {
                if (c > 0) tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
                tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            tileGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            tileGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            tileGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _proxyTile = CreateQuickTile("系统代理", "检测中", out _proxySub, () =>
            {
                string sum;
                bool on = ControlCenterSystemHelper.ToggleSystemProxy(out sum);
                ApplyTileState(_proxyTile, on, TileGreenBg, TileGreenRim);
                _proxySub.Text = sum;
            });
            _proxyTile.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:network-proxy") { UseShellExecute = true }); } catch { }
            };
            Grid.SetRow(_proxyTile, 0); Grid.SetColumn(_proxyTile, 0);
            tileGrid.Children.Add(_proxyTile);

            _warmTile = CreateQuickTile("护眼暖光", "标准色温", out _warmSub, () =>
            {
                bool on = ControlCenterSystemHelper.ToggleWarmNightMode();
                ApplyTileState(_warmTile, on, TileWarmBg, TileWarmRim);
                _warmSub.Text = on ? "暖色护眼" : "标准色温";
            });
            _warmTile.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:nightlight") { UseShellExecute = true }); } catch { }
            };
            Grid.SetRow(_warmTile, 0); Grid.SetColumn(_warmTile, 2);
            tileGrid.Children.Add(_warmTile);

            _powerTile = CreateQuickTile("电源模式", "平衡模式", out _powerSub, () =>
            {
                int idx;
                string name = ControlCenterSystemHelper.CyclePowerMode(out idx);
                _powerSub.Text = name;
                ApplyTileState(_powerTile, idx != 1, idx == 0 ? TileGreenBg : TileWarmBg, idx == 0 ? TileGreenRim : TileWarmRim);
            });
            Grid.SetRow(_powerTile, 0); Grid.SetColumn(_powerTile, 4);
            tileGrid.Children.Add(_powerTile);

            TextBlock projSub;
            var projTile = CreateQuickTile("投屏显示", "多屏切换", out projSub, () =>
            {
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("DisplaySwitch.exe") { UseShellExecute = true }); } catch { }
            });
            Grid.SetRow(projTile, 2); Grid.SetColumn(projTile, 0);
            tileGrid.Children.Add(projTile);

            TextBlock hsSub;
            var hsTile = CreateQuickTile("移动热点", "共享网络", out hsSub, () =>
            {
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:network-mobilehotspot") { UseShellExecute = true }); } catch { }
            });
            Grid.SetRow(hsTile, 2); Grid.SetColumn(hsTile, 2);
            tileGrid.Children.Add(hsTile);

            TextBlock snipSub;
            var snipTile = CreateQuickTile("极速截图", "区域截屏", out snipSub, () =>
            {
                CollapseAnimated();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Thread.Sleep(150);
                    ControlCenterSystemHelper.TriggerWinShiftS();
                });
            });
            Grid.SetRow(snipTile, 2); Grid.SetColumn(snipTile, 4);
            tileGrid.Children.Add(snipTile);

            root.Children.Add(tileGrid);

            // ===== 3. DUAL SLIDERS: Brightness + Volume (Native Quick Settings Parity) =====
            var slidersCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = TileIdleBg,
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var slidersStack = new StackPanel();

            _brightSection = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
            var brGrid = new Grid();
            brGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            brGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            brGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

            brGrid.Children.Add(new TextBlock
            {
                Text = "☀",
                Foreground = FreezeBrush(MediaColor.FromRgb(253, 224, 118)),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            });
            _brightSlider = new Slider
            {
                Minimum = 0, Maximum = 100, Value = 60, IsMoveToPointEnabled = true, TickFrequency = 2,
                VerticalAlignment = VerticalAlignment.Center
            };
            _brightSlider.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int v = (int)Math.Round(_brightSlider.Value);
                _brightPct.Text = v + "%";
                if ((DateTime.UtcNow - _lastBrightWrite).TotalMilliseconds >= 35)
                {
                    _lastBrightWrite = DateTime.UtcNow;
                    ControlCenterSystemHelper.SetWmiBrightnessAsync(v);
                }
            };
            _brightSlider.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (!_updatingUi) ControlCenterSystemHelper.SetWmiBrightnessAsync((int)Math.Round(_brightSlider.Value));
            };
            Grid.SetColumn(_brightSlider, 1);
            brGrid.Children.Add(_brightSlider);

            _brightPct = new TextBlock
            {
                Text = "60%",
                Foreground = SubTextBrush,
                FontFamily = UiFont,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_brightPct, 2);
            brGrid.Children.Add(_brightPct);
            _brightSection.Children.Add(brGrid);
            slidersStack.Children.Add(_brightSection);

            var volGrid = new Grid();
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

            _volIcon = new TextBlock
            {
                Text = "🔊",
                Foreground = FreezeBrush(MediaColor.FromRgb(135, 212, 255)),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "点击一键静音"
            };
            _volIcon.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                _audio.ToggleMute();
                SyncAudio();
                if (_onSystemChanged != null) _onSystemChanged();
            };
            volGrid.Children.Add(_volIcon);

            _volSlider = new Slider
            {
                Minimum = 0, Maximum = 100, Value = 40, IsMoveToPointEnabled = true, TickFrequency = 2,
                VerticalAlignment = VerticalAlignment.Center
            };
            _volSlider.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int v = (int)Math.Round(_volSlider.Value);
                _audio.SetPercent(v);
                _volPct.Text = v + "%";
                _volIcon.Text = v == 0 ? "🔇" : "🔊";
                if (_onSystemChanged != null) _onSystemChanged();
            };
            Grid.SetColumn(_volSlider, 1);
            volGrid.Children.Add(_volSlider);

            _volPct = new TextBlock
            {
                Text = "40%",
                Foreground = SubTextBrush,
                FontFamily = UiFont,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_volPct, 2);
            volGrid.Children.Add(_volPct);
            slidersStack.Children.Add(volGrid);

            slidersCard.Child = slidersStack;
            root.Children.Add(slidersCard);

            // ===== 4. CLEVER STATUS STRIP: Live Speed + Click-to-copy Local IP =====
            var metaGrid = new Grid { Margin = new Thickness(2, 0, 2, 7) };
            metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _netSpeedText = new TextBlock
            {
                Text = "↓ 0 KB/s  ↑ 0 KB/s",
                Foreground = SubTextBrush,
                FontFamily = UiFont,
                FontSize = 10.6,
                VerticalAlignment = VerticalAlignment.Center
            };
            metaGrid.Children.Add(_netSpeedText);

            _ipCopyText = new TextBlock
            {
                Text = "",
                Foreground = FreezeBrush(MediaColor.FromRgb(145, 212, 255)),
                FontFamily = UiFont,
                FontSize = 10.6,
                Cursor = Cursors.Hand,
                ToolTip = "点击复制本机 IPv4 地址",
                VerticalAlignment = VerticalAlignment.Center
            };
            _ipCopyText.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (string.IsNullOrEmpty(_currentIp)) return;
                try
                {
                    Clipboard.SetText(_currentIp);
                    _ipCopyText.Text = "已复制 ✓";
                }
                catch { }
            };
            Grid.SetColumn(_ipCopyText, 1);
            metaGrid.Children.Add(_ipCopyText);
            root.Children.Add(metaGrid);

            root.Children.Add(new Border { Height = 1, Background = DividerBrush, Margin = new Thickness(0, 0, 0, 6) });

            // ===== 5. FOOTER: Battery Mini-Status + Tiny Corner Native Win+A Reminder =====
            var footer = new Grid { Margin = new Thickness(2, 0, 2, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _batFooterText = new TextBlock
            {
                Text = "⚡ 100%",
                Foreground = DimTextBrush,
                FontFamily = UiFont,
                FontSize = 10.2,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            _batFooterText.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:powersleep") { UseShellExecute = true }); } catch { }
            };
            footer.Children.Add(_batFooterText);

            var nativeHint = new TextBlock
            {
                Text = "原生栏 (Win+A) ↗",
                Foreground = DimTextBrush,
                FontFamily = UiFont,
                FontSize = 9.8,
                Cursor = Cursors.Hand,
                ToolTip = "应急入口：点击呼出 Windows 原生快速设置 (Win+A)",
                VerticalAlignment = VerticalAlignment.Center
            };
            nativeHint.MouseEnter += (s, e) => nativeHint.Foreground = Brushes.White;
            nativeHint.MouseLeave += (s, e) => nativeHint.Foreground = DimTextBrush;
            nativeHint.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CollapseAnimated();
                if (_onOpenNativeWinA != null) _onOpenNativeWinA();
            };
            Grid.SetColumn(nativeHint, 1);
            footer.Children.Add(nativeHint);
            root.Children.Add(footer);

            InitializeGlassShell(322, root);

            _speedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _speedTimer.Tick += (s, e) => UpdateLiveNetSpeed();
        }

        public override void CollapseAnimated()
        {
            _speedTimer.Stop();
            base.CollapseAnimated();
        }

        private static Border CreateHeroCard(string title, string sub, out TextBlock subBlock, out TextBlock chevronBlock, bool showChevron)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold
            });
            subBlock = new TextBlock
            {
                Text = sub,
                Foreground = SubTextBrush,
                FontFamily = UiFont,
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1.5, 0, 0)
            };
            sp.Children.Add(subBlock);
            g.Children.Add(sp);

            chevronBlock = new TextBlock
            {
                Text = showChevron ? "▾" : "↗",
                Foreground = SubTextBrush,
                FontFamily = UiFont,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(chevronBlock, 1);
            g.Children.Add(chevronBlock);

            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = TileIdleBg,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 9, 8),
                Cursor = Cursors.Hand,
                Child = g
            };
            return card;
        }

        private static Border CreateQuickTile(string title, string sub, out TextBlock subBlock, Action onClick)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 11.3,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            subBlock = new TextBlock
            {
                Text = sub,
                Foreground = SubTextBrush,
                FontFamily = UiFont,
                FontSize = 10.0,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 1.5, 0, 0)
            };
            sp.Children.Add(subBlock);

            var b = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = TileIdleBg,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 7, 6, 7),
                Cursor = Cursors.Hand,
                Child = sp
            };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private static void ApplyTileState(Border tile, bool active, Brush activeBg, Brush activeRim)
        {
            tile.Background = active ? activeBg : TileIdleBg;
            tile.BorderBrush = active ? activeRim : Brushes.Transparent;
        }

        private int _syncGen = 0;

        private void SyncAllStates()
        {
            SyncFastStates();
            SyncSlowStatesAsync();
        }

        public void ShowAt(double leftDip, double topDip)
        {
            SyncFastStates();
            ShowExpandedAt(leftDip, topDip);
            SyncSlowStatesAsync();
            _lastRx = -1; _lastTx = -1;
            UpdateLiveNetSpeed();
            _speedTimer.Start();
        }

        // Instant (<2ms) registry/memory states updated synchronously before slide-in
        private void SyncFastStates()
        {
            // System Proxy
            string proxySum;
            bool proxyOn = ControlCenterSystemHelper.ReadSystemProxy(out proxySum);
            _proxySub.Text = proxySum;
            ApplyTileState(_proxyTile, proxyOn, TileGreenBg, TileGreenRim);

            // Warm Night Light
            bool warmOn = ControlCenterSystemHelper.IsWarmNightModeOn;
            _warmSub.Text = warmOn ? "暖色护眼" : "标准色温";
            ApplyTileState(_warmTile, warmOn, TileWarmBg, TileWarmRim);

            // Power Mode
            int pIdx;
            _powerSub.Text = ControlCenterSystemHelper.ReadPowerModeName(out pIdx);
            ApplyTileState(_powerTile, pIdx != 1, pIdx == 0 ? TileGreenBg : TileWarmBg, pIdx == 0 ? TileGreenRim : TileWarmRim);

            SyncAudio();

            // Local IP & Battery footer
            _currentIp = ControlCenterSystemHelper.GetLocalIpv4();
            _ipCopyText.Text = string.IsNullOrEmpty(_currentIp) ? "" : ("IP " + _currentIp);

            try
            {
                var ps = Forms.SystemInformation.PowerStatus;
                int pct = Math.Max(0, Math.Min(100, (int)Math.Round(ps.BatteryLifePercent * 100f)));
                bool plugged = ps.PowerLineStatus == Forms.PowerLineStatus.Online;
                _batFooterText.Text = string.Format("{0} {1}% · {2}", plugged ? "⚡" : "🔋", pct, plugged ? "已插电" : "电池供电");
            }
            catch { }

            if (_wifiDrawerExpanded) RefreshWifiDrawerAsync();
        }

        // Offload potentially slow WMI brightness, Bluetooth enum, and WLAN queries off UI thread so slide-in animation never drops frames!
        private void SyncSlowStatesAsync()
        {
            int gen = ++_syncGen;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string ssid; int sig;
                bool hasWifi = TopBarNative.QueryActiveWifi(out ssid, out sig);
                string eth = "";
                bool hasEth = !hasWifi && TopBarNative.HasActiveEthernet(out eth);

                string btSub;
                bool btOn = ControlCenterSystemHelper.QueryBluetoothState(out btSub);

                int br;
                bool hasBr = ControlCenterSystemHelper.TryReadWmiBrightness(out br);

                Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (gen != _syncGen) return;

                    if (hasWifi)
                    {
                        _wifiSub.Text = string.Format("{0} · {1}%", ssid, sig);
                        ApplyTileState(_wifiCard, true, TileActiveBg, TileActiveRim);
                    }
                    else if (hasEth)
                    {
                        _wifiSub.Text = "以太网: " + eth;
                        ApplyTileState(_wifiCard, true, TileActiveBg, TileActiveRim);
                    }
                    else
                    {
                        _wifiSub.Text = "未连接（点击展开）";
                        ApplyTileState(_wifiCard, false, TileActiveBg, TileActiveRim);
                    }

                    _btSub.Text = btSub;
                    ApplyTileState(_btCard, btOn, TileActiveBg, TileActiveRim);

                    if (hasBr)
                    {
                        _brightSection.Visibility = Visibility.Visible;
                        _updatingUi = true;
                        _brightSlider.Value = br;
                        _brightPct.Text = br + "%";
                        _updatingUi = false;
                    }
                    else
                    {
                        _brightSection.Visibility = Visibility.Collapsed;
                    }
                }), DispatcherPriority.Normal);
            });
        }

        private void SyncAudio()
        {
            int pct; bool muted;
            if (_audio.TryRead(out pct, out muted))
            {
                _updatingUi = true;
                _volSlider.Value = pct;
                _volPct.Text = muted ? "静音" : (pct + "%");
                _volIcon.Text = (muted || pct == 0) ? "🔇" : "🔊";
                _updatingUi = false;
            }
        }

        private void UpdateLiveNetSpeed()
        {
            long rx, tx;
            ControlCenterSystemHelper.ReadTotalNetBytes(out rx, out tx);
            if (_lastRx >= 0 && _lastTx >= 0)
            {
                long drx = Math.Max(0, rx - _lastRx);
                long dtx = Math.Max(0, tx - _lastTx);
                _netSpeedText.Text = string.Format("↓ {0}   ↑ {1}", FormatRate(drx), FormatRate(dtx));
            }
            _lastRx = rx;
            _lastTx = tx;
        }

        private static string FormatRate(long bytesPerSec)
        {
            if (bytesPerSec >= 1024 * 1024) return (bytesPerSec / (1024.0 * 1024.0)).ToString("0.1") + " MB/s";
            return (bytesPerSec / 1024.0).ToString("0") + " KB/s";
        }

        private void ToggleWifiDrawer()
        {
            _wifiDrawerExpanded = !_wifiDrawerExpanded;
            _wifiDrawer.Visibility = _wifiDrawerExpanded ? Visibility.Visible : Visibility.Collapsed;
            _wifiChevron.Text = _wifiDrawerExpanded ? "▴" : "▾";
            if (_wifiDrawerExpanded) RefreshWifiDrawerAsync();
        }

        private void RefreshWifiDrawerAsync()
        {
            string curSsid; int curSig;
            TopBarNative.QueryActiveWifi(out curSsid, out curSig);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var nets = TopBarNative.ListAvailableWifiNetworks();
                Dispatcher.BeginInvoke((Action)(() => PopulateWifiList(nets, curSsid)));
            });
        }

        private void PopulateWifiList(List<WifiListItem> nets, string curSsid)
        {
            _wifiListPanel.Children.Clear();
            if (nets == null || nets.Count == 0)
            {
                _wifiListPanel.Children.Add(new TextBlock
                {
                    Text = "未扫描到附近 Wi-Fi",
                    Foreground = DimTextBrush,
                    FontFamily = UiFont,
                    FontSize = 11,
                    Margin = new Thickness(4)
                });
                return;
            }

            foreach (var item in nets.Take(8))
            {
                bool isCurrent = !string.IsNullOrEmpty(curSsid) && string.Equals(item.Ssid, curSsid, StringComparison.OrdinalIgnoreCase);
                var normalBg = isCurrent ? FreezeBrush(MediaColor.FromArgb(65, 56, 165, 255)) : Brushes.Transparent;

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                row.Children.Add(new TextBlock
                {
                    Text = (isCurrent ? "● " : "") + item.Ssid,
                    Foreground = isCurrent ? FreezeBrush(MediaColor.FromRgb(145, 224, 255)) : Brushes.White,
                    FontFamily = UiFont,
                    FontSize = 11.4,
                    FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var meta = new TextBlock
                {
                    Text = (isCurrent ? "断开 · " : (item.HasProfile ? "已存 · " : "")) + item.SignalQuality + "%",
                    Foreground = SubTextBrush,
                    FontFamily = UiFont,
                    FontSize = 10.4,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                Grid.SetColumn(meta, 1);
                row.Children.Add(meta);

                var card = new Border
                {
                    Background = normalBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 4.5, 7, 4.5),
                    Margin = new Thickness(0, 1, 0, 1),
                    Cursor = Cursors.Hand,
                    Child = row
                };
                card.MouseEnter += (s, e) => card.Background = TileHoverBg;
                card.MouseLeave += (s, e) => card.Background = normalBg;

                string targetSsid = item.Ssid;
                bool hasProfile = item.HasProfile;
                card.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (isCurrent) RunNetshAsync("wlan disconnect");
                    else if (hasProfile) RunNetshAsync("wlan connect name=\"" + targetSsid.Replace("\"", "") + "\"");
                    else
                    {
                        CollapseAnimated();
                        try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { }
                    }
                };
                _wifiListPanel.Children.Add(card);
            }
        }

        private void RunNetshAsync(string args)
        {
            _wifiSub.Text = "正在切换...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var psi = new ProcessStartInfo("netsh", args)
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (var p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit(3500);
                    }
                    Thread.Sleep(550);
                }
                catch { }
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (_onSystemChanged != null) _onSystemChanged();
                    if (IsLogicallyOpen) SyncAllStates();
                }));
            });
        }
    }
}
