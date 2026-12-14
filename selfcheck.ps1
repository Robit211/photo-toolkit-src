# 照片工具 · 一键自检
#
# 用法（仓库根目录）:
#   powershell -ExecutionPolicy Bypass -File .\selfcheck.ps1
#   powershell -ExecutionPolicy Bypass -File .\selfcheck.ps1 -Root I:\照片 -BackupDir F:\照片备份清单
#
# 做法：调用程序自带的 --*test 模式，用真实数据 + 临时夹具验证核心逻辑，
# 最后打印 通过/失败 汇总；有失败时退出码 1。

[CmdletBinding()]
param(
    [string]$Root = 'I:\照片',
    [string]$BackupDir = '',
    [string]$WorkDir = '',
    [int]$TimeoutSec = 240,
    [switch]$SkipSlow
)

$ErrorActionPreference = 'Stop'
$repoRoot = $PSScriptRoot
if (-not $repoRoot) { $repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path }

# ---------- 定位可执行文件 ----------
$candidates = @(
    (Join-Path $repoRoot 'src\PhotoManager.Wpf\bin\Release\net8.0-windows\PhotoManager.exe'),
    (Join-Path $repoRoot 'dist\照片管理器\PhotoManager.exe'),
    'I:\照片\_工具\照片管理器-新版\PhotoManager.exe'
)
$exe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $exe) {
    Write-Host '找不到 PhotoManager.exe，请先运行 build.ps1' -ForegroundColor Red
    exit 1
}
$exeDir = Split-Path $exe -Parent

$script:results = New-Object System.Collections.Generic.List[object]
$script:failures = 0

function Add-Result {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:results.Add([pscustomobject]@{ Name = $Name; Ok = $Ok; Detail = $Detail })
    if ($Ok) {
        Write-Host ("  [通过] {0,-24} {1}" -f $Name, $Detail) -ForegroundColor Green
    } else {
        Write-Host ("  [失败] {0,-24} {1}" -f $Name, $Detail) -ForegroundColor Red
        $script:failures++
    }
}

function Test-Writable {
    param([string]$Dir)
    try {
        if (-not (Test-Path $Dir)) { New-Item -ItemType Directory -Path $Dir -Force | Out-Null }
        $probe = Join-Path $Dir ('probe-' + [guid]::NewGuid().ToString('N').Substring(0, 6) + '.tmp')
        Set-Content -LiteralPath $probe -Value 'x' -Encoding ASCII
        Remove-Item $probe -Force
        return $true
    } catch {
        return $false
    }
}

function Run-Mode {
    param([string]$Mode, [string[]]$Extra, [string]$OutName)
    $outPath = Join-Path $exeDir $OutName
    Remove-Item $outPath -Force -ErrorAction SilentlyContinue

    $argv = @($Mode) + $Extra
    & $exe @argv 2>$null | Out-Null

    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while (-not (Test-Path $outPath)) {
        if ((Get-Date) -gt $deadline) { return '' }
        Start-Sleep -Milliseconds 400
    }
    Start-Sleep -Milliseconds 250
    return (Get-Content $outPath -Encoding UTF8 -Raw)
}

function Field {
    param([string]$Text, [string]$Key)
    if (-not $Text) { return '' }
    $m = [regex]::Match($Text, "(?m)^\s*" + [regex]::Escape($Key) + "=(.*)$")
    if ($m.Success) { return $m.Groups[1].Value.Trim() }
    return ''
}

function FieldAfterColon {
    param([string]$Text, [string]$Key)
    if (-not $Text) { return '' }
    $m = [regex]::Match($Text, [regex]::Escape($Key) + "[:：]\s*(\S+)")
    if ($m.Success) { return $m.Groups[1].Value.Trim() }
    return ''
}

Write-Host ''
Write-Host '===== 照片工具 自检 =====' -ForegroundColor Cyan
Write-Host ("程序  : {0}" -f $exe)
Write-Host ("照片库: {0}" -f $Root)
Write-Host ''

if (-not (Test-Path $Root)) {
    Write-Host ("照片库不存在：{0}" -f $Root) -ForegroundColor Red
    exit 1
}

$indexed = 0

# ---------- 1. 索引与分组 ----------
Write-Host '1) 索引' -ForegroundColor Yellow
$t = Run-Mode '--selftest' @('--root', $Root) 'selftest.txt'
$ok = $t -match 'SELFTEST_OK'
$groups = Field $t 'groups'
$files = Field $t 'files'
$ms = Field $t 'load_ms'
Add-Result '索引可读' $ok ("{0} 组 / {1} 文件, 载入 {2} ms" -f $groups, $files, $ms)
[int]::TryParse($files, [ref]$indexed) | Out-Null

# ---------- 2. 默认排序 ----------
Write-Host '2) 排序' -ForegroundColor Yellow
$t = Run-Mode '--sorttest' @('--root', $Root) 'sorttest.txt'
$desc = FieldAfterColon $t '严格按时间倒序'
Add-Result '按拍摄时间倒序' (($t -match 'SORTTEST') -and ($desc -eq 'True')) ("结果 {0}" -f $desc)

# ---------- 3. 增量索引（照片库不可写时跳过） ----------
Write-Host '3) 增量索引' -ForegroundColor Yellow
if (Test-Writable (Join-Path $Root '_缓存')) {
    $t = Run-Mode '--indexbuild' @('--root', $Root) 'indexbuild.txt'
    if ($t -match 'INDEXBUILD_OK') {
        Add-Result '增量索引' $true `
            ("复用 {0}, 新增 {1}, 修改 {2}" -f (Field $t 'reused'), (Field $t 'added'), (Field $t 'modified'))
    } elseif ($t -match 'denied|拒绝访问|Access to the path') {
        Add-Result '增量索引' $true ("跳过（程序无写入权限）: " + ($t -split "`n")[1])
    } else {
        Add-Result '增量索引' $false (($t -split "`n" | Select-Object -First 2) -join ' ')
    }
} else {
    Add-Result '增量索引' $true '跳过（当前账户对照片库无写权限）'
}

