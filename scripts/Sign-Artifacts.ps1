# 对发布产物做 Authenticode 签名。
# 未提供证书时跳过签名并给出对外发布前的提示；不使用本机 localhost/过期开发证书冒充正式签名。
# 用法：
#   pwsh .\scripts\Sign-Artifacts.ps1 -ExePath a.exe,b.exe -CertificatePath cert.pfx -CertificatePassword '***'
#   pwsh .\scripts\Sign-Artifacts.ps1 -ExePath a.exe -CertificateThumbprint <thumbprint>
param(
    [Parameter(Mandatory)][string[]]$ExePath,
    [string]$CertificatePath,
    [string]$CertificateThumbprint,
    [string]$CertificatePassword,
    [string]$TimestampUrl = "http://timestamp.digicert.com",
    [switch]$SkipTimestamp
)

$ErrorActionPreference = 'Stop'

function Get-Signtool {
    $command = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $roots = @(
        "${env:ProgramFiles(x86)}\Windows Kits\10\bin",
        "$env:ProgramFiles\Windows Kits\10\bin",
        "${env:ProgramFiles(x86)}\Microsoft Visual Studio"
    )
    foreach ($root in $roots) {
        if (-not (Test-Path $root)) { continue }
        $found = Get-ChildItem $root -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match 'x64|x86' } |
            Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    return $null
}

$signtool = Get-Signtool
if (-not $signtool) {
    Write-Warning "未找到 signtool（需安装 Windows SDK 或 Visual Studio 签名组件）；本次跳过签名。对外发布前请在带签名工具的环境使用 OV/EV 证书签名。"
    return
}

$hasCert = -not [string]::IsNullOrWhiteSpace($CertificatePath) -or -not [string]::IsNullOrWhiteSpace($CertificateThumbprint)
if (-not $hasCert) {
    Write-Warning "未提供代码签名证书；本次跳过签名。未签名程序首次启动可能触发 SmartScreen。请使用 OV/EV 证书签名后再对外分发。"
    return
}

foreach ($exe in $ExePath) {
    if (-not (Test-Path -LiteralPath $exe)) { throw "待签名文件不存在：$exe" }
    $signArgs = @('sign', '/fd', 'sha256')
    if (-not [string]::IsNullOrWhiteSpace($CertificatePath)) {
        $signArgs += '/f'; $signArgs += $CertificatePath
        if (-not [string]::IsNullOrWhiteSpace($CertificatePassword)) { $signArgs += '/p'; $signArgs += $CertificatePassword }
    }
    else {
        $signArgs += '/sha1'; $signArgs += $CertificateThumbprint
    }
    if (-not $SkipTimestamp) { $signArgs += '/tr'; $signArgs += $TimestampUrl; $signArgs += '/td'; $signArgs += 'sha256' }
    $signArgs += $exe
    & $signtool @signArgs
    if ($LASTEXITCODE -ne 0) { throw "signtool 签名失败：$exe（退出码 $LASTEXITCODE）" }
    Write-Host "已签名：$exe"
}
