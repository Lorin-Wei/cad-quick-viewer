# 离屏渲染一张图纸到 PNG：render.ps1 -File 图纸 -Out 输出.png [-W 1600 -H 1000 -Space 0 -Zoom 1 -Fx 0.5 -Fy 0.5]
param(
    [Parameter(Mandatory = $true)][string]$File,
    [Parameter(Mandatory = $true)][string]$Out,
    [int]$W = 1600,
    [int]$H = 1000,
    [int]$Space = 0,
    [double]$Zoom = 1,
    [double]$Fx = 0.5,
    [double]$Fy = 0.5
)
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$exe = Join-Path (Split-Path $PSScriptRoot -Parent) 'tools\CadProbe\bin\Release\net10.0-windows\CadProbe.exe'
$inv = [System.Globalization.CultureInfo]::InvariantCulture
& $exe render $File $Out $W $H $Space $Zoom.ToString($inv) $Fx.ToString($inv) $Fy.ToString($inv) 2>&1 | ForEach-Object { $_.ToString() } | Where-Object { $_ -notmatch 'libpng warning' }

