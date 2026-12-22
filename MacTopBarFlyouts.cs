using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace DesktopGlassBox
{
    // Zero-DropShadowEffect, native-refresh-rate animated top flyout (NO BitmapCache on AllowsTransparency=true!)
    // Auto-disposes itself 15s after closing so idle memory footprint stays near 0 KB!
    abstract class TopBarAnimatedFlyout : Window
    {
        protected static readonly MediaFontFamily UiFont = new MediaFontFamily("Segoe UI, Microsoft YaHei UI");
        private static readonly Brush CardBgBrush = FreezeBrush(MediaColor.FromArgb(238, 20, 25, 38));
        private static readonly Brush CardOuterRimBrush = FreezeBrush(MediaColor.FromArgb(145, 0, 0, 0));
        private static readonly Brush CardInnerRimBrush = FreezeBrush(MediaColor.FromArgb(88, 255, 255, 255));
        private static readonly Brush LinkNormalBrush = FreezeBrush(MediaColor.FromArgb(24, 255, 255, 255));
        private static readonly Brush LinkHoverBrush = FreezeBrush(MediaColor.FromArgb(52, 255, 255, 255));
        private static readonly Brush LinkTextBrush = FreezeBrush(MediaColor.FromArgb(228, 222, 234, 255));

        private readonly TranslateTransform _slide = new TranslateTransform(0, 0);
        private Border _animHost;
        private bool _isLogicallyOpen = false;
        private bool _isClosingAnim = false;
        private DateTime _shownAtUtc = DateTime.MinValue;

        public event Action CollapsedAndReadyToDispose;
        public DateTime LastDeactivatedUtc { get; private set; }
        public bool IsLogicallyOpen { get { return _isLogicallyOpen; } }

        protected static SolidColorBrush FreezeBrush(MediaColor c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        protected void InitializeGlassShell(double width, UIElement bodyContent)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = width;
            SizeToContent = SizeToContent.Height;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            // Crisp dual-rim dark glass card (NO DropShadowEffect and NO BitmapCache — avoids WPF 4.8 layered-window invisible-surface bug!)
            var innerCard = new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = CardBgBrush,
                BorderBrush = CardInnerRimBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 14, 12),
                Child = bodyContent
            };

            _animHost = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderBrush = CardOuterRimBrush,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(4, 2, 4, 6),
                RenderTransform = _slide,
                Child = innerCard
            };

            Content = _animHost;

            SourceInitialized += (s, e) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int ex = DockWin32.GetWindowLong(hwnd, DockWin32.GWL_EXSTYLE);
                ex |= DockWin32.WS_EX_TOOLWINDOW;
                DockWin32.SetWindowLong(hwnd, DockWin32.GWL_EXSTYLE, ex);
            };

            Deactivated += (s, e) =>
            {
                // Ignore transient focus jitter within 120ms of opening
                if (_isLogicallyOpen && (DateTime.UtcNow - _shownAtUtc).TotalMilliseconds >= 120)
                {
                    LastDeactivatedUtc = DateTime.UtcNow;
                    CollapseAnimated();
                }
            };
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    LastDeactivatedUtc = DateTime.UtcNow;
                    CollapseAnimated();
                }
            };
        }

        // Only true if currently logically open, OR just deactivated within 85ms (same click's MouseDown->MouseUp race)
        public bool IsOpenOrSameClickDismissed()
        {
            if (_isLogicallyOpen) return true;
            return (DateTime.UtcNow - LastDeactivatedUtc).TotalMilliseconds < 85;
        }

        protected void ShowExpandedAt(double leftDip, double topDip)
        {
            // Can immediately interrupt an in-progress close animation -> zero dropped clicks on rapid tapping!
            _isClosingAnim = false;
            _isLogicallyOpen = true;
            _shownAtUtc = DateTime.UtcNow;
            Left = leftDip;
            Top = topDip;

            _animHost.BeginAnimation(OpacityProperty, null);
            _slide.BeginAnimation(TranslateTransform.YProperty, null);
            _animHost.Opacity = 0;
            _slide.Y = -12;

            if (!IsVisible) Show();
            Topmost = false;
            Topmost = true;
            Activate();

            var slideIn = new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(135))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(115));
            Timeline.SetDesiredFrameRate(slideIn, Program.NativeRefreshRate);
            Timeline.SetDesiredFrameRate(fadeIn, Program.NativeRefreshRate);
            _slide.BeginAnimation(TranslateTransform.YProperty, slideIn);
            _animHost.BeginAnimation(OpacityProperty, fadeIn);
        }

        public virtual void CollapseAnimated()
        {
            _isLogicallyOpen = false;
            if (!IsVisible || _isClosingAnim) return;
            _isClosingAnim = true;

            var slideOut = new DoubleAnimation(-14, TimeSpan.FromMilliseconds(110))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(100));
            Timeline.SetDesiredFrameRate(slideOut, Program.NativeRefreshRate);
            Timeline.SetDesiredFrameRate(fadeOut, Program.NativeRefreshRate);
            fadeOut.Completed += (s, e) =>
            {
                if (_isClosingAnim && !_isLogicallyOpen)
                {
                    _isClosingAnim = false;
                    Hide();
                    _animHost.BeginAnimation(OpacityProperty, null);
                    _slide.BeginAnimation(TranslateTransform.YProperty, null);
                    _animHost.Opacity = 1;
                    _slide.Y = 0;
                    if (CollapsedAndReadyToDispose != null) CollapsedAndReadyToDispose();
                }
            };
            _slide.BeginAnimation(TranslateTransform.YProperty, slideOut);
            _animHost.BeginAnimation(OpacityProperty, fadeOut);
        }

        protected static Border CreateActionLink(string text, Action onClick)
        {
            var b = new Border
            {
                Background = LinkNormalBrush,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 5, 9, 5),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = LinkTextBrush,
                    FontFamily = UiFont,
                    FontSize = 11.2,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            b.MouseEnter += (s, e) => b.Background = LinkHoverBrush;
            b.MouseLeave += (s, e) => b.Background = LinkNormalBrush;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (onClick != null) onClick(); };
            return b;
        }
    }

    // Authentic Windows 11 system tray overflow bridge:
    // - Pure UIA InvokePattern on [SystemTrayIcon] "显示隐藏的图标" (zero Space key -> never launches 1st app)
    // - Keeps native bottom taskbar 100% invisible (Alpha=0 + click-through)
    // - Hardware VSync (DwmFlush + Stopwatch + SWP_ASYNCWINDOWPOS) smooth slide-down & slide-up animations!
    static class NativeTrayOverflowBridge
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const uint LWA_ALPHA = 0x00000002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;

        private static readonly object _sync = new object();
        private static int _sessionGen = 0;
        private static bool _bridgeActive = false;
        private static volatile bool _logicallyOpen = false;
        private static int _savedTrayExStyle = 0;
        private static bool _hasSavedTrayStyle = false;
        private static IntPtr _prevExternalHwnd = IntPtr.Zero;
        private static DateTime _lastDismissedUtc = DateTime.MinValue;
        private static DateTime _lastTriggerUtc = DateTime.MinValue;

        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        public static bool IsBridgeActive
        {
            get { lock (_sync) return _bridgeActive; }
        }

        public static bool IsOverflowOpenOrSameClickClosed()
        {
            if (_logicallyOpen)
            {
                IntPtr ov = DockWin32.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
                if (ov != IntPtr.Zero && DockWin32.IsWindowVisible(ov)) return true;
                _logicallyOpen = false;
            }
            IntPtr ov2 = DockWin32.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
            if (ov2 != IntPtr.Zero && DockWin32.IsWindowVisible(ov2)) return true;
            return (DateTime.UtcNow - _lastDismissedUtc).TotalMilliseconds < 90;
        }

        public static void RestoreTrayStyleIfNeeded()
        {
            lock (_sync)
            {
                if (!_hasSavedTrayStyle) return;
                IntPtr tray = DockWin32.FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero)
                {
                    try
                    {
                        SetLayeredWindowAttributes(tray, 0, 255, LWA_ALPHA);
                        DockWin32.SetWindowLong(tray, GWL_EXSTYLE, _savedTrayExStyle);
                    }
                    catch { }
                }
                _hasSavedTrayStyle = false;
                _bridgeActive = false;
                _logicallyOpen = false;
            }
        }

        public static void DismissWithSlideUp(IntPtr fallbackFocusHwnd)
        {
            int gen = Interlocked.Increment(ref _sessionGen);
            _logicallyOpen = false;
            _lastDismissedUtc = DateTime.UtcNow;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    IntPtr ov = DockWin32.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
                    if (ov != IntPtr.Zero && DockWin32.IsWindowVisible(ov))
                    {
                        AnimateOverflowSlideUpSeamless(ov, fallbackFocusHwnd);
                    }
                }
                catch { }
                finally
                {
                    if (Volatile.Read(ref _sessionGen) == gen)
                        CleanupAndHideTray();
                }
            });
        }

        private static void AnimateOverflowSlideUpSeamless(IntPtr ov, IntPtr fallbackFocusHwnd)
        {
            IntPtr focusTarget = fallbackFocusHwnd != IntPtr.Zero ? fallbackFocusHwnd : _prevExternalHwnd;
            if (focusTarget == IntPtr.Zero || !DockWin32.IsWindowVisible(focusTarget))
                focusTarget = DockWin32.FindWindow("Progman", null);

            DockWin32.RECT r;
            if (!DockWin32.GetWindowRect(ov, out r))
            {
                DismissOverflowViaLightDismiss(ov, focusTarget);
                return;
            }

            int startX = r.Left;
            int startY = r.Top;
            const double durationMs = 95.0;
            const double travelPx = 22.0;
            bool dismissSent = false;

            var sw = Stopwatch.StartNew();
            while (true)
            {
                double t = sw.Elapsed.TotalMilliseconds / durationMs;
                // Trigger Light-Dismiss mid-flight (at ~55%) so window disappears smoothly IN MOTION with zero mid-air pause!
                if (!dismissSent && t >= 0.55)
                {
                    dismissSent = true;
                    if (focusTarget != IntPtr.Zero) TopBarNative.SetForegroundWindow(focusTarget);
                }
                if (t >= 1.0 || !DockWin32.IsWindowVisible(ov)) break;
                double ease = t * t;
                int y = startY - (int)Math.Round(travelPx * ease);
                TopBarNative.SetWindowPos(ov, (IntPtr)(-1), startX, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
                DwmFlush();
            }

            if (DockWin32.IsWindowVisible(ov))
                DismissOverflowViaLightDismiss(ov, focusTarget);
        }

        private static void DismissOverflowViaLightDismiss(IntPtr ov, IntPtr fallbackFocusHwnd)
        {
            try
            {
                // Native Light-Dismiss: returning focus to previous app or desktop cleanly resets Explorer's state machine!
                IntPtr target = fallbackFocusHwnd != IntPtr.Zero ? fallbackFocusHwnd : _prevExternalHwnd;
                if (target == IntPtr.Zero || !DockWin32.IsWindowVisible(target))
                    target = DockWin32.FindWindow("Progman", null);
                if (target != IntPtr.Zero)
                    TopBarNative.SetForegroundWindow(target);

                for (int i = 0; i < 12; i++)
                {
                    if (!DockWin32.IsWindowVisible(ov)) return;
                    Thread.Sleep(15);
                }
                // Fallback: Esc directly on overflow window
                TopBarNative.SetForegroundWindow(ov);
                Thread.Sleep(15);
                DockWin32.keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                DockWin32.keybd_event(0x1B, 0, DockWin32.KEYEVENTF_KEYUP, UIntPtr.Zero);
                for (int i = 0; i < 10; i++)
                {
                    if (!DockWin32.IsWindowVisible(ov)) return;
                    Thread.Sleep(15);
                }
                IntPtr tray = DockWin32.FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero && DockWin32.IsWindowVisible(ov))
                    TryInvokeShowHiddenIconsButton(tray);
            }
            catch { }
        }

        public static void OpenAtTopAnchor(int anchorCenterPx, int anchorBottomPx, int screenRightPx, int screenLeftPx, IntPtr prevExternalHwnd)
        {
            if ((DateTime.UtcNow - _lastTriggerUtc).TotalMilliseconds < 65) return;
            _lastTriggerUtc = DateTime.UtcNow;

            int myGen = Interlocked.Increment(ref _sessionGen);
            _prevExternalHwnd = prevExternalHwnd;
            _logicallyOpen = true;
            lock (_sync) _bridgeActive = true;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    IntPtr tray = DockWin32.FindWindow("Shell_TrayWnd", null);
                    if (tray == IntPtr.Zero) { CleanupAndHideTray(); return; }

                    DockWin32.SuspendTaskbarHiding(TimeSpan.FromSeconds(10));

                    lock (_sync)
                    {
                        if (!_hasSavedTrayStyle)
                        {
                            _savedTrayExStyle = DockWin32.GetWindowLong(tray, GWL_EXSTYLE);
                            _hasSavedTrayStyle = true;
                        }
                        DockWin32.SetWindowLong(tray, GWL_EXSTYLE, _savedTrayExStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT);
                        SetLayeredWindowAttributes(tray, 0, 0, LWA_ALPHA);
                    }

                    if (!DockWin32.IsWindowVisible(tray))
                        DockWin32.ShowWindow(tray, DockWin32.SW_SHOW);

                    // CRITICAL FIX: Auto-hidden Win11 taskbar sits off-screen at y=1065 with btnCount=0 until Win+B wakes its XAML UIA tree!
                    // We send ONLY Win+B (NEVER Space -> zero accidental app launches!) while tray is 100% invisible (Alpha=0).
                    TopBarNative.PressWinPlus(TopBarNative.VK_B);

                    bool invoked = false;
                    for (int attempt = 0; attempt < 16; attempt++)
                    {
                        if (Volatile.Read(ref _sessionGen) != myGen) return;
                        Thread.Sleep(attempt == 0 ? 35 : 28);
                        invoked = TryInvokeShowHiddenIconsButton(tray);
                        if (invoked) break;
                    }

                    if (!invoked || Volatile.Read(ref _sessionGen) != myGen)
                    {
                        if (Volatile.Read(ref _sessionGen) == myGen) CleanupAndHideTray();
                        return;
                    }

                    IntPtr ov = WaitForOverflowVisible(myGen, 24);
                    if ((ov == IntPtr.Zero || !DockWin32.IsWindowVisible(ov)) && Volatile.Read(ref _sessionGen) == myGen)
                    {
                        if (TryInvokeShowHiddenIconsButton(tray))
                            ov = WaitForOverflowVisible(myGen, 24);
                    }

                    if (ov == IntPtr.Zero || !DockWin32.IsWindowVisible(ov) || Volatile.Read(ref _sessionGen) != myGen)
                    {
                        if (Volatile.Read(ref _sessionGen) == myGen) CleanupAndHideTray();
                        return;
                    }

                    int targetX, targetY;
                    ComputeTargetPosition(ov, anchorCenterPx, anchorBottomPx, screenLeftPx, screenRightPx, out targetX, out targetY);
                    AnimateOverflowSlideDownVSync(ov, targetX, targetY);

                    DateTime start = DateTime.UtcNow;
                    int hiddenFrames = 0;
                    while ((DateTime.UtcNow - start).TotalSeconds < 90)
                    {
                        if (Volatile.Read(ref _sessionGen) != myGen) return;
                        Thread.Sleep(70);
                        DockWin32.SuspendTaskbarHiding(TimeSpan.FromSeconds(2));

                        bool ovVisible = DockWin32.IsWindowVisible(ov);
                        bool menuOpen = IsPopupMenuActive();

                        if (ovVisible)
                        {
                            hiddenFrames = 0;
                            DockWin32.RECT cur;
                            if (DockWin32.GetWindowRect(ov, out cur) && cur.Top > anchorBottomPx + 120)
                            {
                                ComputeTargetPosition(ov, anchorCenterPx, anchorBottomPx, screenLeftPx, screenRightPx, out targetX, out targetY);
                                TopBarNative.SetWindowPos(ov, (IntPtr)(-1), targetX, targetY, 0, 0, SWP_NOSIZE | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS);
                            }
                        }
                        else if (menuOpen)
                        {
                            hiddenFrames = 0;
                        }
                        else
                        {
                            hiddenFrames++;
                            if (hiddenFrames >= 2)
                            {
                                _logicallyOpen = false;
                                _lastDismissedUtc = DateTime.UtcNow;
                                break;
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (Volatile.Read(ref _sessionGen) == myGen)
                        CleanupAndHideTray();
                }
            });
        }

        private static IntPtr WaitForOverflowVisible(int myGen, int maxLoops)
        {
            for (int i = 0; i < maxLoops; i++)
            {
                if (Volatile.Read(ref _sessionGen) != myGen) return IntPtr.Zero;
                IntPtr ov = DockWin32.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
                if (ov != IntPtr.Zero && DockWin32.IsWindowVisible(ov)) return ov;
                Thread.Sleep(12);
            }
            return IntPtr.Zero;
        }

        private static bool TryInvokeShowHiddenIconsButton(IntPtr trayHwnd)
        {
            try
            {
                var root = AutomationElement.FromHandle(trayHwnd);
                if (root == null) return false;

                var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                var buttons = root.FindAll(TreeScope.Descendants, cond);
                AutomationElement target = null;
                foreach (AutomationElement b in buttons)
                {
                    string name = b.Current.Name ?? "";
                    string aid = b.Current.AutomationId ?? "";
                    if (name.IndexOf("显示隐藏的图标", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Show hidden icons", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        aid.IndexOf("ShowHiddenIcons", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        target = b;
                        break;
                    }
                }
                if (target == null) return false;

                object pat;
                if (target.TryGetCurrentPattern(InvokePattern.Pattern, out pat))
                {
                    ((InvokePattern)pat).Invoke();
                    return true;
                }
                if (target.TryGetCurrentPattern(TogglePattern.Pattern, out pat))
                {
                    ((TogglePattern)pat).Toggle();
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static void ComputeTargetPosition(IntPtr ov, int anchorCenterPx, int anchorBottomPx, int screenLeftPx, int screenRightPx, out int targetX, out int targetY)
        {
            DockWin32.RECT r;
            int w = 220;
            if (DockWin32.GetWindowRect(ov, out r))
                w = Math.Max(140, r.Right - r.Left);
            targetX = anchorCenterPx - (w / 2);
            if (targetX + w > screenRightPx - 12) targetX = screenRightPx - w - 12;
            if (targetX < screenLeftPx + 12) targetX = screenLeftPx + 12;
            targetY = anchorBottomPx + 6;
        }

        private static void AnimateOverflowSlideDownVSync(IntPtr ov, int targetX, int targetY)
        {
            // Place cleanly at top first (no WS_EX_LAYERED churn which causes XAML Island flicker/stutter!)
            const double durationMs = 135.0;
            const double travelPx = 22.0;
            TopBarNative.SetWindowPos(ov, (IntPtr)(-1), targetX, targetY - (int)travelPx, 0, 0, SWP_NOSIZE | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS);

            var sw = Stopwatch.StartNew();
            while (true)
            {
                double t = sw.Elapsed.TotalMilliseconds / durationMs;
                if (t >= 1.0) break;
                double ease = 1.0 - Math.Pow(1.0 - t, 3);
                int y = targetY - (int)Math.Round(travelPx * (1.0 - ease));
                TopBarNative.SetWindowPos(ov, (IntPtr)(-1), targetX, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
                DwmFlush();
            }
            TopBarNative.SetWindowPos(ov, (IntPtr)(-1), targetX, targetY, 0, 0, SWP_NOSIZE | SWP_SHOWWINDOW);
        }

        private static bool IsPopupMenuActive()
        {
            IntPtr fg = DockWin32.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                var sb = new StringBuilder(64);
                DockWin32.GetClassName(fg, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls == "#32768" || cls == "DropDown") return true;
            }
            IntPtr menuWnd = DockWin32.FindWindow("#32768", null);
            return menuWnd != IntPtr.Zero && DockWin32.IsWindowVisible(menuWnd);
        }

        private static void CleanupAndHideTray()
        {
            try
            {
                IntPtr tray = DockWin32.FindWindow("Shell_TrayWnd", null);
                // Clear lingering keyboard focus from Shell_TrayWnd so Windows never pops a ghost tooltip of the 1st tray app!
                if (tray != IntPtr.Zero && DockWin32.GetForegroundWindow() == tray)
                {
                    IntPtr target = _prevExternalHwnd;
                    if (target == IntPtr.Zero || !DockWin32.IsWindowVisible(target))
                        target = DockWin32.FindWindow("Progman", null);
                    if (target != IntPtr.Zero) TopBarNative.SetForegroundWindow(target);
                }
                if (tray != IntPtr.Zero)
                    DockWin32.ShowWindow(tray, DockWin32.SW_HIDE);
                RestoreTrayStyleIfNeeded();
            }
            catch
            {
                lock (_sync) _bridgeActive = false;
            }
        }
    }

    // Native Windows 11 Start / Search / Quick Settings toggle helper
    // Repositions ControlCenterWindow right underneath the top bar Wi-Fi icon!
    static class NativeShellPanelToggle
    {
        private static int _ccGen = 0;
        private static DateTime _lastStartClosedUtc = DateTime.MinValue;
        private static DateTime _lastSearchClosedUtc = DateTime.MinValue;
        private static DateTime _lastQuickSettingsClosedUtc = DateTime.MinValue;

        public static bool IsProcessForeground(string procName)
        {
            IntPtr fg = DockWin32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            DockWin32.GetWindowThreadProcessId(fg, out pid);
            if (pid == 0) return false;
            string exe = DockWin32.GetProcessExePath(pid);
            if (string.IsNullOrEmpty(exe)) return false;
            string pn = System.IO.Path.GetFileNameWithoutExtension(exe);
            return pn.Equals(procName, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsQuickSettingsForeground()
        {
            IntPtr cc = DockWin32.FindWindow("ControlCenterWindow", null);
            if (cc == IntPtr.Zero) return false;
            return DockWin32.GetForegroundWindow() == cc;
        }

        public static bool SnapshotStartOpen()
        {
            return IsProcessForeground("StartMenuExperienceHost") ||
                   (DateTime.UtcNow - _lastStartClosedUtc).TotalMilliseconds < 90;
        }

        public static bool SnapshotSearchOpen()
        {
            return IsProcessForeground("SearchHost") ||
                   (DateTime.UtcNow - _lastSearchClosedUtc).TotalMilliseconds < 90;
        }

        public static bool SnapshotQuickSettingsOpen()
        {
            return IsQuickSettingsForeground() ||
                   (DateTime.UtcNow - _lastQuickSettingsClosedUtc).TotalMilliseconds < 90;
        }

        public static void ToggleStart(bool wasOpenOnDown)
        {
            if (wasOpenOnDown)
            {
                _lastStartClosedUtc = DateTime.UtcNow;
                if (IsProcessForeground("StartMenuExperienceHost"))
                    TopBarNative.PressSingleWinKey();
                return;
            }
            TopBarNative.PressSingleWinKey();
        }

        public static void ToggleSearch(bool wasOpenOnDown)
        {
            if (wasOpenOnDown)
            {
                _lastSearchClosedUtc = DateTime.UtcNow;
                if (IsProcessForeground("SearchHost"))
                {
                    DockWin32.keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                    DockWin32.keybd_event(0x1B, 0, DockWin32.KEYEVENTF_KEYUP, UIntPtr.Zero);
                }
                return;
            }
            TopBarNative.PressWinPlus(TopBarNative.VK_S);
        }

        public static void ToggleNativeQuickSettingsAtTop(bool wasOpenOnDown, int anchorCenterPx, int anchorBottomPx, int screenLeftPx, int screenRightPx, double dpiScale)
        {
            int gen = Interlocked.Increment(ref _ccGen);

            if (wasOpenOnDown)
            {
                _lastQuickSettingsClosedUtc = DateTime.UtcNow;
                if (IsQuickSettingsForeground())
                {
                    DockWin32.keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                    DockWin32.keybd_event(0x1B, 0, DockWin32.KEYEVENTF_KEYUP, UIntPtr.Zero);
                }
                return;
            }

            // IMPORTANT: Do NOT resize/move ControlCenterWindow (ShellHost.exe hardcodes its XAML layout;
            // forcing SetWindowPos on it wedges ShellHost until restarted). Open natively via Win+A while keeping bottom taskbar hidden!
            TopBarNative.PressWinPlus(TopBarNative.VK_A);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    for (int i = 0; i < 6; i++)
                    {
                        if (Volatile.Read(ref _ccGen) != gen) return;
                        Thread.Sleep(65);
                        HideNativeTaskbarIfNotBridged();
                    }
                }
                catch { }
            });
        }

        public static void RestoreQuickSettingsRectIfNeeded()
        {
        }

        private static void HideNativeTaskbarIfNotBridged()
        {
            if (NativeTrayOverflowBridge.IsBridgeActive) return;
            IntPtr tray = DockWin32.FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero && DockWin32.IsWindowVisible(tray))
                DockWin32.ShowWindow(tray, DockWin32.SW_HIDE);
        }
    }

    // 1. Volume flyout
    sealed class TopBarVolumeFlyout : TopBarAnimatedFlyout
    {
        private readonly SystemAudioHelper _audio;
        private readonly Action _onVolumeChanged;
        private readonly Slider _slider;
        private readonly TextBlock _pctLabel;
        private readonly TextBlock _muteBtnText;
        private bool _updatingUi;

        public TopBarVolumeFlyout(SystemAudioHelper audio, Action onVolumeChanged)
        {
            _audio = audio;
            _onVolumeChanged = onVolumeChanged;

            var stack = new StackPanel();

            var topRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var muteBtn = new Border
            {
                Background = FreezeBrush(MediaColor.FromArgb(36, 255, 255, 255)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Cursor = Cursors.Hand
            };
            _muteBtnText = new TextBlock
            {
                Text = "一键静音",
                Foreground = Brushes.White,
                FontSize = 11.5,
                FontFamily = UiFont
            };
            muteBtn.Child = _muteBtnText;
            muteBtn.MouseLeftButtonUp += (s, e) =>
            {
                _audio.ToggleMute();
                SyncFromSystem();
                if (_onVolumeChanged != null) _onVolumeChanged();
            };
            Grid.SetColumn(muteBtn, 0);
            topRow.Children.Add(muteBtn);

            _pctLabel = new TextBlock
            {
                Text = "50%",
                Foreground = FreezeBrush(MediaColor.FromRgb(135, 212, 255)),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = UiFont
            };
            Grid.SetColumn(_pctLabel, 2);
            topRow.Children.Add(_pctLabel);
            stack.Children.Add(topRow);

            _slider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = 50,
                IsMoveToPointEnabled = true,
                TickFrequency = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 10)
            };
            _slider.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int v = (int)Math.Round(_slider.Value);
                _audio.SetPercent(v);
                _pctLabel.Text = v + "%";
                _muteBtnText.Text = v == 0 ? "已静音" : "一键静音";
                if (_onVolumeChanged != null) _onVolumeChanged();
            };
            stack.Children.Add(_slider);

            stack.Children.Add(CreateActionLink("打开声音与音量合成器 ↗", () =>
            {
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true }); } catch { }
            }));

            InitializeGlassShell(246, stack);
        }

        public void SyncFromSystem()
        {
            int pct; bool muted;
            if (_audio.TryRead(out pct, out muted))
            {
                _updatingUi = true;
                _slider.Value = pct;
                _pctLabel.Text = muted ? "静音" : (pct + "%");
                _muteBtnText.Text = muted ? "取消静音" : "一键静音";
                _updatingUi = false;
            }
        }

        public void ShowAt(double leftDip, double topDip)
        {
            SyncFromSystem();
            ShowExpandedAt(leftDip, topDip);
        }
    }

    // 2. Power, Battery & Brightness flyout
    sealed class TopBarPowerFlyout : TopBarAnimatedFlyout
    {
        private static readonly Guid ModeEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private static readonly Guid ModeBalanced = Guid.Empty;
        private static readonly Guid ModePerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        private static readonly Brush ActivePillBg = FreezeBrush(MediaColor.FromArgb(88, 66, 172, 255));
        private static readonly Brush ActivePillRim = FreezeBrush(MediaColor.FromArgb(180, 140, 220, 255));
        private static readonly Brush IdlePillBg = FreezeBrush(MediaColor.FromArgb(24, 255, 255, 255));
        private static readonly Brush BarGreen = FreezeBrush(MediaColor.FromRgb(74, 222, 128));
        private static readonly Brush BarBlue = FreezeBrush(MediaColor.FromRgb(96, 195, 255));
        private static readonly Brush BarRed = FreezeBrush(MediaColor.FromRgb(248, 113, 113));

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

        private readonly TextBlock _batPctTitle;
        private readonly TextBlock _batDetail;
        private readonly Border _batBarFill;
        private readonly Slider _brightSlider;
        private readonly TextBlock _brightLabel;
        private readonly StackPanel _brightSection;
        private readonly Border _btnEff;
        private readonly Border _btnBal;
        private readonly Border _btnPerf;
        private bool _updatingUi;
        private DateTime _lastBrightWrite = DateTime.MinValue;

        public TopBarPowerFlyout()
        {
            var root = new StackPanel();

            var topRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _batDetail = new TextBlock
            {
                Text = "电源状态",
                Foreground = FreezeBrush(MediaColor.FromArgb(200, 215, 226, 245)),
                FontFamily = UiFont,
                FontSize = 11.8,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_batDetail, 0);
            topRow.Children.Add(_batDetail);

            _batPctTitle = new TextBlock
            {
                Text = "100%",
                Foreground = BarGreen,
                FontFamily = UiFont,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold
            };
            Grid.SetColumn(_batPctTitle, 1);
            topRow.Children.Add(_batPctTitle);
            root.Children.Add(topRow);

            var barTrack = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = FreezeBrush(MediaColor.FromArgb(35, 255, 255, 255)),
                Margin = new Thickness(0, 0, 0, 12)
            };
            _batBarFill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(3),
                Background = BarGreen,
                Width = 220
            };
            barTrack.Child = _batBarFill;
            root.Children.Add(barTrack);

            _brightSection = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var brRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            brRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            brRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            brRow.Children.Add(new TextBlock
            {
                Text = "屏幕亮度",
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 11.8
            });
            _brightLabel = new TextBlock
            {
                Text = "60%",
                Foreground = FreezeBrush(MediaColor.FromRgb(253, 224, 118)),
                FontFamily = UiFont,
                FontSize = 11.8,
                FontWeight = FontWeights.SemiBold
            };
            Grid.SetColumn(_brightLabel, 1);
            brRow.Children.Add(_brightLabel);
            _brightSection.Children.Add(brRow);

            _brightSlider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = 60,
                IsMoveToPointEnabled = true,
                TickFrequency = 2
            };
            _brightSlider.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int v = (int)Math.Round(_brightSlider.Value);
                _brightLabel.Text = v + "%";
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
            _brightSection.Children.Add(_brightSlider);
            root.Children.Add(_brightSection);

            root.Children.Add(new TextBlock
            {
                Text = "电源模式",
                Foreground = FreezeBrush(MediaColor.FromArgb(190, 210, 222, 240)),
                FontFamily = UiFont,
                FontSize = 11.2,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var modeGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _btnEff = CreateModePill("最佳能效", () => ApplyPowerMode(ModeEfficiency));
            _btnBal = CreateModePill("平衡", () => ApplyPowerMode(ModeBalanced));
            _btnPerf = CreateModePill("最佳性能", () => ApplyPowerMode(ModePerformance));
            Grid.SetColumn(_btnEff, 0);
            Grid.SetColumn(_btnBal, 2);
            Grid.SetColumn(_btnPerf, 4);
            modeGrid.Children.Add(_btnEff);
            modeGrid.Children.Add(_btnBal);
            modeGrid.Children.Add(_btnPerf);
            root.Children.Add(modeGrid);

            var footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pwrSettings = CreateActionLink("电池设置 ↗", () =>
            {
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:powersleep") { UseShellExecute = true }); } catch { }
            });
            Grid.SetColumn(pwrSettings, 0);
            footer.Children.Add(pwrSettings);

            var btSettings = CreateActionLink("蓝牙与设备 ↗", () =>
            {
                CollapseAnimated();
                try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
            });
            Grid.SetColumn(btSettings, 2);
            footer.Children.Add(btSettings);
            root.Children.Add(footer);

            InitializeGlassShell(266, root);
        }

        private static Border CreateModePill(string label, Action onClick)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(4, 5, 4, 5),
                Cursor = Cursors.Hand,
                Background = IdlePillBg,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = label,
                    Foreground = Brushes.White,
                    FontFamily = UiFont,
                    FontSize = 11.2,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private void ApplyPowerMode(Guid mode)
        {
            try { PowerSetActiveOverlayScheme(mode); } catch { }
            UpdatePowerModeHighlight();
        }

        private void UpdatePowerModeHighlight()
        {
            Guid cur = ModeBalanced;
            try { PowerGetEffectiveOverlayScheme(out cur); } catch { }

            StyleModePill(_btnEff, cur == ModeEfficiency);
            StyleModePill(_btnBal, cur == ModeBalanced || (cur != ModeEfficiency && cur != ModePerformance));
            StyleModePill(_btnPerf, cur == ModePerformance);
        }

        private static void StyleModePill(Border pill, bool active)
        {
            pill.Background = active ? ActivePillBg : IdlePillBg;
            pill.BorderBrush = active ? ActivePillRim : Brushes.Transparent;
        }

        public void ShowAt(double leftDip, double topDip)
        {
            SyncStatus();
            ShowExpandedAt(leftDip, topDip);
        }

        private void SyncStatus()
        {
            try
            {
                var ps = Forms.SystemInformation.PowerStatus;
                int pct = Math.Max(0, Math.Min(100, (int)Math.Round(ps.BatteryLifePercent * 100f)));
                bool plugged = ps.PowerLineStatus == Forms.PowerLineStatus.Online;
                _batPctTitle.Text = pct + "%";
                _batBarFill.Width = Math.Max(6, 224.0 * (pct / 100.0));
                _batBarFill.Background = (pct <= 18 && !plugged) ? BarRed : (plugged ? BarGreen : BarBlue);

                string extra = "";
                if (!plugged && ps.BatteryLifeRemaining > 0)
                {
                    var ts = TimeSpan.FromSeconds(ps.BatteryLifeRemaining);
                    extra = string.Format(" · 约剩 {0}h {1}m", (int)ts.TotalHours, ts.Minutes);
                }
                _batDetail.Text = (plugged ? "已接通电源" : "电池供电") + extra;
            }
            catch { }

            UpdatePowerModeHighlight();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                int br;
                bool ok = ControlCenterSystemHelper.TryReadWmiBrightness(out br);
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (ok)
                    {
                        _brightSection.Visibility = Visibility.Visible;
                        _updatingUi = true;
                        _brightSlider.Value = br;
                        _brightLabel.Text = br + "%";
                        _updatingUi = false;
                    }
                    else
                    {
                        _brightSection.Visibility = Visibility.Collapsed;
                    }
                }), DispatcherPriority.Normal);
            });
        }
    }

    // 3. Calendar & Clock flyout
    sealed class TopBarCalendarFlyout : TopBarAnimatedFlyout
    {
        private static readonly Brush TodayBg = FreezeBrush(MediaColor.FromRgb(56, 178, 255));
        private static readonly Brush InMonthFg = FreezeBrush(MediaColor.FromArgb(235, 240, 246, 255));
        private static readonly Brush OutMonthFg = FreezeBrush(MediaColor.FromArgb(80, 190, 205, 230));
        private static readonly Brush NavBtnBg = FreezeBrush(MediaColor.FromArgb(24, 255, 255, 255));

        private readonly TextBlock _bigTime;
        private readonly TextBlock _bigDate;
        private readonly TextBlock _monthTitle;
        private readonly Grid _daysGrid;
        private readonly DispatcherTimer _tickTimer;
        private DateTime _viewMonth;

        public TopBarCalendarFlyout()
        {
            _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

            var root = new StackPanel();

            _bigTime = new TextBlock
            {
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 26,
                FontWeight = FontWeights.Light
            };
            _bigDate = new TextBlock
            {
                Foreground = FreezeBrush(MediaColor.FromArgb(185, 200, 218, 245)),
                FontFamily = UiFont,
                FontSize = 11.8,
                Margin = new Thickness(0, 1, 0, 10)
            };
            root.Children.Add(_bigTime);
            root.Children.Add(_bigDate);

            var nav = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _monthTitle = new TextBlock
            {
                Foreground = Brushes.White,
                FontFamily = UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_monthTitle, 0);
            nav.Children.Add(_monthTitle);

            var prevBtn = CreateNavBtn("‹", () => { _viewMonth = _viewMonth.AddMonths(-1); RenderMonth(); });
            var todayBtn = CreateNavBtn("今", () => { _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); RenderMonth(); });
            var nextBtn = CreateNavBtn("›", () => { _viewMonth = _viewMonth.AddMonths(1); RenderMonth(); });
            Grid.SetColumn(prevBtn, 1);
            Grid.SetColumn(todayBtn, 2);
            Grid.SetColumn(nextBtn, 3);
            nav.Children.Add(prevBtn);
            nav.Children.Add(todayBtn);
            nav.Children.Add(nextBtn);
            root.Children.Add(nav);

            var wkGrid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            string[] wks = { "一", "二", "三", "四", "五", "六", "日" };
            var wkBrush = FreezeBrush(MediaColor.FromArgb(145, 200, 212, 235));
            for (int c = 0; c < 7; c++)
            {
                wkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var tb = new TextBlock
                {
                    Text = wks[c],
                    Foreground = wkBrush,
                    FontFamily = UiFont,
                    FontSize = 10.8,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                Grid.SetColumn(tb, c);
                wkGrid.Children.Add(tb);
            }
            root.Children.Add(wkGrid);

            _daysGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            for (int c = 0; c < 7; c++) _daysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < 6; r++) _daysGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
            root.Children.Add(_daysGrid);

            root.Children.Add(CreateActionLink("打开系统通知中心 (Win+N) ↗", () =>
            {
                CollapseAnimated();
                TopBarNative.PressWinPlus(TopBarNative.VK_N);
            }));

            InitializeGlassShell(274, root);

            _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tickTimer.Tick += (s, e) => UpdateBigClock();
        }

        public override void CollapseAnimated()
        {
            _tickTimer.Stop();
            base.CollapseAnimated();
        }

        private static Border CreateNavBtn(string text, Action onClick)
        {
            var b = new Border
            {
                Width = 24,
                Height = 22,
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(2, 0, 0, 0),
                Background = NavBtnBg,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = Brushes.White,
                    FontFamily = UiFont,
                    FontSize = 11.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        public void ShowAt(double leftDip, double topDip)
        {
            _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            UpdateBigClock();
            RenderMonth();
            ShowExpandedAt(leftDip, topDip);
            _tickTimer.Start();
        }

        private void UpdateBigClock()
        {
            var now = DateTime.Now;
            string[] wk = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
            _bigTime.Text = now.ToString("HH:mm:ss");
            _bigDate.Text = string.Format("{0}年{1}月{2}日 · {3}", now.Year, now.Month, now.Day, wk[(int)now.DayOfWeek]);
        }

        private void RenderMonth()
        {
            _monthTitle.Text = string.Format("{0}年 {1}月", _viewMonth.Year, _viewMonth.Month);
            _daysGrid.Children.Clear();

            int offset = ((int)_viewMonth.DayOfWeek + 6) % 7;
            DateTime start = _viewMonth.AddDays(-offset);
            DateTime today = DateTime.Today;

            for (int i = 0; i < 42; i++)
            {
                DateTime d = start.AddDays(i);
                bool inMonth = d.Month == _viewMonth.Month;
                bool isToday = d == today;

                var cell = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = isToday ? TodayBg : Brushes.Transparent,
                    Child = new TextBlock
                    {
                        Text = d.Day.ToString(CultureInfo.InvariantCulture),
                        FontFamily = UiFont,
                        FontSize = 11.5,
                        FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = isToday ? Brushes.White : (inMonth ? InMonthFg : OutMonthFg)
                    }
                };
                Grid.SetRow(cell, i / 7);
                Grid.SetColumn(cell, i % 7);
                _daysGrid.Children.Add(cell);
            }
        }
    }
}
