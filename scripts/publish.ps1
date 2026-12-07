# 发布可直接运行的程序到 <仓库根>\dist\CADViewer
# 使用 ReadyToRun 预编译，减少首次打开图纸时的 JIT 编译等待
param([string]$Out = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\CADViewer'))
$Root = Split-Path $PSScriptRoot -Parent
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source; if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
$log = Join-Path $env:TEMP ('cadviewer-publish-' + [guid]::NewGuid().ToString('N') + '.log')
# 清掉上次的预编译中间结果和发布目录（都是生成物），否则排除预编译的程序集不会被替换
$r2r = (Join-Path $Root 'src\CadViewer.App\obj\Release\net10.0-windows\win-x64\R2R')
if (Test-Path $r2r) { Remove-Item $r2r -Recurse -Force }
if ((Test-Path $Out) -and (Test-Path (Join-Path $Out 'CADViewer.exe'))) { Remove-Item $Out -Recurse -Force }
& $dotnet publish (Join-Path $Root 'src\CadViewer.App\CadViewer.App.csproj') -c Release -r win-x64 --self-contained false `
    -p:PublishReadyToRun=true -p:DebugType=none -o $Out -nologo -v q 2>&1 | Out-File $log -Encoding utf8
$code = $LASTEXITCODE
Get-Content $log -Encoding utf8 | Where-Object { $_ -match ': error ' } | Select-Object -First 20
if ($code -eq 0) {
    $size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    Write-Output ("PUBLISH OK -> {0} ({1:N1} MB)" -f $Out, $size)
} else {
    Write-Output "PUBLISH FAILED (see $log)"
}
exit $code


