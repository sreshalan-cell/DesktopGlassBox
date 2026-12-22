using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;
using MediaPoint = System.Windows.Point;
using Path = System.IO.Path;
using ShapesPath = System.Windows.Shapes.Path;

namespace DesktopGlassBox
{
    enum TopBarLayoutMode
    {
        AppBar = 0,      // Reserve 30px at top like macOS menu bar; auto-hide for exclusive fullscreen
        IntelliHide = 1  // Floating overlay; auto-hide when window touches top edge
    }

    enum TopBarVisualStyle
    {
        Transparent = 0, // Pure transparent floating glyphs + soft drop shadow (matches frameless Dock)
        Frosted = 1      // Subtle macOS translucent top glass ribbon
    }

    enum TopBarInkMode
    {
        Auto = 0,        // Auto-detect wallpaper brightness (supports Wallpaper Engine)
        Light = 1,       // Force white glyphs + soft dark shadow
        Dark = 2         // Force charcoal ink glyphs + soft light halo
    }

    class WifiListItem
    {
        public string Ssid;
        public int SignalQuality;
        public bool HasProfile;
    }

    static class TopBarNative
    {
        public const uint ABM_NEW = 0x00000000;
        public const uint ABM_REMOVE = 0x00000001;
        public const uint ABM_QUERYPOS = 0x00000002;
        public const uint ABM_SETPOS = 0x00000003;
        public const uint ABE_TOP = 1;
        public const int ABN_POSCHANGED = 0x0000001;
        public const int ABN_FULLSCREENAPP = 0x0000002;

        public const int WM_IME_CONTROL = 0x0283;
        public const int IMC_GETCONVERSIONMODE = 0x0001;
        public const int IMC_SETCONVERSIONMODE = 0x0002;
        public const int IMC_GETOPENSTATUS = 0x0005;
        public const int IMC_SETOPENSTATUS = 0x0006;