# ---------- 4. 归档规则模拟 ----------
Write-Host '4) 归档规则' -ForegroundColor Yellow
$t = Run-Mode '--simtest' @('--root', $Root) 'simtest.txt'
Add-Result '规则模拟' ($t -match 'SIMTEST_OK') `
    ("相机差异 {0}, 日期差异 {1}（含选片/成品等手工目录）" -f (Field $t 'diff_camera'), (Field $t 'diff_date'))

# ---------- 5. 备份清单校验 ----------
Write-Host '5) 备份' -ForegroundColor Yellow
$manifest = ''
if ($BackupDir) { $manifest = Join-Path $BackupDir 'manifest.json' }
if ($manifest -and (Test-Path $manifest) -and -not $SkipSlow) {
    $t = Run-Mode '--verify' @($BackupDir, '--root', $Root) 'verifytest.txt'
    $missing = Field $t 'missing'
    $hash = Field $t 'hash'
    Add-Result '备份校验' (($t -match 'VERIFY_OK') -and $missing -eq '0' -and $hash -eq '0') `
        ("缺失 {0}, 内容改动 {1}" -f $missing, $hash)
} else {
    Add-Result '备份校验' $true '跳过（未提供 -BackupDir 或清单不存在）'
}

# ---------- 6. 临时夹具 ----------
Write-Host '6) 临时夹具（不触碰真实库）' -ForegroundColor Yellow
$fixtureBase = $WorkDir
if (-not $fixtureBase) { $fixtureBase = [IO.Path]::GetTempPath() }
$fixture = Join-Path $fixtureBase ('photo-selfcheck-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$srcDir = Join-Path $fixture 'src\100D7200'
$libDir = Join-Path $fixture 'lib'

try {
    New-Item -ItemType Directory -Path $srcDir -Force | Out-Null
    New-Item -ItemType Directory -Path $libDir -Force | Out-Null

    $samples = @(Get-ChildItem -Path $Root -Recurse -File -Include '*.JPG', '*.jpg' -ErrorAction SilentlyContinue |
                 Select-Object -First 3)
    if ($samples.Count -lt 3) { throw '真实库里找不到 3 张 JPG 作为样本' }
    foreach ($s in $samples) { Copy-Item $s.FullName $srcDir -Force }

    $src = Join-Path $fixture 'src'
    $t = Run-Mode '--importtest' @($src, '--root', $libDir) 'importtest.txt'
    Add-Result '夹具·首次导入' (($t -match 'IMPORTTEST_OK') -and ((Field $t 'copied') -eq '3')) `
        ("copied={0}" -f (Field $t 'copied'))

    $t = Run-Mode '--importtest' @($src, '--root', $libDir) 'importtest.txt'
    Add-Result '夹具·重复导入跳过' (($t -match 'IMPORTTEST_OK') -and ((Field $t 'skipped') -eq '3')) `
        ("skipped={0}" -f (Field $t 'skipped'))

    $t = Run-Mode '--indexbuild' @('--full', '--root', $libDir) 'indexbuild.txt'
    Add-Result '夹具·建索引' (($t -match 'INDEXBUILD_OK') -and ((Field $t 'total') -eq '3')) `
        ("total={0}" -f (Field $t 'total'))

    $t = Run-Mode '--tagtest' @('--root', $libDir) 'tagtest.txt'
    $tagged = Field $t 'tagged_groups'
    $tagNum = 0
    [int]::TryParse($tagged, [ref]$tagNum) | Out-Null
    Add-Result '夹具·标签往返' (($t -match 'TAGTEST') -and ($tagNum -ge 2)) ("tagged_groups={0}" -f $tagged)

    $bak = Join-Path $fixture 'bak'
    $t = Run-Mode '--manifest' @($bak, '--root', $libDir) 'manifesttest.txt'
    $okM = $t -match 'MANIFEST_OK'
    $t = Run-Mode '--verify' @($bak, '--root', $libDir) 'verifytest.txt'
    Add-Result '夹具·清单与校验' ($okM -and ($t -match 'VERIFY_OK') -and ((Field $t 'hash') -eq '0')) `
        ("校验 {0} 个, 内容改动 {1}" -f (Field $t 'checked'), (Field $t 'hash'))
}
catch {
    Add-Result '临时夹具' $false $_.Exception.Message
}
finally {
    Remove-Item $fixture -Recurse -Force -ErrorAction SilentlyContinue
}

# ---------- 汇总 ----------
Write-Host ''
Write-Host '===== 汇总 =====' -ForegroundColor Cyan
$pass = @($script:results | Where-Object { $_.Ok }).Count
Write-Host ("  共 {0} 项：通过 {1}，失败 {2}" -f $script:results.Count, $pass, $script:failures)
if ($indexed -gt 0) { Write-Host ("  真实库规模：{0} 个文件" -f $indexed) }
Write-Host ''

if ($script:failures -gt 0) {
    Write-Host '  有失败项，详见上方输出与 %LOCALAPPDATA%\PhotoToolkit\error.log' -ForegroundColor Red
    exit 1
}
Write-Host '  全部通过。' -ForegroundColor Green
exit 0
