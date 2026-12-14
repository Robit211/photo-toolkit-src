# 生成安装包（WiX v5）
#
#   powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1
#   powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -SelfContained
#
# 产物：
#   dist\照片管理器-发布\            发布出来的程序文件
#   dist\照片管理器-安装包.msi       安装包（按用户安装，无需管理员）

[CmdletBinding()]
param(
    [switch]$SelfContained,
    [string]$Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$repo = Split-Path -Parent $here
if (-not $repo) { throw '无法定位仓库根目录' }

# ---- 找 dotnet ----
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source }
}
if (-not $dotnet) { throw '找不到 dotnet，请先安装 .NET 8 SDK' }

# ---- 找 wix ----
$wix = Join-Path $env:USERPROFILE '.dotnet\tools\wix.exe'
if (-not (Test-Path $wix)) {
    $cmd = Get-Command wix -ErrorAction SilentlyContinue
    if ($cmd) { $wix = $cmd.Source }
}
if (-not $wix) {
    Write-Host '未找到 wix，正在安装 WiX 5（免费版）…' -ForegroundColor Yellow
    & $dotnet tool install --global wix --version '5.*' | Out-Null
    $wix = Join-Path $env:USERPROFILE '.dotnet\tools\wix.exe'
    if (-not (Test-Path $wix)) { throw 'WiX 安装失败，请手动执行: dotnet tool install --global wix --version 5.*' }
}

Write-Host ''
Write-Host '===== 1/3 发布程序 =====' -ForegroundColor Cyan
$pub = Join-Path $repo 'dist\照片管理器-发布'
Remove-Item $pub -Recurse -Force -ErrorAction SilentlyContinue
$args = @('publish', (Join-Path $repo 'src\PhotoManager.Wpf\PhotoManager.Wpf.csproj'),
          '-c', 'Release', '-r', 'win-x64',
          '-p:DebugType=None', '-p:DebugSymbols=false',
          '-o', $pub)
if ($SelfContained) {
    $args += '--self-contained', 'true'
    $args += '-p:PublishSingleFile=true'
    $args += '-p:IncludeNativeLibrariesForSelfExtract=true'
} else {
    $args += '--self-contained', 'false'
}
& $dotnet @args | Out-Null
if ($LASTEXITCODE -ne 0) { throw '发布失败' }

$files = Get-ChildItem $pub -File -Recurse
$sizeMb = ($files | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("  发布文件 {0} 个，合计 {1:N1} MB" -f $files.Count, $sizeMb) -ForegroundColor Green

Write-Host ''
Write-Host '===== 2/3 生成 MSI =====' -ForegroundColor Cyan
$msi = Join-Path $repo 'dist\照片管理器-安装包.msi'
Remove-Item $msi -Force -ErrorAction SilentlyContinue
& $wix extension add WixToolset.UI.wixext 2>$null | Out-Null

$wxs = Join-Path $here 'Package.wxs'
& $wix build $wxs -arch x64 -d "DistDir=$pub" -d "IconFile=$(Join-Path $repo 'src\PhotoManager.Wpf\app.ico')" -d "ProductVersion=$Version" -o $msi
if ($LASTEXITCODE -ne 0) { throw 'WiX 构建失败' }
Write-Host ("  安装包: {0}  ({1:N1} MB)" -f (Split-Path $msi -Leaf), ((Get-Item $msi).Length / 1MB)) -ForegroundColor Green

Write-Host ''
Write-Host '===== 3/3 完成 =====' -ForegroundColor Cyan
Write-Host '  安装：双击 dist\照片管理器-安装包.msi'
Write-Host '  静默：msiexec /i dist\照片管理器-安装包.msi /qn'
Write-Host '  卸载：msiexec /x dist\照片管理器-安装包.msi /qn'
exit 0
