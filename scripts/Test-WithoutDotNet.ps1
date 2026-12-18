# rc1 无系统运行时对照测试（GUI-only）。
# 临时重命名系统 dotnet 目录，测试结束无论成功失败都在 finally 中恢复；需管理员权限。
# CLI 为内部验收 harness，不在本发布产物对照范围内。
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$probe = Join-Path $env:TEMP 'pu-no-dotnet-check'
$standaloneUi = Join-Path $projectRoot 'publish\standalone\Uninstaller.Ui\Uninstaller.Ui.exe'
$dependentUi = Join-Path $projectRoot 'publish\Uninstaller.Ui\Uninstaller.Ui.exe'
$runtimeDirectory = 'C:\Program Files\dotnet'
$maskedDirectory = 'C:\Program Files\dotnet.__rc1_test_disabled'
foreach ($file in @($standaloneUi, $dependentUi)) {
    if (-not (Test-Path -LiteralPath $file)) { throw "缺少测试产物：$file" }
}
if (Test-Path -LiteralPath $maskedDirectory) { throw "已存在屏蔽目录，请先核对并恢复：$maskedDirectory" }
Remove-Item -LiteralPath $probe -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $probe -Force | Out-Null
$masked = $false
$ui = $null
$testFailed = $false
$report = Join-Path $projectRoot 'rc1-无运行时测试.txt'
Start-Transcript -Path $report -Force | Out-Null
try {
    Rename-Item -LiteralPath $runtimeDirectory -NewName (Split-Path -Leaf $maskedDirectory) -ErrorAction Stop
    $masked = $true
    "系统运行时已临时屏蔽：$runtimeDirectory → $maskedDirectory"

    # 同时清理子进程查找变量，防止任何用户级运行时回退。
    $env:PATH = (($env:PATH -split ';' | Where-Object { $_ -and $_ -notmatch '\\dotnet\\?$' }) -join ';')
    $missingRuntime = Join-Path $probe 'runtime-does-not-exist'
    $env:DOTNET_ROOT = $missingRuntime
    $env:DOTNET_ROOT_X64 = $missingRuntime
    Set-Item -Path 'Env:DOTNET_ROOT(x86)' -Value $missingRuntime
    $env:DOTNET_MULTILEVEL_LOOKUP = '0'
    $env:PORTABLE_UNINSTALLER_DATA = Join-Path $probe 'data'

    # 框架依赖对照：屏蔽环境下应启动失败（退出码非 0），以此证明屏蔽有效。
    $dependent = Start-Process -FilePath $dependentUi -PassThru -ErrorAction SilentlyContinue
    if ($null -ne $dependent) {
        $dependent.WaitForExit(5000) | Out-Null
        "框架依赖 UI 对照：退出码=$($dependent.ExitCode)"
        if ($dependent.ExitCode -eq 0) { throw '框架依赖 UI 仍成功，说明屏蔽环境无效' }
    }

    $ui = Start-Process -FilePath $standaloneUi -PassThru
    Start-Sleep -Seconds 7
    if ($ui.HasExited) { throw "自包含 UI 提前退出：$($ui.ExitCode)" }
    $ui.Refresh()
    if ($ui.MainWindowTitle -notlike '*解压软件卸载工具*') { throw "UI 主窗口未就绪：$($ui.MainWindowTitle)" }
    $systemRuntimeModules = @($ui.Modules | Where-Object { $_.FileName -like 'C:\Program Files\dotnet\*' })
    "自包含 UI：启动成功；标题=$($ui.MainWindowTitle)；系统运行时模块数=$($systemRuntimeModules.Count)"
    if ($systemRuntimeModules.Count -gt 0) {
        throw "UI 仍加载了系统共享运行时：$($systemRuntimeModules.FileName -join '；')"
    }
    '结论：自包含 UI 在系统 .NET 被屏蔽后正常运行，且未加载系统共享运行时；框架依赖对照按预期失败。'
}
catch {
    $testFailed = $true
    "测试失败：$($_.Exception.ToString())"
}
finally {
    if ($null -ne $ui -and -not $ui.HasExited) { $null = $ui.CloseMainWindow(); Start-Sleep -Milliseconds 800 }
    if ($null -ne $ui -and -not $ui.HasExited) { $ui.Kill() }
    if ($masked) {
        Rename-Item -LiteralPath $maskedDirectory -NewName (Split-Path -Leaf $runtimeDirectory) -ErrorAction Stop
        "系统运行时已恢复：$runtimeDirectory"
    }
    Remove-Item -LiteralPath $probe -Recurse -Force -ErrorAction SilentlyContinue
    Stop-Transcript | Out-Null
}
if ($testFailed) { exit 1 }