        public const byte VK_SHIFT = 0x10;
        public const byte VK_SPACE = 0x20;
        public const byte VK_A = 0x41;
        public const byte VK_B = 0x42;
        public const byte VK_N = 0x4E;
        public const byte VK_S = 0x53;
        public const byte VK_X = 0x58;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        public static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("imm32.dll")]
        public static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref DockWin32.RECT pvParam, uint fWinIni);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

        // Ultra-lightweight (<0.3ms, zero bitmap alloc) top-strip luminance sampler (works with Wallpaper Engine too)
        public static double SampleTopStripLuminance(int screenLeftPx, int screenTopPx, int screenWidthPx)
        {
            IntPtr hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero) return 100.0;
            try
            {
                double sum = 0;
                int count = 0;
                int y = screenTopPx + 14;
                // Sample across empty middle & side areas of top strip (avoiding text pixels)
                double[] fracs = { 0.16, 0.24, 0.32, 0.40, 0.48, 0.56, 0.64, 0.72, 0.78 };
                for (int i = 0; i < fracs.Length; i++)
                {
                    int x = screenLeftPx + (int)(screenWidthPx * fracs[i]);
                    uint rgb = GetPixel(hdc, x, y);
                    if (rgb == 0xFFFFFFFF) continue;
                    int r = (int)(rgb & 0xFF);
                    int g = (int)((rgb >> 8) & 0xFF);
                    int b = (int)((rgb >> 16) & 0xFF);
                    sum += 0.299 * r + 0.587 * g + 0.114 * b;
                    count++;
                }
                return count > 0 ? (sum / count) : 100.0;
            }
            catch { return 100.0; }
            finally { ReleaseDC(IntPtr.Zero, hdc); }
        }

        [DllImport("wlanapi.dll")]
        private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

        [DllImport("wlanapi.dll")]
        private static extern void WlanFreeMemory(IntPtr pMemory);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, int opCode, IntPtr pReserved, out int pdwDataSize, out IntPtr ppData, IntPtr pWlanOpcodeValueType);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanGetAvailableNetworkList(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint dwFlags, IntPtr pReserved, out IntPtr ppAvailableNetworkList);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WlanAvailableNetwork
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string ProfileName;
            public uint SsidLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] SsidBytes;
            public int BssType;
            public uint NumberOfBssids;
            [MarshalAs(UnmanagedType.Bool)]
            public bool NetworkConnectable;
            public uint NotConnectableReason;
            public uint NumberOfPhyTypes;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public int[] PhyTypes;
            [MarshalAs(UnmanagedType.Bool)]
            public bool MorePhyTypes;
            public uint SignalQuality;
            [MarshalAs(UnmanagedType.Bool)]
            public bool SecurityEnabled;
            public int DefaultAuthAlgo;
            public int DefaultCipherAlgo;
            public uint Flags;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WlanInterfaceInfo
        {
            public Guid InterfaceGuid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string Description;
            public int State;
        }

        public static void PressSingleWinKey()
        {
            try
            {
                DockWin32.keybd_event(DockWin32.VK_LWIN, 0, 0, UIntPtr.Zero);
                DockWin32.keybd_event(DockWin32.VK_LWIN, 0, DockWin32.KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
            catch { }
        }

        public static void PressWinPlus(byte vk)
        {
            DockWin32.TriggerWinChord(vk, false);
        }

        public static bool QueryActiveWifi(out string ssid, out int signalQuality)
        {
            ssid = null;
            signalQuality = 0;
            uint neg;
            IntPtr handle;
            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out neg, out handle) != 0) return false;
            }
            catch { return false; }

            try
            {
                IntPtr listPtr;
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero)
                    return false;
                try
                {
                    int count = Marshal.ReadInt32(listPtr);
                    int structSize = Marshal.SizeOf(typeof(WlanInterfaceInfo));
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr itemPtr = IntPtr.Add(listPtr, 8 + i * structSize);
                        var info = (WlanInterfaceInfo)Marshal.PtrToStructure(itemPtr, typeof(WlanInterfaceInfo));
                        if (info.State != 1) continue; // 1 = wlan_interface_state_connected

                        int sz;
                        IntPtr dataPtr;
                        if (WlanQueryInterface(handle, ref info.InterfaceGuid, 7, IntPtr.Zero, out sz, out dataPtr, IntPtr.Zero) == 0 && dataPtr != IntPtr.Zero)
                        {
                            try
                            {
                                string profile = Marshal.PtrToStringUni(IntPtr.Add(dataPtr, 8));
                                int sigOffset = 8 + 512 + 4 + 32 + 4 + 8 + 4 + 4;
                                int sig = sz >= sigOffset + 4 ? Marshal.ReadInt32(IntPtr.Add(dataPtr, sigOffset)) : 80;
                                ssid = string.IsNullOrWhiteSpace(profile) ? "Wi-Fi" : profile.Trim();
                                signalQuality = Math.Max(0, Math.Min(100, sig));
                                return true;
                            }
                            finally { WlanFreeMemory(dataPtr); }
                        }
                    }
                }
                finally { WlanFreeMemory(listPtr); }
            }
            catch { }
            finally { try { WlanCloseHandle(handle, IntPtr.Zero); } catch { } }
            return false;
        }

        public static List<WifiListItem> ListAvailableWifiNetworks()
        {
            var bestBySsid = new Dictionary<string, WifiListItem>(StringComparer.OrdinalIgnoreCase);
            uint neg;
            IntPtr handle;
            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out neg, out handle) != 0) return new List<WifiListItem>();
            }
            catch { return new List<WifiListItem>(); }

            try
            {
                IntPtr ifList;
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out ifList) != 0 || ifList == IntPtr.Zero)
                    return new List<WifiListItem>();
                try
                {
                    int ifCount = Marshal.ReadInt32(ifList);
                    int ifStructSize = Marshal.SizeOf(typeof(WlanInterfaceInfo));
                    int netStructSize = Marshal.SizeOf(typeof(WlanAvailableNetwork));

                    for (int i = 0; i < ifCount; i++)
                    {
                        var info = (WlanInterfaceInfo)Marshal.PtrToStructure(IntPtr.Add(ifList, 8 + i * ifStructSize), typeof(WlanInterfaceInfo));
                        IntPtr netList;
                        if (WlanGetAvailableNetworkList(handle, ref info.InterfaceGuid, 0, IntPtr.Zero, out netList) != 0 || netList == IntPtr.Zero)
                            continue;
                        try
                        {
                            int netCount = Marshal.ReadInt32(netList);
                            for (int j = 0; j < netCount; j++)
                            {
                                var net = (WlanAvailableNetwork)Marshal.PtrToStructure(IntPtr.Add(netList, 8 + j * netStructSize), typeof(WlanAvailableNetwork));
                                if (net.SsidLength == 0 || net.SsidLength > 32 || net.SsidBytes == null) continue;
                                string ssid = Encoding.UTF8.GetString(net.SsidBytes, 0, (int)net.SsidLength).Trim();
                                if (string.IsNullOrEmpty(ssid)) continue;
                                int sig = (int)Math.Min(100u, net.SignalQuality);
                                bool hasProfile = !string.IsNullOrWhiteSpace(net.ProfileName);

                                WifiListItem prev;
                                if (!bestBySsid.TryGetValue(ssid, out prev))
                                {
                                    bestBySsid[ssid] = new WifiListItem { Ssid = ssid, SignalQuality = sig, HasProfile = hasProfile };
                                }
                                else
                                {
                                    if (sig > prev.SignalQuality) prev.SignalQuality = sig;
                                    if (hasProfile) prev.HasProfile = true;
                                }
                            }
                        }
                        finally { WlanFreeMemory(netList); }
                    }
                }
                finally { WlanFreeMemory(ifList); }
            }
            catch { }
            finally { try { WlanCloseHandle(handle, IntPtr.Zero); } catch { } }

            return bestBySsid.Values
                .OrderByDescending(x => x.HasProfile)
                .ThenByDescending(x => x.SignalQuality)
                .ToList();
        }

        public static bool HasActiveEthernet(out string adapterName)
        {
            adapterName = null;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT)
                    {
                        string desc = (ni.Description ?? "").ToLowerInvariant();
                        if (desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("vmware") ||
                            desc.Contains("tap") || desc.Contains("wintun") || desc.Contains("loopback"))
                            continue;
                        adapterName = ni.Name;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static string ReadImeBadge(IntPtr fgHwnd, out string tooltip, out bool isChineseLayout, out bool isNativeChinese)
        {
            tooltip = "输入法";
            isChineseLayout = false;
            isNativeChinese = false;
            if (fgHwnd == IntPtr.Zero) return "EN";

            try
            {
                uint pid;
                uint tid = DockWin32.GetWindowThreadProcessId(fgHwnd, out pid);
                IntPtr hkl = GetKeyboardLayout(tid);
                int langId = hkl.ToInt32() & 0xFFFF;
                int primaryLang = langId & 0x3FF;

                if (primaryLang == 0x04) // Chinese
                {
                    isChineseLayout = true;
                    IntPtr imeWnd = ImmGetDefaultIMEWnd(fgHwnd);
                    if (imeWnd != IntPtr.Zero)
                    {
                        IntPtr openRes, convRes;
                        SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_GETOPENSTATUS, IntPtr.Zero, 2, 40, out openRes);
                        SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_GETCONVERSIONMODE, IntPtr.Zero, 2, 40, out convRes);
                        bool open = openRes.ToInt32() != 0;
                        int conv = convRes.ToInt32();
                        isNativeChinese = open && ((conv & 0x0001) != 0);
                        tooltip = isNativeChinese ? "中文输入模式（左键切中/英，右键切输入法）" : "中文输入法 · 英文模式（左键切中/英，右键切输入法）";
                        return isNativeChinese ? "中" : "英";
                    }
                    tooltip = "中文输入法";
                    return "中";
                }
                if (primaryLang == 0x11) { tooltip = "日语输入法"; return "JP"; }
                if (primaryLang == 0x12) { tooltip = "韩语输入法"; return "KR"; }
                tooltip = "英文键盘（左键/右键切换输入法）";
                return "EN";
            }
            catch
            {
                return "EN";
            }
        }

        public static void ToggleImeChineseEnglish(IntPtr fgHwnd)
        {
            try
            {
                string tip;
                bool isZh, isNative;
                ReadImeBadge(fgHwnd, out tip, out isZh, out isNative);
                if (isZh && fgHwnd != IntPtr.Zero)
                {
                    IntPtr imeWnd = ImmGetDefaultIMEWnd(fgHwnd);
                    if (imeWnd != IntPtr.Zero)
                    {
                        IntPtr convRes;
                        SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_GETCONVERSIONMODE, IntPtr.Zero, 2, 50, out convRes);
                        int cur = convRes.ToInt32();
                        int next = isNative ? (cur & ~0x0001) : (cur | 0x0001);
                        IntPtr dummy;
                        SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETOPENSTATUS, (IntPtr)1, 2, 50, out dummy);
                        SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)next, 2, 50, out dummy);
                        return;
                    }
                }
                PressWinPlus(VK_SPACE);
            }
            catch { }
        }
    }

    // Minimal zero-dependency CoreAudio endpoint volume accessor
    sealed class SystemAudioHelper : IDisposable
    {
        private static readonly Guid CLSID_Enumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_EndpointVol = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioDeviceEnum
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IAudioDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEndpointVol
        {
            int RegisterNotify(IntPtr p);
            int UnregisterNotify(IntPtr p);
            int GetChannelCount(out uint count);
            int SetMasterDb(float levelDb, ref Guid ctx);
            int SetMasterScalar(float level, ref Guid ctx);
            int GetMasterDb(out float levelDb);
            int GetMasterScalar(out float level);
            int SetChannelDb(uint ch, float levelDb, ref Guid ctx);
            int SetChannelScalar(uint ch, float level, ref Guid ctx);
            int GetChannelDb(uint ch, out float levelDb);
            int GetChannelScalar(uint ch, out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        private IEndpointVol _vol;
        private DateTime _lastBindFail = DateTime.MinValue;

        private bool EnsureBound()
        {
            if (_vol != null) return true;
            if ((DateTime.UtcNow - _lastBindFail).TotalSeconds < 3) return false;
            try
            {
                Type t = Type.GetTypeFromCLSID(CLSID_Enumerator);
                var en = (IAudioDeviceEnum)Activator.CreateInstance(t);
                IAudioDevice dev;
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) == 0 && dev != null)
                {
                    Guid iid = IID_EndpointVol;
                    object obj;
                    if (dev.Activate(ref iid, 23, IntPtr.Zero, out obj) == 0 && obj != null)
                    {
                        _vol = (IEndpointVol)obj;
                        Marshal.ReleaseComObject(dev);
                        Marshal.ReleaseComObject(en);
                        return true;
                    }
                    Marshal.ReleaseComObject(dev);
                }
                Marshal.ReleaseComObject(en);
            }
            catch { }
            _lastBindFail = DateTime.UtcNow;
            return false;
        }

        private void ResetBinding()
        {
            if (_vol != null)
            {
                try { Marshal.ReleaseComObject(_vol); } catch { }
                _vol = null;
            }
        }

        public bool TryRead(out int percent, out bool muted)
        {
            percent = 50;
            muted = false;
            if (!EnsureBound()) return false;
            try
            {
                float scalar;
                bool m;
                if (_vol.GetMasterScalar(out scalar) == 0 && _vol.GetMute(out m) == 0)
                {
                    percent = (int)Math.Round(Math.Max(0f, Math.Min(1f, scalar)) * 100f);
                    muted = m;
                    return true;
                }
            }
            catch { ResetBinding(); }
            return false;
        }

        public void SetPercent(int percent)
        {
            if (!EnsureBound()) return;
            try
            {
                float s = Math.Max(0f, Math.Min(1f, percent / 100f));
                Guid ctx = Guid.Empty;
                _vol.SetMasterScalar(s, ref ctx);
                if (percent > 0) _vol.SetMute(false, ref ctx);
            }
            catch { ResetBinding(); }
        }

        public void StepPercent(int delta)
        {
            int cur; bool muted;
            if (!TryRead(out cur, out muted)) return;
            SetPercent(Math.Max(0, Math.Min(100, cur + delta)));
        }

        public void ToggleMute()
        {
            int cur; bool muted;
            if (!TryRead(out cur, out muted)) return;
            try
            {
                Guid ctx = Guid.Empty;
                _vol.SetMute(!muted, ref ctx);
            }
            catch { ResetBinding(); }
        }

        public void Dispose()
        {
            ResetBinding();
        }
    }

    sealed class MacTopBarWindow : Window
    {
        private const double BarHeightDip = 30.0;
        private static readonly MediaFontFamily UiFont = new MediaFontFamily("Segoe UI, Microsoft YaHei UI");

        private readonly LaunchpadController _controller;
        private readonly AppConfig _config;
        private readonly SystemAudioHelper _audio = new SystemAudioHelper();
        private readonly DispatcherTimer _fastTimer;
        private readonly DispatcherTimer _slowTimer;
        private readonly DispatcherTimer _edgeTimer;

        private readonly Grid _rootGrid;
        private readonly Border _barSurface;
        private readonly StackPanel _leftPanel;
        private readonly StackPanel _rightPanel;
        private readonly TranslateTransform _slideTransform;
        private readonly List<Border> _winLogoSquares = new List<Border>();
        private readonly ShapesPath _searchGlyph;
        private readonly ShapesPath _trayGlyph;
        private readonly TextBlock _activeAppText;
        private readonly TextBlock _imeText;
        private readonly Border _imeInner;
        private readonly Border _imePill;
        private readonly ShapesPath _wifiGlyph;
        private readonly Border _wifiBtn;
        private readonly ShapesPath _volGlyph;
        private readonly TextBlock _volText;
        private readonly Border _volBtn;
        private readonly Border _batShell;
        private readonly Border _batCap;
        private readonly Border _batFill;
        private readonly ShapesPath _batBolt;
        private readonly TextBlock _batText;
        private readonly Border _batBtn;
        private readonly TextBlock _clockText;
        private readonly Border _clockBtn;
        private readonly Border _trayBtn;
        private readonly List<Border> _interactivePills = new List<Border>();

        private static readonly Geometry GeoVolMute = FreezeGeo("M 1,4.5 L 3.8,4.5 L 7,1.5 L 7,11.5 L 3.8,8.5 L 1,8.5 Z M 9.5,4.2 L 13.8,8.8 M 13.8,4.2 L 9.5,8.8");
        private static readonly Geometry GeoVolLow = FreezeGeo("M 1,4.5 L 3.8,4.5 L 7,1.5 L 7,11.5 L 3.8,8.5 L 1,8.5 Z M 9.5,4.2 A 3.4,3.4 0 0 1 9.5,8.8");
        private static readonly Geometry GeoVolHigh = FreezeGeo("M 1,4.5 L 3.8,4.5 L 7,1.5 L 7,11.5 L 3.8,8.5 L 1,8.5 Z M 9.5,4.2 A 3.4,3.4 0 0 1 9.5,8.8 M 11.7,2.2 A 6.2,6.2 0 0 1 11.7,10.8");
        private static readonly Geometry GeoWifiHigh = FreezeGeo("M 1,4.5 A 10,10 0 0 1 15,4.5 M 3.5,7.3 A 6.5,6.5 0 0 1 12.5,7.3 M 6.2,10 A 3,3 0 0 1 9.8,10 M 7.7,12.2 A 0.4,0.4 0 1 1 8.3,12.2");
        private static readonly Geometry GeoWifiMid = FreezeGeo("M 3.5,7.3 A 6.5,6.5 0 0 1 12.5,7.3 M 6.2,10 A 3,3 0 0 1 9.8,10 M 7.7,12.2 A 0.4,0.4 0 1 1 8.3,12.2");
        private static readonly Geometry GeoWifiLow = FreezeGeo("M 6.2,10 A 3,3 0 0 1 9.8,10 M 7.7,12.2 A 0.4,0.4 0 1 1 8.3,12.2");
        private static readonly Geometry GeoEth = FreezeGeo("M 2,2 L 14,2 L 14,9 L 2,9 Z M 8,9 L 8,12 M 4,12 L 12,12");
        private static readonly Geometry GeoNetOff = FreezeGeo("M 2,5 A 9,9 0 0 1 14,5 M 3,11 L 13,2");
        private static readonly Brush OverlayFrostedBg = FreezeStaticBrush(MediaColor.FromArgb(222, 18, 23, 35));
        private static readonly Brush OverlayFrostedBorder = FreezeStaticBrush(MediaColor.FromArgb(65, 165, 215, 255));
        // Alpha=1/255 is visually invisible yet solid to Win32 layered-window hit-testing (prevents y=0..30 passthrough when bar is transparent!)
        private static readonly Brush HitTestCatchBrush = FreezeStaticBrush(MediaColor.FromArgb(1, 0, 0, 0));
        private static readonly Brush BatLowBrush = FreezeStaticBrush(MediaColor.FromRgb(235, 68, 78));
        private static readonly Brush BatPlugBrush = FreezeStaticBrush(MediaColor.FromRgb(34, 197, 94));
        private static readonly Brush NetOffBrush = FreezeStaticBrush(MediaColor.FromRgb(235, 68, 78));

        private bool _usingDarkInk = false;
        private bool _isTopObstructed = false;
        private bool _overlayBackdropActive = false;
        private Brush _currentInkBrush = Brushes.White;
        private Brush _currentHoverBrush = FreezeStaticBrush(MediaColor.FromArgb(46, 255, 255, 255));
        private readonly DispatcherTimer _flyoutDisposeTimer;

        private TopBarControlCenterFlyout _ccFlyout;
        private TopBarVolumeFlyout _volFlyout;
        private TopBarPowerFlyout _powerFlyout;
        private TopBarCalendarFlyout _calFlyout;

        private static Geometry FreezeGeo(string path)
        {
            var g = Geometry.Parse(path);
            g.Freeze();
            return g;
        }

        private static SolidColorBrush FreezeStaticBrush(MediaColor c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // MouseDown snapshots guarantee true 1st-click open / 2nd-click collapse on EVERY top bar button
        private bool _wasStartOpenOnDown;
        private bool _wasSearchOpenOnDown;
        private bool _wasTrayOpenOnDown;
        private bool _wasNetOpenOnDown;
        private bool _wasVolOpenOnDown;
        private bool _wasPowerOpenOnDown;
        private bool _wasCalOpenOnDown;
        private HwndSource _hwndSource;
        private IntPtr _hwnd = IntPtr.Zero;
        private uint _appBarCallbackMsg;
        private bool _appBarRegistered;
        private bool _isExclusiveFullscreen;
        private bool _isHidden;
        private bool _isHovered;
        private bool _isContextMenuOpen;
        private DateTime _edgeHoverStart = DateTime.MinValue;
        private DateTime _lastMouseLeft = DateTime.MinValue;

        private double _dpiScale = 1.0;
        private double _screenLeftDip;
        private double _screenTopDip;
        private double _screenWidthDip;
        private double _screenHeightDip;
        private readonly uint _selfPid;
        private IntPtr _lastExternalFg = IntPtr.Zero;
        private string _lastClockStr = "";
        private string _lastImeStr = "";
        private int _lastVolPct = -1;
        private bool _lastVolMute = false;
        private int _lastBatPct = -1;
        private bool _lastBatPlugged = false;

        public MacTopBarWindow(LaunchpadController controller, AppConfig config)
        {
            _controller = controller;
            _config = config;
            _selfPid = (uint)Process.GetCurrentProcess().Id;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;

            _slideTransform = new TranslateTransform(0, 0);

            _rootGrid = new Grid
            {
                Background = null, // Click-through when transparent
                RenderTransform = _slideTransform
            };

            _barSurface = new Border
            {
                Height = BarHeightDip,
                VerticalAlignment = VerticalAlignment.Top,
                Padding = new Thickness(0)
            };

            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // ===== LEFT SECTION: Windows Icon + Search Icon + Active App Name =====
            _leftPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Stretch
            };

            var winBtn = CreateIconPill(BuildWindowsLogoGlyph(), "开始菜单（左键展开/收起，右键高级菜单 Win+X）", 38, new Thickness(6, 3, 2, 3));
            winBtn.PreviewMouseLeftButtonDown += (s, e) => { _wasStartOpenOnDown = NativeShellPanelToggle.SnapshotStartOpen(); };
            winBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                HideAllFlyouts(null);
                NativeShellPanelToggle.ToggleStart(_wasStartOpenOnDown);
            };
            winBtn.MouseRightButtonUp += (s, e) => { e.Handled = true; TopBarNative.PressWinPlus(TopBarNative.VK_X); };
            _leftPanel.Children.Add(winBtn);

            _searchGlyph = BuildSearchGlyph();
            var searchBtn = CreateIconPill(_searchGlyph, "Windows 搜索（左键展开/收起 Win+S）", 32, new Thickness(2, 3, 2, 3));
            searchBtn.PreviewMouseLeftButtonDown += (s, e) => { _wasSearchOpenOnDown = NativeShellPanelToggle.SnapshotSearchOpen(); };
            searchBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                HideAllFlyouts(null);
                NativeShellPanelToggle.ToggleSearch(_wasSearchOpenOnDown);
            };
            _leftPanel.Children.Add(searchBtn);

            _activeAppText = new TextBlock
            {
                Text = "桌面",
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 260,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4, 0, 0, 0)
            };
            _leftPanel.Children.Add(_activeAppText);

            Grid.SetColumn(_leftPanel, 0);
            barGrid.Children.Add(_leftPanel);

            // Middle spacer allows right-click for top bar settings when frosted
            var midArea = new Grid { Background = null };
            Grid.SetColumn(midArea, 1);
            barGrid.Children.Add(midArea);

            // ===== RIGHT SECTION: Tray Overflow | IME | Wi-Fi | Volume | Battery | Date & Clock =====
            _rightPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Stretch
            };

            // 1. System Tray Overflow Entry (downward chevron for top bar)
            _trayGlyph = BuildChevronGlyph();
            _trayBtn = CreateIconPill(_trayGlyph, "系统托盘后台图标（左键展开/向上收纳，右键设置菜单）", 34, new Thickness(2, 3, 2, 3));
            _trayBtn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _wasTrayOpenOnDown = NativeTrayOverflowBridge.IsOverflowOpenOrSameClickClosed();
                if (_wasTrayOpenOnDown)
                    NativeTrayOverflowBridge.DismissWithSlideUp(_lastExternalFg);
            };
            _trayBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_wasTrayOpenOnDown) return;
                HideAllFlyouts(null);
                OpenNativeTrayOverflowAtTop();
            };
            _trayBtn.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                ShowTopBarContextMenu();
            };
            _rightPanel.Children.Add(_trayBtn);

            // 2. IME Indicator (中 / 英 / EN)
            _imeText = new TextBlock
            {
                Text = "中",
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 11.4,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _imeInner = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderBrush = new SolidColorBrush(MediaColor.FromArgb(165, 255, 255, 255)),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(4.5, 0.5, 4.5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _imeText
            };
            _imePill = CreateInteractivePill(_imeInner, "当前输入法状态（左键切中/英，右键切换输入法）", new Thickness(1, 3, 1, 3), new Thickness(5, 0, 5, 0));
            _imePill.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                IntPtr target = _lastExternalFg != IntPtr.Zero ? _lastExternalFg : DockWin32.GetForegroundWindow();
                TopBarNative.ToggleImeChineseEnglish(target);
                UpdateImeAndActiveApp();
            };
            _imePill.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                TopBarNative.PressWinPlus(TopBarNative.VK_SPACE);
            };
            _rightPanel.Children.Add(_imePill);

            // 3. Wi-Fi / Network
            _wifiGlyph = new ShapesPath
            {
                Stroke = Brushes.White,
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Fill = Brushes.Transparent,
                Width = 15,
                Height = 13,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Data = Geometry.Parse("M 1,4.5 A 10,10 0 0 1 15,4.5 M 3.5,7.3 A 6.5,6.5 0 0 1 12.5,7.3 M 6.2,10 A 3,3 0 0 1 9.8,10 M 7.7,12.2 A 0.4,0.4 0 1 1 8.3,12.2")
            };
            _wifiBtn = CreateInteractivePill(_wifiGlyph, "控制中心与网络（左键展开/收纳，右键网络设置）", new Thickness(1, 3, 1, 3), new Thickness(7, 0, 7, 0));
            _wifiBtn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _wasNetOpenOnDown = _ccFlyout != null && _ccFlyout.IsOpenOrSameClickDismissed();
            };
            _wifiBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                ToggleControlCenterFlyout(_wasNetOpenOnDown);
            };
            _wifiBtn.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { }
            };
            _rightPanel.Children.Add(_wifiBtn);

            // 4. Volume (Icon + Percent + Wheel + Flyout)
            var volStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _volGlyph = new ShapesPath
            {
                Stroke = Brushes.White,
                StrokeThickness = 1.45,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                Width = 15,
                Height = 13,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
            _volText = new TextBlock
            {
                Text = "40%",
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 11.8,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            volStack.Children.Add(_volGlyph);
            volStack.Children.Add(_volText);
            _volBtn = CreateInteractivePill(volStack, "音量（滚轮调节，左键展开滑块，中键静音，右键音量合成器）", new Thickness(1, 3, 1, 3), new Thickness(7, 0, 7, 0));
            _volBtn.MouseWheel += (s, e) =>
            {
                e.Handled = true;
                _audio.StepPercent(e.Delta > 0 ? 2 : -2);
                UpdateAudioVisual(true);
            };
            _volBtn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _wasVolOpenOnDown = _volFlyout != null && _volFlyout.IsOpenOrSameClickDismissed();
            };
            _volBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                ToggleVolumeFlyout(_wasVolOpenOnDown);
            };
            _volBtn.MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    e.Handled = true;
                    _audio.ToggleMute();
                    UpdateAudioVisual(true);
                }
            };
            _volBtn.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                try { Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true }); } catch { }
            };
            _rightPanel.Children.Add(_volBtn);

            // 5. Battery (Vector shell + fill + charging bolt + %)
            var batStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var batGraphic = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            _batShell = new Border
            {
                Width = 20,
                Height = 11,
                CornerRadius = new CornerRadius(2.6),
                BorderBrush = new SolidColorBrush(MediaColor.FromArgb(230, 255, 255, 255)),
                BorderThickness = new Thickness(1.25),
                Padding = new Thickness(1.3)
            };
            var batInnerGrid = new Grid();
            _batFill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(1.2),
                Background = Brushes.White,
                Width = 14
            };
            _batBolt = new ShapesPath
            {
                Data = Geometry.Parse("M 5,0 L 1,5.5 L 4.5,5.5 L 3.5,10 L 8,4.2 L 4.5,4.2 Z"),
                Fill = new SolidColorBrush(MediaColor.FromRgb(255, 224, 90)),
                Stretch = Stretch.Uniform,
                Height = 8.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            batInnerGrid.Children.Add(_batFill);
            batInnerGrid.Children.Add(_batBolt);
            _batShell.Child = batInnerGrid;
            _batCap = new Border
            {
                Width = 2,
                Height = 4.6,
                CornerRadius = new CornerRadius(0, 1.2, 1.2, 0),
                Background = new SolidColorBrush(MediaColor.FromArgb(215, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0.8, 0, 0, 0)
            };
            batGraphic.Children.Add(_batShell);
            batGraphic.Children.Add(_batCap);

            _batText = new TextBlock
            {
                Text = "100%",
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 11.8,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            batStack.Children.Add(batGraphic);
            batStack.Children.Add(_batText);
            _batBtn = CreateInteractivePill(batStack, "电源与亮度（左键展开/收纳，右键电池设置）", new Thickness(1, 3, 1, 3), new Thickness(7, 0, 7, 0));
            _batBtn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _wasPowerOpenOnDown = _powerFlyout != null && _powerFlyout.IsOpenOrSameClickDismissed();
            };
            _batBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                TogglePowerFlyout(_wasPowerOpenOnDown);
            };
            _batBtn.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                try { Process.Start(new ProcessStartInfo("ms-settings:powersleep") { UseShellExecute = true }); } catch { }
            };
            _rightPanel.Children.Add(_batBtn);

            // 6. Date & Time
            _clockText = new TextBlock
            {
                Text = "",
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _clockBtn = CreateInteractivePill(_clockText, "日历与时钟（左键展开/收纳顶部月历，右键顶栏设置）", new Thickness(1, 3, 6, 3), new Thickness(8, 0, 10, 0));
            _clockBtn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _wasCalOpenOnDown = _calFlyout != null && _calFlyout.IsOpenOrSameClickDismissed();
            };
            _clockBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                ToggleCalendarFlyout(_wasCalOpenOnDown);
            };
            _clockBtn.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                ShowTopBarContextMenu();
            };
            _rightPanel.Children.Add(_clockBtn);

            Grid.SetColumn(_rightPanel, 2);
            barGrid.Children.Add(_rightPanel);

            _barSurface.Child = barGrid;
            _barSurface.MouseEnter += (s, e) => { _isHovered = true; };
            _barSurface.MouseLeave += (s, e) => { _isHovered = false; _lastMouseLeft = DateTime.UtcNow; };
            _barSurface.MouseRightButtonUp += (s, e) =>
            {
                if (!e.Handled) { e.Handled = true; ShowTopBarContextMenu(); }
            };

            _rootGrid.Children.Add(_barSurface);
            Content = _rootGrid;

            ApplyVisualStyle();
            PositionToPrimaryScreen();

            SourceInitialized += OnSourceInitialized;

            _fastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _fastTimer.Tick += (s, e) => OnFastTick();

            _slowTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _slowTimer.Tick += (s, e) => OnSlowTick();

            _edgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _edgeTimer.Tick += (s, e) => CheckTopEdgeReveal();

            _flyoutDisposeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _flyoutDisposeTimer.Tick += (s, e) =>
            {
                _flyoutDisposeTimer.Stop();
                DisposeIdleFlyouts();
            };

            _fastTimer.Start();
            _slowTimer.Start();
            _edgeTimer.Start();

            UpdateClock();
            UpdateAudioVisual(true);
            UpdateBatteryVisual(true);
            UpdateNetworkVisual();
            UpdateImeAndActiveApp();
            UpdateAdaptiveInk(true);
        }

        // Full-height 30px hit-target pill (Fitts's Law: screen top edge y=0..30px is 100% clickable!)
        private Border CreateIconPill(UIElement icon, string tooltip, double width, Thickness visualMargin)
        {
            var outerHit = CreateInteractivePill(icon, tooltip, visualMargin, new Thickness(0));
            outerHit.Width = width;
            return outerHit;
        }

        private Border CreateInteractivePill(UIElement content, string tooltip, Thickness visualMargin, Thickness innerPadding)
        {
            var visualPill = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Margin = visualMargin,
                Padding = innerPadding,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = content
            };

            var outerHit = new Border
            {
                Background = HitTestCatchBrush, // Alpha=1/255 guarantees full 30px (y=0..30) Win32 layered-window hit area even on transparent desktop!
                Height = BarHeightDip,
                VerticalAlignment = VerticalAlignment.Stretch,
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Child = visualPill
            };
            outerHit.MouseEnter += (s, e) => visualPill.Background = _currentHoverBrush;
            outerHit.MouseLeave += (s, e) => visualPill.Background = Brushes.Transparent;
            _interactivePills.Add(outerHit);
            return outerHit;
        }

        private UIElement BuildWindowsLogoGlyph()
        {
            var g = new Grid { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            g.RowDefinitions.Add(new RowDefinition());
            g.RowDefinitions.Add(new RowDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 2; r++)
            {
                for (int c = 0; c < 2; c++)
                {
                    var sq = new Border
                    {
                        Background = Brushes.White,
                        CornerRadius = new CornerRadius(1.1),
                        Margin = new Thickness(0.85)
                    };
                    _winLogoSquares.Add(sq);
                    Grid.SetRow(sq, r);
                    Grid.SetColumn(sq, c);
                    g.Children.Add(sq);
                }
            }
            return g;
        }

        private static ShapesPath BuildSearchGlyph()
        {
            return new ShapesPath
            {
                Data = Geometry.Parse("M 6,1 A 5,5 0 1 0 6,11 A 5,5 0 1 0 6,1 Z M 9.8,9.8 L 13,13"),
                Stroke = Brushes.White,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 13,
                Height = 13,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        private static ShapesPath BuildChevronGlyph()
        {
            // Downward chevron for top bar tray expansion
            return new ShapesPath
            {
                Data = Geometry.Parse("M 1,1 L 5.5,5.5 L 10,1"),
                Stroke = Brushes.White,
                StrokeThickness = 1.65,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 10,
                Height = 6.5,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            int ex = DockWin32.GetWindowLong(_hwnd, DockWin32.GWL_EXSTYLE);
            ex |= DockWin32.WS_EX_TOOLWINDOW | DockWin32.WS_EX_NOACTIVATE;
            DockWin32.SetWindowLong(_hwnd, DockWin32.GWL_EXSTYLE, ex);

            _hwndSource = HwndSource.FromHwnd(_hwnd);
            if (_hwndSource != null)
            {
                _appBarCallbackMsg = TopBarNative.RegisterWindowMessage("DesktopGlassBox_TopAppBar_Msg");
                _hwndSource.AddHook(WndProcHook);
            }

            SyncAppBarRegistration();
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_appBarCallbackMsg != 0 && msg == (int)_appBarCallbackMsg)
            {
                int notif = wParam.ToInt32();
                if (notif == TopBarNative.ABN_FULLSCREENAPP)
                {
                    _isExclusiveFullscreen = lParam != IntPtr.Zero;
                    UpdateVisibilityState();
                }
                else if (notif == TopBarNative.ABN_POSCHANGED)
                {
                    UpdateAppBarPosition();
                }
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void PositionToPrimaryScreen()
        {
            var screen = Forms.Screen.PrimaryScreen;
            _dpiScale = GetPrimaryDpi(screen);
            _screenLeftDip = screen.Bounds.Left / _dpiScale;
            _screenTopDip = screen.Bounds.Top / _dpiScale;
            _screenWidthDip = screen.Bounds.Width / _dpiScale;
            _screenHeightDip = screen.Bounds.Height / _dpiScale;

            Left = _screenLeftDip;
            Top = _screenTopDip;
            Width = _screenWidthDip;
            Height = BarHeightDip;
        }

        private static double GetPrimaryDpi(Forms.Screen screen)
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

        public void SyncAppBarRegistration()
        {
            if (_hwnd == IntPtr.Zero) return;
            bool wantAppBar = _config.TopBarEnabled && _config.TopBarMode == TopBarLayoutMode.AppBar && IsVisible;

            if (wantAppBar && !_appBarRegistered)
            {
                var abd = new DockWin32.APPBARDATA
                {
                    cbSize = Marshal.SizeOf(typeof(DockWin32.APPBARDATA)),
                    hWnd = _hwnd,
                    uCallbackMessage = _appBarCallbackMsg
                };
                DockWin32.SHAppBarMessage(TopBarNative.ABM_NEW, ref abd);
                _appBarRegistered = true;
                UpdateAppBarPosition();
            }
            else if (!wantAppBar && _appBarRegistered)
            {
                UnregisterAppBar();
                EnsureTopWorkAreaReleased();
            }
            else if (!wantAppBar)
            {
                EnsureTopWorkAreaReleased();
            }
            else if (wantAppBar && _appBarRegistered)
            {
                UpdateAppBarPosition();
            }
        }

        private static void EnsureTopWorkAreaReleased()
        {
            try
            {
                var s = Forms.Screen.PrimaryScreen;
                if (s.WorkingArea.Top > s.Bounds.Top)
                {
                    var wa = new DockWin32.RECT
                    {
                        Left = s.Bounds.Left,
                        Top = s.Bounds.Top,
                        Right = s.Bounds.Right,
                        Bottom = s.WorkingArea.Bottom
                    };
                    TopBarNative.SystemParametersInfo(0x002F, 0, ref wa, 0x0002);
                }
            }
            catch { }
        }

        private void UpdateAppBarPosition()
        {
            if (!_appBarRegistered || _hwnd == IntPtr.Zero) return;
            try
            {
                var screen = Forms.Screen.PrimaryScreen;
                _dpiScale = GetPrimaryDpi(screen);
                int barPx = (int)Math.Round(BarHeightDip * _dpiScale);

                var abd = new DockWin32.APPBARDATA
                {
                    cbSize = Marshal.SizeOf(typeof(DockWin32.APPBARDATA)),
                    hWnd = _hwnd,
                    uEdge = TopBarNative.ABE_TOP,
                    rc = new DockWin32.RECT
                    {
                        Left = screen.Bounds.Left,
                        Top = screen.Bounds.Top,
                        Right = screen.Bounds.Right,
                        Bottom = screen.Bounds.Top + barPx
                    }
                };
                DockWin32.SHAppBarMessage(TopBarNative.ABM_QUERYPOS, ref abd);
                abd.rc.Bottom = abd.rc.Top + barPx;
                DockWin32.SHAppBarMessage(TopBarNative.ABM_SETPOS, ref abd);

                Left = abd.rc.Left / _dpiScale;
                Top = abd.rc.Top / _dpiScale;
                Width = (abd.rc.Right - abd.rc.Left) / _dpiScale;
                Height = BarHeightDip;
            }
            catch { }
        }

        private void UnregisterAppBar()
        {
            if (!_appBarRegistered || _hwnd == IntPtr.Zero) return;
            try
            {
                var abd = new DockWin32.APPBARDATA
                {
                    cbSize = Marshal.SizeOf(typeof(DockWin32.APPBARDATA)),
                    hWnd = _hwnd
                };
                DockWin32.SHAppBarMessage(TopBarNative.ABM_REMOVE, ref abd);
            }
            catch { }
            _appBarRegistered = false;
        }

        public void ApplyVisualStyle()
        {
            if (_config.TopBarStyle == TopBarVisualStyle.Transparent)
            {
                if (_overlayBackdropActive)
                {
                    // Temporary crisp translucent ribbon when revealed over a maximized window so text never blurs together
                    _barSurface.Background = OverlayFrostedBg;
                    _barSurface.BorderBrush = OverlayFrostedBorder;
                    _barSurface.BorderThickness = new Thickness(0, 0, 0, 1);
                }
                else
                {
                    _barSurface.Background = null; // 100% pure transparent & click-through on empty desktop area
                    _barSurface.BorderBrush = null;
                    _barSurface.BorderThickness = new Thickness(0);
                }
            }
            else
            {
                if (_config.GlassMode == GlassStyleMode.Light)
                {
                    _barSurface.Background = new SolidColorBrush(MediaColor.FromArgb(148, 235, 242, 252));
                    _barSurface.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(90, 255, 255, 255));
                }
                else if (_config.GlassMode == GlassStyleMode.Dark)
                {
                    _barSurface.Background = new SolidColorBrush(MediaColor.FromArgb(155, 12, 16, 26));
                    _barSurface.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(42, 255, 255, 255));
                }
                else
                {
                    _barSurface.Background = new SolidColorBrush(MediaColor.FromArgb(105, 18, 24, 38));
                    _barSurface.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(48, 255, 255, 255));
                }
                _barSurface.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            UpdateAdaptiveInk(true);
        }

        private void UpdateAdaptiveInk(bool force)
        {
            bool wantDarkInk = false;
            if (_overlayBackdropActive && _config.TopBarStyle == TopBarVisualStyle.Transparent)
            {
                // Always crisp white text over dark translucent overlay ribbon
                wantDarkInk = false;
            }
            else if (_config.TopBarInk == TopBarInkMode.Dark)
            {
                wantDarkInk = true;
            }
            else if (_config.TopBarInk == TopBarInkMode.Light)
            {
                wantDarkInk = false;
            }
            else
            {
                if (_config.TopBarStyle == TopBarVisualStyle.Frosted)
                {
                    wantDarkInk = _config.GlassMode == GlassStyleMode.Light;
                }
                else
                {
                    var b = Forms.Screen.PrimaryScreen.Bounds;
                    double lum = TopBarNative.SampleTopStripLuminance(b.Left, b.Top, b.Width);
                    // Hysteresis prevents flicker on dynamic wallpapers
                    if (_usingDarkInk) wantDarkInk = lum >= 142.0;
                    else wantDarkInk = lum >= 170.0;
                }
            }

            if (!force && wantDarkInk == _usingDarkInk) return;
            _usingDarkInk = wantDarkInk;

            var ink = wantDarkInk
                ? new SolidColorBrush(MediaColor.FromArgb(238, 20, 26, 38))
                : Brushes.White;
            if (ink.CanFreeze) ink.Freeze();
            _currentInkBrush = ink;

            var subBorder = wantDarkInk
                ? new SolidColorBrush(MediaColor.FromArgb(165, 24, 32, 48))
                : new SolidColorBrush(MediaColor.FromArgb(175, 255, 255, 255));
            if (subBorder.CanFreeze) subBorder.Freeze();

            var hover = wantDarkInk
                ? new SolidColorBrush(MediaColor.FromArgb(30, 15, 23, 42))
                : new SolidColorBrush(MediaColor.FromArgb(46, 255, 255, 255));
            if (hover.CanFreeze) hover.Freeze();
            _currentHoverBrush = hover;

            // Zero DropShadowEffect -> eliminates offscreen GPU surfaces & keeps memory ultra-low
            _leftPanel.Effect = null;
            _rightPanel.Effect = null;

            foreach (var sq in _winLogoSquares) sq.Background = ink;
            _searchGlyph.Stroke = ink;
            _trayGlyph.Stroke = ink;
            _activeAppText.Foreground = ink;
            _imeText.Foreground = ink;
            _imeInner.BorderBrush = subBorder;
            _volGlyph.Stroke = ink;
            _volText.Foreground = ink;
            _batShell.BorderBrush = subBorder;
            _batCap.Background = subBorder;
            _batText.Foreground = ink;
            _clockText.Foreground = ink;
            UpdateNetworkVisual();
            UpdateBatteryVisual(true);
        }

        public void SetLayoutMode(TopBarLayoutMode mode)
        {
            _config.TopBarMode = mode;
            _config.Save();
            SyncAppBarRegistration();
            if (mode == TopBarLayoutMode.IntelliHide) PositionToPrimaryScreen();
            UpdateVisibilityState();
        }

        public void SetVisualStyle(TopBarVisualStyle style)
        {
            _config.TopBarStyle = style;
            _config.Save();
            ApplyVisualStyle();
        }

        public void RefreshForLaunchpadState()
        {
            UpdateVisibilityState();
        }

        private void OnFastTick()
        {
            if (!IsVisible) return;

            var screen = Forms.Screen.PrimaryScreen;
            double newW = screen.Bounds.Width / _dpiScale;
            if (Math.Abs(newW - _screenWidthDip) > 2.0)
            {
                PositionToPrimaryScreen();
                if (_appBarRegistered) UpdateAppBarPosition();
            }

            UpdateClock();
            UpdateImeAndActiveApp();
            UpdateAudioVisual(false);
            UpdateVisibilityState();
        }

        private void OnSlowTick()
        {
            if (!IsVisible) return;
            UpdateBatteryVisual(false);
            UpdateNetworkVisual();
            UpdateAdaptiveInk(false);
        }

        private void UpdateClock()
        {
            var now = DateTime.Now;
            string[] wk = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
            string fmt = _config.TopBarShowSeconds ? "HH:mm:ss" : "HH:mm";
            string s = string.Format("{0}月{1}日 {2} {3}", now.Month, now.Day, wk[(int)now.DayOfWeek], now.ToString(fmt));
            if (s != _lastClockStr)
            {
                _lastClockStr = s;
                _clockText.Text = s;
            }
        }

        private void UpdateImeAndActiveApp()
        {
            IntPtr fg = DockWin32.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                uint pid;
                DockWin32.GetWindowThreadProcessId(fg, out pid);
                if (pid != 0 && pid != _selfPid)
                {
                    _lastExternalFg = fg;
                    string appName = ResolveFriendlyAppName(fg, pid);
                    if (_activeAppText.Text != appName) _activeAppText.Text = appName;
                }
            }

            IntPtr target = _lastExternalFg != IntPtr.Zero ? _lastExternalFg : fg;
            string tip; bool isZh, isNative;
            string badge = TopBarNative.ReadImeBadge(target, out tip, out isZh, out isNative);
            if (badge != _lastImeStr)
            {
                _lastImeStr = badge;
                _imeText.Text = badge;
            }
            _imePill.ToolTip = tip;
        }

        private static string ResolveFriendlyAppName(IntPtr hwnd, uint pid)
        {
            try
            {
                var clsSb = new StringBuilder(64);
                DockWin32.GetClassName(hwnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (cls == "Progman" || cls == "WorkerW") return "桌面";

                string exe = DockWin32.GetProcessExePath(pid);
                if (!string.IsNullOrEmpty(exe))
                {
                    string pn = Path.GetFileNameWithoutExtension(exe);
                    if (pn.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "文件资源管理器";
                    if (pn.Equals("chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
                    if (pn.Equals("msedge", StringComparison.OrdinalIgnoreCase)) return "Edge";
                    if (pn.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase)) return "网易云音乐";
                    if (pn.Equals("Weixin", StringComparison.OrdinalIgnoreCase) || pn.Equals("WeChat", StringComparison.OrdinalIgnoreCase)) return "微信";
                    if (pn.Equals("QQ", StringComparison.OrdinalIgnoreCase)) return "QQ";
                    if (pn.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)) return "Antigravity";
                    if (pn.Equals("Code", StringComparison.OrdinalIgnoreCase)) return "VS Code";
                    if (pn.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase)) return "终端";
                    if (pn.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)) return "开始";
                    if (pn.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)) return "搜索";
                    return pn;
                }
            }
            catch { }
            return "桌面";
        }

        private void UpdateAudioVisual(bool force)
        {
            int pct; bool muted;
            if (!_audio.TryRead(out pct, out muted)) return;
            if (!force && pct == _lastVolPct && muted == _lastVolMute) return;

            _lastVolPct = pct;
            _lastVolMute = muted;
            _volText.Text = muted ? "静音" : (pct + "%");

            if (muted || pct == 0)
                _volGlyph.Data = GeoVolMute;
            else if (pct < 45)
                _volGlyph.Data = GeoVolLow;
            else
                _volGlyph.Data = GeoVolHigh;
        }

        private void UpdateBatteryVisual(bool force)
        {
            try
            {
                var ps = Forms.SystemInformation.PowerStatus;
                if (ps.BatteryChargeStatus == Forms.BatteryChargeStatus.NoSystemBattery)
                {
                    _batBtn.Visibility = Visibility.Collapsed;
                    return;
                }
                _batBtn.Visibility = Visibility.Visible;
                int pct = Math.Max(0, Math.Min(100, (int)Math.Round(ps.BatteryLifePercent * 100f)));
                bool plugged = ps.PowerLineStatus == Forms.PowerLineStatus.Online;
                if (!force && pct == _lastBatPct && plugged == _lastBatPlugged) return;

                _lastBatPct = pct;
                _lastBatPlugged = plugged;
                _batText.Text = pct + "%";
                _batFill.Width = Math.Max(1.5, 14.8 * (pct / 100.0));
                _batBolt.Visibility = plugged ? Visibility.Visible : Visibility.Collapsed;

                if (pct <= 18 && !plugged)
                    _batFill.Background = BatLowBrush;
                else if (plugged)
                    _batFill.Background = BatPlugBrush;
                else
                    _batFill.Background = _currentInkBrush;

                string lifeInfo = "";
                if (!plugged && ps.BatteryLifeRemaining > 0)
                {
                    var ts = TimeSpan.FromSeconds(ps.BatteryLifeRemaining);
                    lifeInfo = string.Format(" · 约剩 {0}小时{1}分", (int)ts.TotalHours, ts.Minutes);
                }
                _batBtn.ToolTip = string.Format("电量 {0}% ({1}{2}) — 左键快速设置，右键电源设置",
                    pct, plugged ? "已接通电源" : "电池供电", lifeInfo);
            }
            catch { }
        }

        private void UpdateNetworkVisual()
        {
            string ssid; int sig;
            if (TopBarNative.QueryActiveWifi(out ssid, out sig))
            {
                _wifiGlyph.Stroke = _currentInkBrush;
                _wifiGlyph.Data = sig >= 65 ? GeoWifiHigh : (sig >= 30 ? GeoWifiMid : GeoWifiLow);
                _wifiBtn.ToolTip = string.Format("Wi-Fi: {0} ({1}%) — 左键原生快速设置，右键网络设置", ssid, sig);
                return;
            }

            string ethName;
            if (TopBarNative.HasActiveEthernet(out ethName))
            {
                _wifiGlyph.Stroke = _currentInkBrush;
                _wifiGlyph.Data = GeoEth;
                _wifiBtn.ToolTip = string.Format("以太网: {0} — 左键原生快速设置，右键网络设置", ethName);
                return;
            }

            _wifiGlyph.Stroke = NetOffBrush;
            _wifiGlyph.Data = GeoNetOff;
            _wifiBtn.ToolTip = "未连接网络 — 左键打开快速设置";
        }

        private void UpdateVisibilityState()
        {
            bool shouldHide = false;
            bool obstructed = false;
            if (_controller.IsLaunchpadOpen)
            {
                shouldHide = true;
            }
            else if (_config.TopBarMode == TopBarLayoutMode.AppBar)
            {
                shouldHide = _isExclusiveFullscreen || IsForegroundExclusiveFullscreen();
            }
            else
            {
                obstructed = IsAnyWindowObstructingTopEdge();
                bool recentlyLeft = _lastMouseLeft != DateTime.MinValue && (DateTime.UtcNow - _lastMouseLeft).TotalMilliseconds < 380;
                bool flyoutOpen = IsAnyFlyoutVisible() || NativeTrayOverflowBridge.IsBridgeActive;
                bool isFullscreen = IsForegroundExclusiveFullscreen();
                shouldHide = isFullscreen || (obstructed && !_isHovered && !_isContextMenuOpen && !flyoutOpen && !recentlyLeft);
            }

            _isTopObstructed = obstructed;
            bool wantOverlayBackdrop = (_config.TopBarMode == TopBarLayoutMode.IntelliHide) && obstructed && !shouldHide;
            if (wantOverlayBackdrop != _overlayBackdropActive)
            {
                _overlayBackdropActive = wantOverlayBackdrop;
                ApplyVisualStyle();
            }

            if (shouldHide != _isHidden)
                SetTopBarHidden(shouldHide);
        }

        private void CheckTopEdgeReveal()
        {
            if (!_isHidden || _controller.IsLaunchpadOpen || _config.TopBarMode != TopBarLayoutMode.IntelliHide)
            {
                _edgeHoverStart = DateTime.MinValue;
                return;
            }

            // Never pop down during exclusive fullscreen games/videos or while dragging a window to top edge!
            if ((TopBarNative.GetAsyncKeyState(0x01) & 0x8000) != 0 || IsForegroundExclusiveFullscreen())
            {
                _edgeHoverStart = DateTime.MinValue;
                return;
            }

            DockWin32.POINT pt;
            if (!DockWin32.GetCursorPos(out pt)) return;
            double pyDip = pt.Y / _dpiScale;
            double pxDip = pt.X / _dpiScale;
            bool inHorizontalBounds = pxDip >= _screenLeftDip && pxDip <= (_screenLeftDip + _screenWidthDip);
            // Precision anti-misclick trigger: top 2.2 DIP edge (~3 physical px) held for 90ms
            if (inHorizontalBounds && (pyDip - _screenTopDip) <= 2.2)
            {
                if (_edgeHoverStart == DateTime.MinValue) _edgeHoverStart = DateTime.UtcNow;
                else if ((DateTime.UtcNow - _edgeHoverStart).TotalMilliseconds >= 90)
                {
                    _edgeHoverStart = DateTime.MinValue;
                    _lastMouseLeft = DateTime.UtcNow;
                    if (_isTopObstructed && !_overlayBackdropActive)
                    {
                        _overlayBackdropActive = true;
                        ApplyVisualStyle();
                    }
                    SetTopBarHidden(false);
                }
            }
            else
            {
                _edgeHoverStart = DateTime.MinValue;
            }
        }

        private bool IsAnyWindowObstructingTopEdge()
        {
            int topPx = (int)(_screenTopDip * _dpiScale);
            int zonePx = (int)((_screenTopDip + BarHeightDip + 2.0) * _dpiScale);
            int screenLeftPx = (int)(_screenLeftDip * _dpiScale);
            int screenRightPx = (int)((_screenLeftDip + _screenWidthDip) * _dpiScale);
            bool obstructed = false;

            DockWin32.EnumWindows((hwnd, lParam) =>
            {
                if (!DockWin32.IsWindowVisible(hwnd)) return true;
                if (DockWin32.IsIconic(hwnd)) return true;
                if (DockWin32.IsWindowCloaked(hwnd)) return true;

                int exStyle = DockWin32.GetWindowLong(hwnd, DockWin32.GWL_EXSTYLE);
                if ((exStyle & DockWin32.WS_EX_TOOLWINDOW) != 0) return true;

                IntPtr owner = DockWin32.GetWindow(hwnd, DockWin32.GW_OWNER);
                if (owner != IntPtr.Zero && (exStyle & DockWin32.WS_EX_APPWINDOW) == 0) return true;

                uint pid;
                DockWin32.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0 || pid == _selfPid) return true;

                var clsSb = new StringBuilder(64);
                DockWin32.GetClassName(hwnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
                    cls == "Windows.UI.Core.CoreWindow" || cls == "EdgeUiInputTopWndClass" || cls == "ControlCenterWindow")
                    return true;

                DockWin32.RECT rc;
                if (DockWin32.GetEffectiveWindowRect(hwnd, out rc))
                {
                    int w = rc.Right - rc.Left;
                    int h = rc.Bottom - rc.Top;
                    if (w > 220 && h > 90 && rc.Right > screenLeftPx + 20 && rc.Left < screenRightPx - 20)
                    {
                        if (rc.Top <= zonePx && rc.Bottom > topPx + 60)
                        {
                            obstructed = true;
                            return false;
                        }
                    }
                }
                return true;
            }, IntPtr.Zero);

            return obstructed;
        }

        private bool IsForegroundExclusiveFullscreen()
        {
            IntPtr fg = DockWin32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            DockWin32.GetWindowThreadProcessId(fg, out pid);
            if (pid == 0 || pid == _selfPid) return false;

            var clsSb = new StringBuilder(64);
            DockWin32.GetClassName(fg, clsSb, clsSb.Capacity);
            string cls = clsSb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return false;
            if (DockWin32.IsZoomed(fg)) return false;

            DockWin32.RECT rc;
            if (!DockWin32.GetWindowRect(fg, out rc)) return false;
            var b = Forms.Screen.PrimaryScreen.Bounds;
            return rc.Left <= b.Left + 2 && rc.Top <= b.Top + 2 && rc.Right >= b.Right - 2 && rc.Bottom >= b.Bottom - 2;
        }

        private bool IsAnyFlyoutVisible()
        {
            return (_ccFlyout != null && _ccFlyout.IsVisible) ||
                   (_volFlyout != null && _volFlyout.IsVisible) ||
                   (_powerFlyout != null && _powerFlyout.IsVisible) ||
                   (_calFlyout != null && _calFlyout.IsVisible);
        }

        private void HideAllFlyouts(Window except)
        {
            if (_ccFlyout != null && _ccFlyout != except && _ccFlyout.IsVisible) _ccFlyout.CollapseAnimated();
            if (_volFlyout != null && _volFlyout != except && _volFlyout.IsVisible) _volFlyout.CollapseAnimated();
            if (_powerFlyout != null && _powerFlyout != except && _powerFlyout.IsVisible) _powerFlyout.CollapseAnimated();
            if (_calFlyout != null && _calFlyout != except && _calFlyout.IsVisible) _calFlyout.CollapseAnimated();
        }

        private double ComputeFlyoutLeft(FrameworkElement anchor, double flyoutWidth)
        {
            MediaPoint pt = anchor.TranslatePoint(new MediaPoint(anchor.ActualWidth / 2.0, BarHeightDip + 4), this);
            double x = Left + pt.X - (flyoutWidth / 2.0);
            if (x + flyoutWidth > Left + Width - 8) x = Left + Width - flyoutWidth - 8;
            if (x < Left + 8) x = Left + 8;
            return x;
        }

        private void OpenNativeTrayOverflowAtTop()
        {
            try
            {
                MediaPoint pt = _trayBtn.TranslatePoint(new MediaPoint(_trayBtn.ActualWidth / 2.0, BarHeightDip), this);
                var bounds = Forms.Screen.PrimaryScreen.Bounds;
                int centerPx = (int)Math.Round((Left + pt.X) * _dpiScale);
                int bottomPx = (int)Math.Round((Top + BarHeightDip) * _dpiScale);
                NativeTrayOverflowBridge.OpenAtTopAnchor(centerPx, bottomPx, bounds.Right, bounds.Left, _lastExternalFg);
            }
            catch { }
        }

        private void ToggleNativeQuickSettingsAtTop(bool wasOpenOnDown)
        {
            try
            {
                MediaPoint pt = _wifiBtn.TranslatePoint(new MediaPoint(_wifiBtn.ActualWidth / 2.0, BarHeightDip), this);
                var bounds = Forms.Screen.PrimaryScreen.Bounds;
                int centerPx = (int)Math.Round((Left + pt.X) * _dpiScale);
                int bottomPx = (int)Math.Round((Top + BarHeightDip) * _dpiScale);
                NativeShellPanelToggle.ToggleNativeQuickSettingsAtTop(wasOpenOnDown, centerPx, bottomPx, bounds.Left, bounds.Right, _dpiScale);
            }
            catch { }
        }

        private void ScheduleFlyoutDispose()
        {
            _flyoutDisposeTimer.Stop();
            _flyoutDisposeTimer.Start();
        }

        private void DisposeIdleFlyouts()
        {
            bool freed = false;
            if (_ccFlyout != null && !_ccFlyout.IsVisible)
            {
                try { _ccFlyout.Close(); } catch { }
                _ccFlyout = null;
                freed = true;
            }
            if (_volFlyout != null && !_volFlyout.IsVisible)
            {
                try { _volFlyout.Close(); } catch { }
                _volFlyout = null;
                freed = true;
            }
            if (_powerFlyout != null && !_powerFlyout.IsVisible)
            {
                try { _powerFlyout.Close(); } catch { }
                _powerFlyout = null;
                freed = true;
            }
            if (_calFlyout != null && !_calFlyout.IsVisible)
            {
                try { _calFlyout.Close(); } catch { }
                _calFlyout = null;
                freed = true;
            }
            if (freed && !_isHovered && !IsAnyFlyoutVisible()) LaunchpadController.TrimMemoryNow();
            else if (freed) LaunchpadController.TrimMemoryLight();
        }

        private void ToggleControlCenterFlyout(bool wasOpenOnDown)
        {
            if (wasOpenOnDown || (_ccFlyout != null && _ccFlyout.IsLogicallyOpen))
            {
                if (_ccFlyout != null) _ccFlyout.CollapseAnimated();
                return;
            }
            if (_ccFlyout == null)
            {
                _ccFlyout = new TopBarControlCenterFlyout(
                    _audio,
                    () => { UpdateAudioVisual(true); UpdateNetworkVisual(); },
                    () => ToggleNativeQuickSettingsAtTop(false));
                _ccFlyout.CollapsedAndReadyToDispose += ScheduleFlyoutDispose;
            }
            _flyoutDisposeTimer.Stop();
            HideAllFlyouts(_ccFlyout);
            try { _ccFlyout.ShowAt(ComputeFlyoutLeft(_wifiBtn, _ccFlyout.Width), Top + BarHeightDip + 2); }
            catch { }
        }

        private void SetTopBarHidden(bool hidden)
        {
            _isHidden = hidden;
            if (hidden) HideAllFlyouts(null);
            double targetY = hidden ? -(BarHeightDip + 8.0) : 0.0;
            var ease = new CubicEase { EasingMode = hidden ? EasingMode.EaseIn : EasingMode.EaseOut };
            var anim = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(hidden ? 145 : 165)) { EasingFunction = ease };
            Timeline.SetDesiredFrameRate(anim, Program.NativeRefreshRate);
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, anim);
            IsHitTestVisible = !hidden;
        }

        private void ToggleVolumeFlyout(bool wasOpenOnDown)
        {
            if (wasOpenOnDown || (_volFlyout != null && _volFlyout.IsLogicallyOpen))
            {
                if (_volFlyout != null) _volFlyout.CollapseAnimated();
                return;
            }
            if (_volFlyout == null)
            {
                _volFlyout = new TopBarVolumeFlyout(_audio, () => UpdateAudioVisual(true));
                _volFlyout.CollapsedAndReadyToDispose += ScheduleFlyoutDispose;
            }
            _flyoutDisposeTimer.Stop();
            HideAllFlyouts(_volFlyout);
            try { _volFlyout.ShowAt(ComputeFlyoutLeft(_volBtn, _volFlyout.Width), Top + BarHeightDip + 2); }
            catch { }
        }

        private void TogglePowerFlyout(bool wasOpenOnDown)
        {
            if (wasOpenOnDown || (_powerFlyout != null && _powerFlyout.IsLogicallyOpen))
            {
                if (_powerFlyout != null) _powerFlyout.CollapseAnimated();
                return;
            }
            if (_powerFlyout == null)
            {
                _powerFlyout = new TopBarPowerFlyout();
                _powerFlyout.CollapsedAndReadyToDispose += ScheduleFlyoutDispose;
            }
            _flyoutDisposeTimer.Stop();
            HideAllFlyouts(_powerFlyout);
            try { _powerFlyout.ShowAt(ComputeFlyoutLeft(_batBtn, _powerFlyout.Width), Top + BarHeightDip + 2); }
            catch { }
        }

        private void ToggleCalendarFlyout(bool wasOpenOnDown)
        {
            if (wasOpenOnDown || (_calFlyout != null && _calFlyout.IsLogicallyOpen))
            {
                if (_calFlyout != null) _calFlyout.CollapseAnimated();
                return;
            }
            if (_calFlyout == null)
            {
                _calFlyout = new TopBarCalendarFlyout();
                _calFlyout.CollapsedAndReadyToDispose += ScheduleFlyoutDispose;
            }
            _flyoutDisposeTimer.Stop();
            HideAllFlyouts(_calFlyout);
            try { _calFlyout.ShowAt(ComputeFlyoutLeft(_clockBtn, _calFlyout.Width), Top + BarHeightDip + 2); }
            catch { }
        }

        private void ShowTopBarContextMenu()
        {
            _isContextMenuOpen = true;
            var cm = new ContextMenu();
            cm.Closed += (s, e) => { _isContextMenuOpen = false; _lastMouseLeft = DateTime.UtcNow; };

            var styleTrans = new MenuItem { Header = "极简纯透明悬浮（推荐，与 Dock 呼应）", IsCheckable = true, IsChecked = _config.TopBarStyle == TopBarVisualStyle.Transparent };
            styleTrans.Click += (s, e) => SetVisualStyle(TopBarVisualStyle.Transparent);
            cm.Items.Add(styleTrans);

            var styleFrosted = new MenuItem { Header = "macOS 微透玻璃状态条", IsCheckable = true, IsChecked = _config.TopBarStyle == TopBarVisualStyle.Frosted };
            styleFrosted.Click += (s, e) => SetVisualStyle(TopBarVisualStyle.Frosted);
            cm.Items.Add(styleFrosted);

            var inkMenu = new MenuItem { Header = "文字与图标色调" };
            var inkAuto = new MenuItem { Header = "自动适配壁纸深浅（推荐）", IsCheckable = true, IsChecked = _config.TopBarInk == TopBarInkMode.Auto };
            inkAuto.Click += (s, e) => { _config.TopBarInk = TopBarInkMode.Auto; _config.Save(); UpdateAdaptiveInk(true); };
            var inkLight = new MenuItem { Header = "始终纯白（适合深色壁纸）", IsCheckable = true, IsChecked = _config.TopBarInk == TopBarInkMode.Light };
            inkLight.Click += (s, e) => { _config.TopBarInk = TopBarInkMode.Light; _config.Save(); UpdateAdaptiveInk(true); };
            var inkDark = new MenuItem { Header = "始终深炭黑（适合浅色壁纸）", IsCheckable = true, IsChecked = _config.TopBarInk == TopBarInkMode.Dark };
            inkDark.Click += (s, e) => { _config.TopBarInk = TopBarInkMode.Dark; _config.Save(); UpdateAdaptiveInk(true); };
            inkMenu.Items.Add(inkAuto);
            inkMenu.Items.Add(inkLight);
            inkMenu.Items.Add(inkDark);
            cm.Items.Add(inkMenu);

            cm.Items.Add(new Separator());

            var modeIntelli = new MenuItem { Header = "悬浮智能隐藏（推荐，释放完整全屏空间）", IsCheckable = true, IsChecked = _config.TopBarMode == TopBarLayoutMode.IntelliHide };
            modeIntelli.Click += (s, e) => SetLayoutMode(TopBarLayoutMode.IntelliHide);
            cm.Items.Add(modeIntelli);

            var modeAppBar = new MenuItem { Header = "顶部留白常驻（macOS 固定留白模式）", IsCheckable = true, IsChecked = _config.TopBarMode == TopBarLayoutMode.AppBar };
            modeAppBar.Click += (s, e) => SetLayoutMode(TopBarLayoutMode.AppBar);
            cm.Items.Add(modeAppBar);

            var secItem = new MenuItem { Header = "时钟显示秒数", IsCheckable = true, IsChecked = _config.TopBarShowSeconds };
            secItem.Click += (s, e) =>
            {
                _config.TopBarShowSeconds = !_config.TopBarShowSeconds;
                _config.Save();
                UpdateClock();
            };
            cm.Items.Add(secItem);

            cm.Items.Add(new Separator());

            var openTray = new MenuItem { Header = "展开原生系统托盘图标" };
            openTray.Click += (s, e) => OpenNativeTrayOverflowAtTop();
            cm.Items.Add(openTray);

            var openLp = new MenuItem { Header = "打开全屏分组收纳篮 (" + _config.HotkeyName + ")" };
            openLp.Click += (s, e) => _controller.ToggleLaunchpad();
            cm.Items.Add(openLp);

            var toggleNative = new MenuItem { Header = DockWin32.IsNativeTaskbarHidden() ? "临时恢复原生 Windows 任务栏" : "隐藏原生 Windows 任务栏" };
            toggleNative.Click += (s, e) => _controller.ToggleNativeTaskbarFromTopBar();
            cm.Items.Add(toggleNative);

            cm.Items.Add(new Separator());

            var refreshItem = new MenuItem { Header = "刷新界面（重置渲染 / 修复黑块）" };
            refreshItem.Click += (s, e) => _controller.TriggerSeamlessRelaunch();
            cm.Items.Add(refreshItem);

            var exitItem = new MenuItem { Header = "退出 DesktopGlassBox（恢复原生任务栏）" };
            exitItem.Click += (s, e) => Application.Current.Shutdown();
            cm.Items.Add(exitItem);

            cm.Placement = PlacementMode.MousePoint;
            cm.IsOpen = true;
        }

        public void SetStandbyPaused(bool paused)
        {
            if (paused)
            {
                _fastTimer.Stop();
                _slowTimer.Stop();
                _edgeTimer.Stop();
                _flyoutDisposeTimer.Stop();
                HideAllFlyouts(null);
                _isHovered = false;
            }
            else
            {
                _fastTimer.Start();
                _slowTimer.Start();
                _edgeTimer.Start();
                UpdateVisibilityState();
            }
        }

        public void ShutdownTopBar()
        {
            ShutdownTopBar(true);
        }

        public void ShutdownTopBar(bool restoreSystemState)
        {
            _fastTimer.Stop();
            _slowTimer.Stop();
            _edgeTimer.Stop();
            _flyoutDisposeTimer.Stop();
            UnregisterAppBar();
            if (restoreSystemState)
            {
                NativeTrayOverflowBridge.RestoreTrayStyleIfNeeded();
                NativeShellPanelToggle.RestoreQuickSettingsRectIfNeeded();
                ControlCenterSystemHelper.RestoreGammaIfNeeded();
            }
            if (_ccFlyout != null) { try { _ccFlyout.Close(); } catch { } }
            if (_volFlyout != null) { try { _volFlyout.Close(); } catch { } }
            if (_powerFlyout != null) { try { _powerFlyout.Close(); } catch { } }
            if (_calFlyout != null) { try { _calFlyout.Close(); } catch { } }
            _audio.Dispose();
            try { Close(); } catch { }
        }
    }
}
