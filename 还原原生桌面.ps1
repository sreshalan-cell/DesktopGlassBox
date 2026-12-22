# 一键还原原生桌面脚本（完全可逆，自动走官方 UAC 提权以兼容管理员态进程与计划任务）
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$pr = New-Object Security.Principal.WindowsPrincipal($id)
if (-not $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $escaped = $PSCommandPath.Replace("'", "''")
    $cmd = "& '$escaped'"
    $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))
    Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand", $enc)
    exit 0
}

# 1. 停止 DesktopGlassBox 并取消开机自启（兼容注册表与管理员计划任务）
Stop-Process -Name DesktopGlassBox -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 350
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "DesktopGlassBox" -ErrorAction SilentlyContinue
schtasks /Delete /TN "DesktopGlassBox_AutoStart" /F 2>$null | Out-Null

# 2. 恢复原生桌面图标显示
$regPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"
$cur = (Get-ItemProperty $regPath -Name HideIcons -ErrorAction SilentlyContinue).HideIcons
if ($cur -eq 1) {
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class DesktopRestore {
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    public static void Toggle() {
        IntPtr defView = IntPtr.Zero;
        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero) defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView == IntPtr.Zero) {
            EnumWindows((h, l) => {
                IntPtr p = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (p != IntPtr.Zero) { defView = p; return false; }
                return true;
            }, IntPtr.Zero);
        }
        if (defView != IntPtr.Zero) SendMessage(defView, 0x0111, (IntPtr)0x7402, IntPtr.Zero);
    }
}
"@
    [DesktopRestore]::Toggle()
}
# 3. 恢复原生任务栏常驻（关闭自动隐藏）
try {
    $srPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3"
    $srVal = (Get-ItemProperty -Path $srPath -ErrorAction SilentlyContinue).Settings
    if ($srVal -and $srVal.Length -gt 8) {
        $srVal[8] = 2
        Set-ItemProperty -Path $srPath -Name Settings -Value $srVal
    }
} catch {}
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class TaskbarRestore {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct APPBARDATA {
        public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam;
    }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int idx);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int idx, int val);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA abd);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    public static void DisableAutoHide() {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero) {
            int ex = GetWindowLong(tray, -20);
            SetLayeredWindowAttributes(tray, 0, 255, 2);
            SetWindowLong(tray, -20, ex & ~(0x80000 | 0x20));
            ShowWindow(tray, 5);
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)), hWnd = tray, lParam = IntPtr.Zero };
            SHAppBarMessage(0x0000000A, ref abd);
        }
        IntPtr sec = IntPtr.Zero;
        while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) {
            ShowWindow(sec, 5);
        }
        // Reset primary screen workarea top edge in case TopBar AppBar was forcefully killed
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        RECT wa = new RECT { L = screen.Bounds.Left, T = screen.Bounds.Top, R = screen.Bounds.Right, B = screen.WorkingArea.Bottom };
        SystemParametersInfo(0x002F, 0, ref wa, 0x0002);
    }
}
"@ -ReferencedAssemblies System.Windows.Forms
[TaskbarRestore]::DisableAutoHide()

Write-Host "已恢复原生桌面图标显示、任务栏常驻，并关闭收纳篮与 Dock 开机自启。" -ForegroundColor Green
