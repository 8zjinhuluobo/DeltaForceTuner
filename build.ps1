$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "找不到 .NET Framework 编译器: $csc" }
if (-not (Test-Path 'assets\app.ico')) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'assets\make-icon.ps1'
}

# PresentMon 是运行时子进程，不进版本库；缺失时按固定版本下载并校验 SHA256。
$presentmon = 'tools\PresentMon.exe'
$presentmonSha = 'B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF'
if (-not (Test-Path $presentmon)) {
    & (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') -NoProfile -ExecutionPolicy Bypass -File 'tools\download-presentmon.ps1'
}
if (-not (Test-Path $presentmon)) { throw "缺少 tools\PresentMon.exe（请运行 tools\download-presentmon.ps1）" }
$actualSha = (Get-FileHash $presentmon -Algorithm SHA256).Hash
if ($actualSha -ne $presentmonSha) { throw "PresentMon SHA256 不匹配：$actualSha" }

$refs = @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Xml.dll',
    'System.Management.dll'
)
$refArgs = @()
foreach ($r in $refs) { $refArgs += "/reference:$r" }
$files = Get-ChildItem 'src\*.cs' | ForEach-Object { $_.FullName }

New-Item -ItemType Directory -Force -Path 'dist' | Out-Null

& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
    /win32manifest:src\app.manifest /win32icon:assets\app.ico `
    "/out:dist\DeltaForceTuner.exe" @refArgs $files
if ($LASTEXITCODE -ne 0) { throw "GUI 编译失败 ($LASTEXITCODE)" }

& $csc /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 `
    /win32icon:assets\app.ico `
    "/out:dist\DeltaForceTunerConsole.exe" @refArgs $files
if ($LASTEXITCODE -ne 0) { throw "测试版编译失败 ($LASTEXITCODE)" }

$hash = (Get-FileHash 'dist\DeltaForceTuner.exe' -Algorithm SHA256).Hash
Copy-Item $presentmon 'dist\PresentMon.exe' -Force
Copy-Item 'tools\PresentMon-LICENSE.txt' 'dist\PresentMon-LICENSE.txt' -Force
$ver = '1.1.0.0'
$txt = $hash + "  DeltaForceTuner.exe`r`nPresentMon SHA256: " + $presentmonSha + "`r`nName: 三角洲行动 · 本机调优助手`r`nVersion: $ver`r`nBuild: " + (Get-Date -Format 'yyyy-MM-dd') + "`r`n"
[System.IO.File]::WriteAllText((Join-Path $root 'dist\SHA256.txt'), $txt, (New-Object Text.UTF8Encoding($false)))
"GUI:  dist\DeltaForceTuner.exe"
"Test: dist\DeltaForceTunerConsole.exe"
"SHA256: $hash"
