# 照片工具 - 构建脚本
#
# 用法:
#   powershell -ExecutionPolicy Bypass -File .\build.ps1              # 构建管理器(框架依赖)
#   powershell -ExecutionPolicy Bypass -File .\build.ps1 -SelfContained  # 另出独立单文件版
#
# 需要 .NET SDK 8+（dotnet 命令）。仅构建旧版 PowerShell 工具时加 -SkipWpf。

[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$SelfContained,
    [switch]$SkipWpf,
    [string]$OutputDir = ''
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $root) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $OutputDir) { $OutputDir = Join-Path $root 'dist' }

function Find-Dotnet {
    # 优先用用户目录里的 SDK（系统 C:\Program Files\dotnet 可能只有运行时，没有 SDK）
    $local = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
    if (Test-Path $local) {
        $sdkDir = Join-Path (Split-Path $local -Parent) 'sdk'
        if (Test-Path $sdkDir) { return $local }
    }
    foreach ($c in @(Get-Command dotnet -All -ErrorAction SilentlyContinue)) {
        if ($c.Source -and $c.Source -notlike '*Program Files\dotnet*') { return $c.Source }
    }
    $c = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($c) { return $c.Source }
    return $null
}

Write-Host "== 照片工具 构建 ==" -ForegroundColor Cyan
Write-Host "输出目录: $OutputDir"

if (-not $SkipWpf) {
    $dotnet = Find-Dotnet
    if (-not $dotnet) {
        Write-Host "`n未找到 dotnet。请安装 .NET SDK 8+，或加 -SkipWpf 只构建旧版。" -ForegroundColor Red
        exit 1
    }
    Write-Host ("`n[1/2] 构建 C# 管理器 ({0})..." -f $Configuration) -ForegroundColor Yellow
    $proj = Join-Path $root 'src\PhotoManager.Wpf\PhotoManager.Wpf.csproj'
    & $dotnet build $proj -c $Configuration -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw '构建失败' }

    $binDir = Join-Path $root ("src\PhotoManager.Wpf\bin\$Configuration\net8.0-windows")
    $exe = Join-Path $binDir 'PhotoManager.exe'
    if (-not (Test-Path $exe)) { throw "找不到产物: $exe" }

    $distApp = Join-Path $OutputDir '照片管理器'
    if (Test-Path $distApp) { Remove-Item $distApp -Recurse -Force }
    New-Item -ItemType Directory -Path $distApp -Force | Out-Null
    Copy-Item (Join-Path $binDir '*') $distApp -Recurse -Force
    Write-Host ("  + 照片管理器\PhotoManager.exe ({0:N0} KB)" -f ((Get-Item $exe).Length / 1KB))

    $cfg = "; 照片库根目录`r`nphotoRoot=$([Environment]::GetFolderPath('MyPictures'))\照片库`r`n"
    [IO.File]::WriteAllText((Join-Path $distApp 'config.ini'), $cfg, (New-Object Text.UTF8Encoding($false)))

    if ($SelfContained) {
        Write-Host "`n[2/2] 发布独立单文件版..." -ForegroundColor Yellow
        $sc = Join-Path $OutputDir '照片管理器-独立版'
        if (Test-Path $sc) { Remove-Item $sc -Recurse -Force }
        & $dotnet publish $proj -c $Configuration -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $sc
        if ($LASTEXITCODE -ne 0) { throw '发布失败' }
        Write-Host ("  + 独立版\PhotoManager.exe ({0:N0} MB)" -f ((Get-Item (Join-Path $sc 'PhotoManager.exe')).Length / 1MB))
    } else {
        Write-Host "`n[2/2] 跳过独立版（加 -SelfContained 可生成）" -ForegroundColor Yellow
    }
}

Write-Host "`n完成。" -ForegroundColor Green
