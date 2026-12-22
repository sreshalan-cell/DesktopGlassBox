# DesktopGlassBox v2 (DirectX GPU WPF Fullscreen Launchpad) 一键编译脚本
$ErrorActionPreference = "Stop"
$net = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpf = Join-Path $net "WPF"
$csc = Join-Path $net "csc.exe"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $dir "DesktopGlassBox.cs"
$dockSrc = Join-Path $dir "MacDock.cs"
$topBarSrc = Join-Path $dir "MacTopBar.cs"
$flyoutsSrc = Join-Path $dir "MacTopBarFlyouts.cs"
$ccSrc = Join-Path $dir "MacControlCenter.cs"
$out = Join-Path $dir "DesktopGlassBox.exe"

Stop-Process -Name DesktopGlassBox -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

& $csc /nologo /target:winexe /optimize+ /platform:x64 /out:$out `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:"$net\System.Xaml.dll" `
    /reference:"$wpf\WindowsBase.dll" `
    /reference:"$wpf\PresentationCore.dll" `
    /reference:"$wpf\PresentationFramework.dll" `
    /reference:"$wpf\UIAutomationClient.dll" `
    /reference:"$wpf\UIAutomationTypes.dll" `
    $src $dockSrc $topBarSrc $flyoutsSrc $ccSrc

if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码: $LASTEXITCODE" }

$fi = Get-Item $out
Write-Host "编译成功: $out ($([math]::Round($fi.Length / 1KB, 1)) KB)" -ForegroundColor Green
