# 运行 CadProbe 的任意子命令（UTF-8 输出），可选先编译
param(
    [switch]$Build,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest
)
$Root = Split-Path $PSScriptRoot -Parent
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
if ($Build) {
    & (Join-Path $PSScriptRoot 'build.ps1') -Project (Join-Path $Root 'tools\CadProbe\CadProbe.csproj')
    if ($LASTEXITCODE -ne 0) { exit 1 }
}
$exe = Join-Path $Root 'tools\CadProbe\bin\Release\net10.0-windows\CadProbe.exe'
& $exe @Rest 2>&1 | ForEach-Object { $_.ToString() } | Where-Object { $_ -notmatch 'libpng warning' }

