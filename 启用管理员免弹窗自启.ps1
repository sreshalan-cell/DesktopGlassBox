# 为 DesktopGlassBox 配置 Windows 标准管理员计划任务（开机静默以最高权限启动，不弹 UAC 确认框）
# 这样 Dock 与顶部栏可以合法顺畅地点击、还原、置顶与关闭所有普通及管理员权限窗口！
$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exePath = Join-Path $scriptDir "DesktopGlassBox.exe"
$taskName = "DesktopGlassBox_AutoStart"

# 若当前非管理员，走 Windows 官方 UAC 弹窗提权执行本脚本（使用 EncodedCommand 免疫中文路径编码问题）
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$pr = New-Object Security.Principal.WindowsPrincipal($id)
if (-not $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $escaped = $PSCommandPath.Replace("'", "''")
    $cmd = "& '$escaped'"
    $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))
    Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand", $enc)
    exit 0
}

try {
    if (-not (Test-Path -LiteralPath $exePath)) {
        throw "未找到 $exePath，请先运行 build.ps1 编译或从 Releases 下载 DesktopGlassBox.exe 放在同目录。"
    }

    # 1. 停止旧的普通权限进程，避免重复实例
    Stop-Process -Name DesktopGlassBox -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500

    # 2. 移除旧的普通权限注册表自启项（改由计划任务接管，避免开机启动两次）
    Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "DesktopGlassBox" -ErrorAction SilentlyContinue

    # 3. 注册标准登录计划任务（RunLevel = Highest，允许电池供电启动、无超时中止）
    $action = New-ScheduledTaskAction -Execute $exePath -WorkingDirectory (Split-Path -Parent $exePath)
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
    $principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew

    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null

    # 4. 立即以计划任务拉起高权限 DesktopGlassBox.exe（彻底脱离终端进程）
    Start-ScheduledTask -TaskName $taskName
    Write-Host "已配置管理员免弹窗开机自启任务 ($taskName) 并立即启动 DesktopGlassBox！" -ForegroundColor Green
    Start-Sleep -Milliseconds 600
}
catch {
    Write-Host "执行失败：$($_.Exception.Message)" -ForegroundColor Red
    Read-Host "按回车键退出"
    exit 1
}
