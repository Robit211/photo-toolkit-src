# 跑单元测试（不需要 .NET SDK 的测试宿主，直接运行测试可执行文件）
#
#   powershell -ExecutionPolicy Bypass -File .\run-tests.ps1
#   powershell -ExecutionPolicy Bypass -File .\run-tests.ps1 -TempDir F:\_testtmp
#
# 退出码 0 = 全部通过，1 = 有失败。

[CmdletBinding()]
param(
    [string]$TempDir = '',
    [switch]$Rebuild
)

$ErrorActionPreference = 'Stop'
$repoRoot = $PSScriptRoot
if (-not $repoRoot) { $repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path }

$proj = Join-Path $repoRoot 'tests\PhotoToolkit.Core.Tests\PhotoToolkit.Core.Tests.csproj'
if (-not (Test-Path $proj)) { Write-Host "找不到测试工程: $proj" -ForegroundColor Red; exit 1 }

# 找 dotnet（优先用户目录下的 SDK）
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source }
}
if (-not $dotnet) { Write-Host '找不到 dotnet，请先安装 .NET 8 SDK' -ForegroundColor Red; exit 1 }

if ($TempDir) {
    $env:PM_TEST_DIR = $TempDir
    New-Item -ItemType Directory -Path $TempDir -Force | Out-Null
}
$env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'

Write-Host ''
Write-Host '===== 单元测试 =====' -ForegroundColor Cyan

if ($Rebuild -or -not (Test-Path (Join-Path $repoRoot 'tests\PhotoToolkit.Core.Tests\bin\Release\net8.0-windows\PhotoToolkit.Core.Tests.dll'))) {
    Write-Host '构建中...' -ForegroundColor Yellow
    & $dotnet build $proj -c Release -v q --nologo | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Host '构建失败' -ForegroundColor Red; exit 1 }
}

$out = & $dotnet run --project $proj -c Release --no-build 2>&1
$code = $LASTEXITCODE
$out | ForEach-Object { '  ' + $_ }

Write-Host ''
if ($code -eq 0) { Write-Host '单元测试全部通过。' -ForegroundColor Green } else { Write-Host '单元测试有失败项。' -ForegroundColor Red }
exit $code
