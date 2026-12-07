# 开发用编译脚本：英文输出、只显示错误和警告摘要，避免控制台乱码
param(
    [string]$Project = (Join-Path (Split-Path $PSScriptRoot -Parent) 'CADViewer.slnx'),
    [string]$Configuration = "Release"
)

$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$env:VSLANG = '1033'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source; if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
$log = Join-Path $env:TEMP ('cadviewer-build-' + [guid]::NewGuid().ToString('N') + '.log')

& $dotnet build $Project -c $Configuration -nologo -v q "-clp:NoSummary" 2>&1 | Out-File -FilePath $log -Encoding utf8
$code = $LASTEXITCODE

$lines = Get-Content $log -Encoding utf8 | Where-Object { $_ -match ': (error|warning) ' -and $_ -notmatch '\\external\\' } | Sort-Object -Unique
$errors = @($lines | Where-Object { $_ -match ': error ' })
$warnings = @($lines | Where-Object { $_ -match ': warning ' })

foreach ($l in $errors) { Write-Output ($l -replace '\s*\[[^\]]+\]$', '') }
foreach ($l in ($warnings | Select-Object -First 15)) { Write-Output ($l -replace '\s*\[[^\]]+\]$', '') }
Write-Output ("BUILD " + ($(if ($code -eq 0) { 'OK' } else { 'FAILED' })) + " errors=" + $errors.Count + " warnings=" + $warnings.Count)
exit $code


