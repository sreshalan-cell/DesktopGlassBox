<div align="center">

# DesktopGlassBox

**An ultra-lightweight, single-executable, zero-dependency Windows 11 minimalist glass desktop shell**

Full-Screen Frosted Launchpad · Floating Liquid-Glass Dock · Zero-Reserve Smart Top Bar & Control Center

[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D4?style=flat-square)](https://www.microsoft.com/windows)
[![Runtime](https://img.shields.io/badge/Runtime-.NET%204.8%20Built--in-512BD4?style=flat-square)](#requirements)
[![Size](https://img.shields.io/badge/Single%20EXE-~235%20KB-22C55E?style=flat-square)](#features)
[![Memory](https://img.shields.io/badge/Idle%20RAM-~3.5--8%20MB-38BDF8?style=flat-square)](#features)
[![License](https://img.shields.io/badge/License-MIT-F59E0B?style=flat-square)](./LICENSE)

[简体中文](./README.md) | **English**

</div>

---

## Overview

**DesktopGlassBox** is a minimalist Windows 11 desktop customization suite built exclusively with built-in `.NET Framework 4.8 + WPF + Win32`.  
With no Electron, WebView2, or Chromium overhead, all five C# modules compile into a single **`~235 KB`** native `.exe` using only **`~3.5–8 MB`** idle private memory. It **never moves or alters your original desktop files**, and every system tweak is **100% one-click reversible**.

---

## Features

- **Full-Screen Frosted Launchpad (`F4`)**:
  - 4-column free-slot grid with drag-and-drop reordering, 1-to-1 swapping, and custom groups saved locally in `groups.txt`.
  - **Customizable Sizing**: Built-in global scale control (`70%–135%`, presets + slider + `Ctrl + Wheel` / `Ctrl + 0`) plus per-basket row customization (`Auto` or `1–8` rows via hover `−`/`+` steppers or `···` menu, with occupied-row safety guard).
  - Toggle native Windows desktop icons with `Shift + F4` without moving any actual files.
  - Animations automatically adapt to your monitor's native refresh rate (60Hz / 120Hz / 144Hz / 180Hz+).
- **Floating Liquid-Glass Bottom Dock**:
  - Frameless floating icons with etched vertical dividers and full native taskbar replacement (`IntelliHide` / Always Visible / Auto-Hide).
  - Pure GPU-transform Gaussian wave magnification, left-button drag immunity, and strict full-`.exe`-path app grouping (with wrapper launcher fallback for Squirrel apps like Discord).
  - **Precise Multi-Window Management**: Left-clicking a multi-window app opens a frosted-glass window picker with live titles, active/minimized indicators, and per-window close (`×`) buttons; mouse-wheel quick-switching and dynamic right-click window lists are built in.
- **Zero-Reserve Smart Top Bar & Control Center**:
  - Default `IntelliHide` frees 100% of screen working area; top-edge hover reveals the status bar with adaptive contrast backing.
  - Full Control Center featuring native Win32 brightness (`\\.\LCD` / `powrprof.dll`, zero WMI), volume, Wi-Fi, Bluetooth, and power controls, plus a seamless bridge to Windows 11's native system tray overflow flyout.
- **Safety & Reliability**:
  - **`SafeLaunch` De-elevation**: Even when running elevated to manage admin windows, apps launched from the Dock or Launchpad are cleanly spawned at standard user privileges via `explorer.exe`.
  - **Modern Standby (S0ix) Self-Recovery**: Pauses timers/rendering during display-off and sleep, and performs seamless hot-relaunch recovery after extended standby to prevent WPF D3D9 device-lost glitches.
  - **100% Reversible**: Run `还原原生桌面.ps1` anytime to remove autostart tasks and restore the native taskbar and desktop icons.

---

## Requirements

- **OS**: Windows 11 x64
- **Runtime**: Built-in Windows `.NET Framework 4.8` (no external SDK or runtime installation needed)

---

## Quick Start

### Option 1: Download from Releases (Recommended)
1. Download the latest `DesktopGlassBox-v*.zip` from **[Releases](../../releases)** and extract it to a permanent folder.
2. Right-click `启用管理员免弹窗自启.ps1` → **Run with PowerShell** to register a standard UAC-free elevated logon task and launch immediately.
3. Or double-click `DesktopGlassBox.exe` directly for a quick non-elevated trial.

### Option 2: Build from Source in 1 Second (Zero External Tools)
Uses Windows' built-in `.NET 4.8 csc.exe` — no Visual Studio or .NET SDK required:

```powershell
git clone https://github.com/sreshalan-cell/DesktopGlassBox.git
cd DesktopGlassBox
.\build.ps1
```

---

## Shortcuts & Controls

| Action | Behavior |
| :--- | :--- |
| `F4` | Toggle Full-Screen Launchpad |
| `Shift + F4` | Toggle Native Desktop Icons |
| `Ctrl + Wheel` / `Ctrl + 0` (in Launchpad) | Live scale Launchpad (`70%–135%`) / reset to `100%` |
| Hover Basket `−` / `+` or `···` Menu | Adjust individual basket row count (`Auto` / `1–8` rows) |
| Left-Click Dock Icon (1 window) | Focus / Restore / Minimize |
| Left-Click Dock Icon (2+ windows) | Open Frosted-Glass Window Picker (click to focus, `×` to close individually) |
| Mouse Wheel on Multi-Window Dock Icon | Cycle through that app's open windows |
| Mouse Wheel on Task View Icon | Switch Windows Virtual Desktops |
| Right-Click Dock 9-Square / Top Bar | Configure hide modes, refresh/reset renderer, or safely exit |

---

## License

Released under the [MIT License](./LICENSE).
