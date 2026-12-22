<div align="center">

# DesktopGlassBox

**极轻、单文件、零重型依赖的 Windows 11 极简玻璃桌面美化套件**

全屏毛玻璃分组收纳篮 · 底部悬浮液态玻璃 Dock · 顶部零留白智能状态栏与控制中心

[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D4?style=flat-square)](https://www.microsoft.com/windows)
[![Runtime](https://img.shields.io/badge/Runtime-.NET%204.8%20Built--in-512BD4?style=flat-square)](#系统要求)
[![Size](https://img.shields.io/badge/Single%20EXE-~223%20KB-22C55E?style=flat-square)](#核心特性)
[![Memory](https://img.shields.io/badge/Idle%20RAM-~3.5--8%20MB-38BDF8?style=flat-square)](#核心特性)
[![License](https://img.shields.io/badge/License-MIT-F59E0B?style=flat-square)](./LICENSE)

**简体中文** | [English](./README_EN.md)

</div>

---

## 项目简介

**DesktopGlassBox** 是一个完全基于 Windows 系统内置 `.NET Framework 4.8 + WPF + Win32` 打造的极简桌面壳层美化工具。  
它拒绝 Electron / WebView2 / Chromium 等重型框架，全部源码联合编译后仅为单个约 **`223 KB`** 的原生 `.exe`，稳态独占内存约 **`3.5–8 MB`**，同时严守 **「绝不搬动桌面原文件、所有系统修改 100% 一键可逆」** 的安全原则。

> 💡 **预览截图区**：上传 `docs/preview.png` 后可在此展示你的桌面实拍图。
> <!-- ![DesktopGlassBox Preview](./docs/preview.png) -->

---

## 核心特性

### 1. 全屏毛玻璃分组收纳篮（Launchpad）
- **`F4` 随时呼出**：4 列自由网格布局，支持空槽拖拽、1 对 1 自由互换与自定义分组。
- **`Shift + F4` 显隐原生桌面图标**：一键隐藏杂乱的桌面原图标，同时**绝不移动、不改名、不删除**任何原文件（分组映射仅记录在本地 `groups.txt`）。
- **高刷 GPU 动画**：自动对齐显示器原生刷新率（支持 60Hz / 120Hz / 144Hz / 180Hz+）。

### 2. 底部液态玻璃无框悬浮 Dock
- **无框悬浮美学**：纯图标悬浮 + 柔和蚀刻竖线分隔，彻底隐藏原生任务栏防止双栏打架，支持智能避让（`IntelliHide`）/ 始终常驻 / 始终自动隐藏。
- **高斯波浪放大**：纯 GPU `Transform` 驱动的丝滑放大动效，零布局抖动；左键拖拽窗口时自动免疫误触。
- **精准多窗口管理**：
  - 单窗口程序：左键一键置顶 / 最小化。
  - 多窗口程序（≥ 2 个窗口）：左键弹出**毛玻璃窗口选择器**（支持查看完整标题、前台/最小化状态、单独关闭 `×`），同时支持**图标上滚轮快捷切窗**与**右键动态窗口列表**。
- **严格全路径分组隔离**：按 `.exe` 完整路径区分应用（独立区分内置浏览器与系统 Chrome），同时兼容 Squirrel 等套壳启动器（如 Discord）。

### 3. 顶部零留白智能状态栏 + 全功能控制中心 + 原生托盘桥
- **默认零留白释放满屏工作区**：顶边停靠自动滑出并切换高对比底衬，全按键贴边热区无盲点。
- **内置全功能控制中心**：原生 Win32 亮度调节（无 WMI 依赖）、音量、Wi-Fi、蓝牙、电源计划、焦点助手与快捷入口。
- **原生后台溢出托盘无缝桥接**：点击顶栏托盘键直接唤出 Windows 11 原生系统托盘溢出面板，点击空白处平滑收起。

### 4. 安全与稳定性保障
- **`SafeLaunch` 防提权污染**：即使本程序以管理员权限运行（用于平滑切换管理员窗口），通过 Dock 或收纳篮启动的普通软件依然会经 `explorer.exe` 代理降权以普通权限启动。
- **Modern Standby 深度休眠防黑块自愈**：监听现代待机 / 息屏 / 锁屏与显示重置事件，待机期间自动暂停渲染与定时器，长时间唤醒后支持无感热重启重置 WPF D3D9 渲染上下文。
- **100% 一键还原**：随时运行 [还原原生桌面.ps1](./还原原生桌面.ps1) 即可停止进程、清理自启项并完整恢复原生任务栏与桌面图标。

---

## 系统要求

- **操作系统**：Windows 11 x64（22H2 / 23H2 / 24H2 / 25H2）
- **运行环境**：Windows 系统内置 `.NET Framework 4.8`（**无需额外安装任何运行时或 SDK**）

---

## 快速开始

### 方式一：直接下载预编译版本（推荐）
1. 前往本仓库右侧 **[Releases](../../releases)** 页面，下载最新版 `DesktopGlassBox-v*.zip` 并解压到任意固定目录（建议非临时目录）。
2. **推荐运行方式（管理员免弹窗开机自启）**：
   - 右键 [启用管理员免弹窗自启.ps1](./启用管理员免弹窗自启.ps1) → **使用 PowerShell 运行**（首次会弹出一次系统 UAC 授权，之后每次开机静默高权限自启，可顺畅切换各类管理员窗口）。
3. **临时体验**：也可以直接双击 `DesktopGlassBox.exe` 以普通权限运行（此时无法操控管理员权限应用的窗口，退出即恢复原生任务栏）。

### 方式二：零依赖从源码一键编译（1 秒出包）
无需安装 Visual Studio 或 .NET SDK，直接调用 Windows 自带的 `csc.exe` 即可编译：

```powershell
git clone https://github.com/sreshalan-cell/DesktopGlassBox.git
cd DesktopGlassBox
.\build.ps1
```

编译成功后同目录将生成约 `223 KB` 的 `DesktopGlassBox.exe`，再运行 `.\启用管理员免弹窗自启.ps1` 即可启用。

> ⚠️ **关于 Windows SmartScreen 提示**：本项目为个人开源单文件程序，未购买商业 EV 代码签名证书，首次运行预编译 `.exe` 时系统可能弹出「Windows 已保护你的电脑」提示。你可以点击「仍要运行」，或直接通过上述**方式二**亲自审查全部 5 个 `.cs` 源码并用系统自带编译器本地编译，100% 透明放心。

---

## 快捷键与常用操作

| 操作 | 功能 |
| :--- | :--- |
| `F4` | 呼出 / 关闭全屏毛玻璃分组收纳篮 |
| `Shift + F4` | 一键隐藏 / 恢复原生桌面图标 |
| 左键点击 Dock 单窗图标 | 置顶还原 / 再次点击最小化 |
| 左键点击 Dock 多开图标 | 弹出毛玻璃窗口列表（精准选窗 / 单窗关闭 `×`） |
| 鼠标滚轮（悬停 Dock 多开图标） | 快速顺序切换该应用的多个窗口 |
| 鼠标滚轮（悬停「桌面切换」图标） | 切换上一 / 下一个 Windows 虚拟桌面 |
| 右键点击 Dock 九宫格 / 顶栏 | 设置避让模式、刷新界面（重置渲染）、安全退出 |

---

## 一键彻底还原原生桌面

如果不再需要美化效果，右键 [还原原生桌面.ps1](./还原原生桌面.ps1) → **使用 PowerShell 运行**，脚本将自动：
1. 停止 `DesktopGlassBox` 进程；
2. 移除管理员计划任务与注册表自启项；
3. 立即恢复 Windows 原生桌面图标显示与任务栏常驻。

---

## 项目结构

```text
DesktopGlassBox/
├── DesktopGlassBox.cs          # 主入口、全局热键、收纳篮 UI、Modern Standby 自愈调度
├── MacDock.cs                  # 底部悬浮 Dock、高斯波浪动效、多窗口选择器与 Win32 窗口管理
├── MacTopBar.cs                # 顶部零留白 IntelliHide 状态栏与原生溢出托盘桥接
├── MacControlCenter.cs         # 顶部下拉全功能控制中心（原生 Win32 亮度/音量/网络/蓝牙/电源）
├── MacTopBarFlyouts.cs         # 顶栏日历、电源、音频与网络等轻量交互浮窗
├── build.ps1                   # 零外部依赖一键编译脚本（调用系统 .NET 4.8 csc.exe）
├── 启用管理员免弹窗自启.ps1      # 注册标准高权限计划任务并立即拉起
└── 还原原生桌面.ps1             # 一键停止并完整还原原生任务栏与桌面图标
```

---

## 开源协议

本项目基于 [MIT License](./LICENSE) 开源，欢迎 Star、Issue 与 PR！
