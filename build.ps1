# SPDX-License-Identifier: LicenseRef-MITNC-1.0
$ErrorActionPreference='Stop'
$out = Join-Path $PSScriptRoot 'build'
New-Item -Path $out -ItemType Directory -Force | Out-Null
$csc=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /nowarn:0649 /target:winexe /platform:x64 /optimize+ /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:"$out\CodexVoice.exe" "$PSScriptRoot\Tray.cs"
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
Copy-Item -LiteralPath "$PSScriptRoot\voice.py","$PSScriptRoot\使用说明书.html","$PSScriptRoot\requirements.txt","$PSScriptRoot\LICENSE" -Destination $out -Force
Get-FileHash -LiteralPath "$out\CodexVoice.exe","$out\voice.py"
