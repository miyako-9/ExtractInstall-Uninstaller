# 发布脚本：GUI 与 CLI 各自的自包含单文件 + 框架依赖备选，并分别打包。
# 用法：
#   pwsh .\scripts\Publish-Release.ps1 [-Version 1.0.0-rc2.3]
#   pwsh .\scripts\Publish-Release.ps1 -CertificatePath cert.pfx -CertificatePassword '***'
# 产物分两类打包：GUI 包面向普通用户；CLI 包面向专业人员/自动化调用，互不混合。
param(
    [string]$Version = "1.0.0-rc2.4",
    [string]$ShortVersion,
    [string]$CertificatePath,
    [string]$CertificateThumbprint,
    [string]$CertificatePassword,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Version)) { $Version = "1.0.0-rc2.4" }
if ([string]::IsNullOrWhiteSpace($ShortVersion)) {
    $ShortVersion = $Version -replace '^1\.0\.0-', '1.0-'
}
$projectRoot = Split-Path -Parent $PSScriptRoot
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$publish = Join-Path $projectRoot 'publish'
$standalone = Join-Path $publish 'standalone'
$dist = Join-Path $publish 'dist'

# ---- GUI ----
& $dotnet publish (Join-Path $projectRoot 'src\Uninstaller.Ui\Uninstaller.Ui.csproj') -c Release -r win-x64 `
    --self-contained true -o (Join-Path $standalone 'Uninstaller.Ui') /p:Version=$Version `
    /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true /p:EnableCompressionInSingleFile=true /p:DebugType=embedded
if ($LASTEXITCODE -ne 0) { throw 'UI single-file publish failed' }

& $dotnet publish (Join-Path $projectRoot 'src\Uninstaller.Ui\Uninstaller.Ui.csproj') -c Release -r win-x64 --self-contained false -o (Join-Path $publish 'Uninstaller.Ui') /p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw 'UI framework-dependent publish failed' }

# ---- CLI ----
& $dotnet publish (Join-Path $projectRoot 'src\Uninstaller.Cli\Uninstaller.Cli.csproj') -c Release -r win-x64 `
    --self-contained true -o (Join-Path $standalone 'Uninstaller.Cli') /p:Version=$Version `
    /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true /p:EnableCompressionInSingleFile=true /p:DebugType=embedded
if ($LASTEXITCODE -ne 0) { throw 'CLI single-file publish failed' }

& $dotnet publish (Join-Path $projectRoot 'src\Uninstaller.Cli\Uninstaller.Cli.csproj') -c Release -r win-x64 --self-contained false -o (Join-Path $publish 'Uninstaller.Cli') /p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw 'CLI framework-dependent publish failed' }

$uiExe = Join-Path $standalone 'Uninstaller.Ui\Uninstaller.Ui.exe'
$cliExe = Join-Path $standalone 'Uninstaller.Cli\Uninstaller.Cli.exe'

# ---- 可选代码签名（未提供证书则跳过） ----
$signArgs = @{ ExePath = @($uiExe, $cliExe) }
if (-not [string]::IsNullOrWhiteSpace($CertificatePath)) { $signArgs.CertificatePath = $CertificatePath }
if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) { $signArgs.CertificateThumbprint = $CertificateThumbprint }
if (-not [string]::IsNullOrWhiteSpace($CertificatePassword)) { $signArgs.CertificatePassword = $CertificatePassword }
if (-not [string]::IsNullOrWhiteSpace($TimestampUrl)) { $signArgs.TimestampUrl = $TimestampUrl }
& (Join-Path $PSScriptRoot 'Sign-Artifacts.ps1') @signArgs

# ---- 分包暂存 ----
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
$guiStage = Join-Path $dist 'gui'
$cliStage = Join-Path $dist 'cli'
New-Item -ItemType Directory -Path $guiStage, $cliStage | Out-Null

Copy-Item (Join-Path $standalone 'Uninstaller.Ui\*') $guiStage -Recurse
Copy-Item (Join-Path $standalone 'Uninstaller.Cli\*') $cliStage -Recurse
Copy-Item (Join-Path $projectRoot '命令行使用说明.txt') $cliStage

Set-Content -LiteralPath (Join-Path $guiStage '解压软件卸载工具.cmd') -Value ('@echo off' + "`r`n" + 'start "" "%~dp0Uninstaller.Ui.exe"') -Encoding ASCII
Set-Content -LiteralPath (Join-Path $cliStage '卸载工具命令行.cmd') -Value ('@echo off' + "`r`n" + '"%~dp0Uninstaller.Cli.exe" %*') -Encoding ASCII

$guiZip = Join-Path $projectRoot "portable-uninstaller-gui-v$ShortVersion-win-x64.zip"
$cliZip = Join-Path $projectRoot "portable-uninstaller-cli-v$ShortVersion-win-x64.zip"
Compress-Archive -Path (Join-Path $guiStage '*') -DestinationPath $guiZip -Force
Compress-Archive -Path (Join-Path $cliStage '*') -DestinationPath $cliZip -Force

function Get-HashInfo([string]$path) {
    $item = Get-Item -LiteralPath $path
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    return [pscustomobject]@{ Path = $path; Bytes = $item.Length; Sha256 = $hash }
}

"=== 自包含可执行文件 ==="
Get-HashInfo $uiExe | Format-List
Get-HashInfo $cliExe | Format-List
"=== 分包压缩文件 ==="
Get-HashInfo $guiZip | Format-List
Get-HashInfo $cliZip | Format-List
