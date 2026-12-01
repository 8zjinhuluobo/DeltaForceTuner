$ErrorActionPreference = 'Stop'
$tools = Split-Path -Parent $MyInvocation.MyCommand.Path
$target = Join-Path $tools 'PresentMon.exe'

# Intel PresentMon 2.6.0（MIT 许可），仅作为 ETW 采帧子进程随安装包分发。
$url = 'https://github.com/GameTechDev/PresentMon/releases/download/v2.6.0/PresentMon-2.6.0-x64.exe'
$sha256 = 'B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF'

if (Test-Path -LiteralPath $target) {
    $existing = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    if ($existing -eq $sha256) {
        "PresentMon 已存在，SHA256 校验通过。"
        exit 0
    }
    Remove-Item -LiteralPath $target -Force
}

"下载 PresentMon 2.6.0…"
$temp = Join-Path $env:TEMP ('PresentMon-' + [Guid]::NewGuid().ToString('N') + '.exe')
Invoke-WebRequest -Uri $url -OutFile $temp -UseBasicParsing -TimeoutSec 120

$actual = (Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash
if ($actual -ne $sha256) {
    Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
    throw "PresentMon SHA256 不匹配：$actual"
}
Move-Item -LiteralPath $temp -Destination $target -Force
"PresentMon 下载完成：$target"
