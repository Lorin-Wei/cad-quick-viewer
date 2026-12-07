# 启动界面程序自检：打开图纸、生成测量与批注、导出图片，并只截取本程序窗口（PrintWindow，不截屏幕上的其他窗口）
param(
    [Parameter(Mandatory = $true)][string]$File,
    [string]$Out = (Join-Path (Split-Path $PSScriptRoot -Parent) 'out\selftest'),
    [int]$ShotDelay = 0,
    [string]$Exe = (Join-Path (Split-Path $PSScriptRoot -Parent) 'src\CadViewer.App\bin\Release\net10.0-windows\CADViewer.exe')
)
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win32Shot {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
"@
[void][Win32Shot]::SetProcessDPIAware()
New-Item -ItemType Directory -Path $Out -Force | Out-Null
Remove-Item (Join-Path $Out 'selftest.txt') -ErrorAction SilentlyContinue
$exe = $Exe
$args2 = @($File, '--selftest', $Out)
if ($ShotDelay -gt 0) { $args2 += '--keep' }
$p = Start-Process -FilePath $exe -ArgumentList ($args2 | ForEach-Object { '"' + $_ + '"' }) -PassThru
if ($ShotDelay -gt 0) {
    Start-Sleep -Seconds $ShotDelay
    $p.Refresh()
    $h = $p.MainWindowHandle
    $r = New-Object Win32Shot+RECT
    [void][Win32Shot]::GetWindowRect($h, [ref]$r)
    $w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
    if ($w -gt 0 -and $hh -gt 0) {
        $bmp = New-Object System.Drawing.Bitmap $w, $hh
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        # PW_RENDERFULLCONTENT = 2：包含 DirectX/OpenGL 合成内容，且只渲染本窗口
        $ok = [Win32Shot]::PrintWindow($h, $hdc, 2)
        $g.ReleaseHdc($hdc)
        if ($ok) { $bmp.Save((Join-Path $Out 'window.png'), [System.Drawing.Imaging.ImageFormat]::Png); Write-Output "窗口截图 ${w}x${hh}" }
        $g.Dispose(); $bmp.Dispose()
    }
    Stop-Process -Id $p.Id -ErrorAction SilentlyContinue
} else {
    $p.WaitForExit(180000) | Out-Null
}
if (Test-Path (Join-Path $Out 'selftest.txt')) { Get-Content (Join-Path $Out 'selftest.txt') -Encoding utf8 } else { Write-Output '没有生成 selftest.txt' }

