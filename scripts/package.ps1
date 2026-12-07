# 打包绿色版：自带 .NET 运行时（对方电脑不用安装任何东西），解压即用，压缩成 zip 便于分享
# 输出：<仓库根>\dist\CAD快速看图-绿色版\  和  <仓库根>\dist\CAD快速看图-绿色版-<版本>.zip
param([string]$Version = '0.5.0')
$Root = Split-Path $PSScriptRoot -Parent
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source; if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
$name = 'CAD快速看图-绿色版'
$out = Join-Path $Root "dist\$name"
$zip = Join-Path $Root "dist\$name-$Version.zip"
$r2r = Join-Path $Root 'src\CadViewer.App\obj\Release\net10.0-windows\win-x64\R2R'
if (Test-Path $r2r) { Remove-Item $r2r -Recurse -Force }
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$log = Join-Path $env:TEMP 'cadviewer-package.log'
& $dotnet publish (Join-Path $Root 'src\CadViewer.App\CadViewer.App.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:DebugType=none -p:Version=$Version -p:SatelliteResourceLanguages=zh-Hans `
    -o "$out\app" -nologo -v q 2>&1 | Out-File $log -Encoding utf8
if ($LASTEXITCODE -ne 0) { Get-Content $log | Select-String ': error ' | Select-Object -First 10; 'PACKAGE FAILED'; exit 1 }

# 启动入口放在最外层，程序文件收在 app 子目录里，朋友打开文件夹一眼能找到
# 批处理文件必须是 GBK 编码 + CRLF 换行，否则 cmd 会把含中文的行拆错；命令行部分只用英文路径（程序目录叫 app）
[System.Text.Encoding]::RegisterProvider([System.Text.CodePagesEncodingProvider]::Instance)
$gbk = [System.Text.Encoding]::GetEncoding(936)
function Write-Bat([string]$path, [string]$text) {
    $text = ($text -replace "`r?`n", "`r`n").TrimEnd() + "`r`n"
    [IO.File]::WriteAllText($path, $text, $gbk)
}
Write-Bat "$out\CAD快速看图.bat" @'
@echo off
start "" "%~dp0app\CADViewer.exe" %*
'@
Write-Bat "$out\关联DWG（双击图纸用本软件打开）.bat" @'
@echo off
start "" "%~dp0app\CADViewer.exe" --associate
'@
Write-Bat "$out\取消关联.bat" @'
@echo off
start "" "%~dp0app\CADViewer.exe" --unregister
'@
Set-Content "$out\使用说明.txt" @"
CAD 快速看图（绿色版 $Version）
作者：Lorin Wei　　意见反馈：https://github.com/Lorin-Wei/cad-quick-viewer/issues

【使用】
  解压到任意文件夹，双击「CAD快速看图.bat」或「app\CADViewer.exe」即可，不用安装。
  支持 DWG（R14 ~ 2018 及以后）和 DXF。可以把图纸直接拖到窗口里，多张图用标签页切换。

【双击 DWG 直接打开】
  在软件里点「看图」页的「关联DWG」，或运行「关联DWG（双击图纸用本软件打开）.bat」，即可设为默认打开程序。
  个别系统不允许直接设置时，会弹出「打开方式」窗口，选「CAD 快速看图」并勾选「始终使用」即可。

  软件文件夹挪了位置后再打开一次软件，关联会自动更新到新位置。
  不想用了：运行「取消关联.bat」（会恢复原来的打开程序），再删除文件夹。

【常用操作】
  滚轮缩放，按住左键或中键拖动平移，双击中键显示全图。
  直接在图上打字就是命令行：DI 距离、AA 面积、AO 点选面积、Z 窗口缩放、ZE 全图、LA 图层；
  回车或空格重复上一个命令；Ctrl+0 全屏显示。
  测量、批注都不会修改原图纸，批注单独保存在本机。

【本机数据位置】（删除即清空）
  设置和批注（Markups）在 %LOCALAPPDATA%\CADViewer\。
  打开加速缓存在软件目录的「app\Cache」，默认最多 1 GB（压缩保存），可直接删除；
  在软件「看图 - 设置」里可以改位置、改上限、关闭缓存或一键清空。

【字体】
  软件会自动使用本机 AutoCAD、天正、浩辰等软件的字体目录。没有装这些软件的电脑，
  缺少的 SHX 字体会用宋体等替代显示，文字内容正确，字形可能和原图略有不同。
  也可以把 .shx 字体文件放到「app\Fonts」文件夹里（没有就新建）。

【已知限制】
  天正自定义对象（墙、门窗等 TCH_ 开头的对象）没有保存显示图形的，暂时不显示，打开时会提示；
  在天正里用「图形导出」另存为 T3 格式后可以正常显示。
  需要显卡支持 OpenGL 3.3（近十年的电脑基本都支持）。

【帮助】
  软件「帮助」页：使用说明（F1）、快捷键、意见反馈、关于（版本、作者、开源组件）。
  在图上输入 HELP 也能打开使用说明。

【意见反馈】
  问题和建议请到项目的 GitHub Issues 页面反馈：https://github.com/Lorin-Wei/cad-quick-viewer/issues
  注明软件版本（「帮助 - 关于」里可以看到）、操作步骤和现象，附截图更好。
  如需附图纸，请先去除项目名称、单位等敏感信息。
  软件「帮助 - 意见反馈」会自动在浏览器打开反馈页面。

【版权与声明】
  © 2026 Lorin Wei。本软件按「现状」提供，不附带任何担保；测量结果仅供参考，
  重要尺寸请以设计文件为准。本软件不联网，不上传图纸或使用数据。
  使用的开源组件：ACadSharp、OpenTK、OpenTK.GLWpfControl、LibTessDotNet、.NET（均为 MIT 许可）。
"@ -Encoding utf8

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $out -DestinationPath $zip -CompressionLevel Optimal
$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
"PACKAGE OK -> $out（{0:N0} MB），压缩包 {1:N0} MB：$zip" -f $size, ((Get-Item $zip).Length / 1MB)


