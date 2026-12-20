# SPDX-License-Identifier: LicenseRef-MITNC-1.0
[CmdletBinding(DefaultParameterSetName='Online')]
param(
    [Parameter(ParameterSetName='Online', Mandatory=$true)]
    [switch]$DownloadModel,
    [Parameter(ParameterSetName='Local', Mandatory=$true)]
    [string]$ModelArchive,
    [string]$Python
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or $PSVersionTable.PSVersion.Major -lt 7) {
    throw '请在 Windows x64 上用 PowerShell 7 运行。'
}

# 所有运行文件留在当前项目下。无需管理员权限，不写入开机启动项。
$out = Join-Path $PSScriptRoot 'build'
$venv = Join-Path $out 'venv'
$py = Join-Path $venv 'Scripts\python.exe'
$probe = 'import sys, struct; sys.exit(0 if sys.version_info[:2] == (3, 11) and struct.calcsize("P") == 8 else 1)'
if (-not (Test-Path -LiteralPath $py)) {
    if ($Python) {
        $base = $Python
    } else {
        $base = $null
        $options = @()
        if (Get-Command py.exe -ErrorAction SilentlyContinue) {
            $options += @{ Command='py.exe'; Args=@('-3.11') }
            foreach ($line in (& py.exe -0p 2>$null)) {
                if ($line -match '^\s*(-V:Astral/CPython3\.11[.\d-]*)\s') {
                    $options += @{ Command='py.exe'; Args=@($Matches[1]) }
                }
            }
        }
        if (Get-Command python.exe -ErrorAction SilentlyContinue) {
            $options += @{ Command='python.exe'; Args=@() }
        }
        foreach ($candidate in $options) {
            $params = $candidate.Args
            $p = & $candidate.Command @params -c 'import sys; print(sys.executable)' 2>$null
            if ($LASTEXITCODE -eq 0 -and $p) {
                & $p -c $probe
                if ($LASTEXITCODE -eq 0) { $base=$p; break }
            }
        }
    }
    if (-not $base) { throw '未找到 Python 3.11 x64。可用 -Python 指定 python.exe。' }
    & $base -c $probe
    if ($LASTEXITCODE -ne 0) { throw '请使用 Python 3.11 x64。' }
    & $base -m venv $venv
    if ($LASTEXITCODE -ne 0) { throw '创建虚拟环境失败。' }
}
& $py -c $probe
if ($LASTEXITCODE -ne 0) { throw '已有虚拟环境版本不符，请在新目录重新安装。' }
& $py -m pip install --disable-pip-version-check --only-binary=:all: -r "$PSScriptRoot\requirements.txt"
if ($LASTEXITCODE -ne 0) { throw '依赖安装失败。请检查 Python 版本和网络连接。' }

if ($DownloadModel) {
    $archive = Join-Path $out 'sensevoice.tar.bz2'
    $url = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17.tar.bz2'
    if (-not (Test-Path -LiteralPath $archive) -or
        (Get-FileHash -LiteralPath $archive).Hash -ne '7D1EFA2138A65B0B488DF37F8B89E3D91A60676E416F515B952358D83DFD347E') {
        Write-Host '正在从 sherpa-onnx 下载 SenseVoice INT8，约 155 MiB。'
        Invoke-WebRequest -Uri $url -OutFile $archive
    }
} elseif ($ModelArchive) {
    $archive = (Resolve-Path -LiteralPath $ModelArchive).Path
} else { throw '请选择 -DownloadModel 或 -ModelArchive。' }

& $py -I -X utf8 "$PSScriptRoot\prepare_model.py" $archive
if ($LASTEXITCODE -ne 0) { throw '模型准备失败，请检查压缩包。' }
& "$PSScriptRoot\build.ps1"
Write-Host "完成。双击 $out\CodexVoice.exe，右键托盘声波图标开始试音。"
