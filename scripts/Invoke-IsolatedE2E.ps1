$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$cli = Join-Path $projectRoot 'src\Uninstaller.Cli\bin\Debug\net11.0-windows\Uninstaller.Cli.dll'
$root = Join-Path $projectRoot '.e2e\PortableDemo'
$key = 'HKCU:\Software\PortableUninstallerE2E'
$environmentName = 'PORTABLE_UNINSTALLER_E2E_PATH'
$firewallKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules'
$firewallValueName = '{PORTABLE-UNINSTALLER-E2E-TEST}'
$firewallUnrelatedName = '{PORTABLE-UNINSTALLER-E2E-KEEP}'
$pendingKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager'

# 防火墙 HKLM 写入与重启删除登记（MoveFileEx）都需要管理员权限。
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw '请以管理员身份运行本验收脚本（防火墙规则与重启删除登记需要管理员权限）'
}

& $dotnet build (Join-Path $projectRoot 'Uninstaller.slnx') --configuration Debug --nologo --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

function Select-PlanItemAfterMarker([string]$json, [string]$marker) {
    $i = $json.IndexOf($marker)
    if ($i -lt 0) { throw "Plan marker not found: $marker" }
    $j = $json.IndexOf('"Selected": false', $i)
    if ($j -lt 0) { throw "Selected flag not found after $marker" }
    return $json.Remove($j, '"Selected": false'.Length).Insert($j, '"Selected": true')
}

function New-TestShortcut([string]$shortcutPath, [string]$targetExe) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $targetExe
    $shortcut.Save()
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
}

$recentLnk = Join-Path ([Environment]::GetFolderPath('Recent')) 'PortableUninstallerE2E.lnk'
$lockStream = $null

try {
    # ---------- 阶段 A：常规清理 + 防火墙规则 + Recent 快捷方式 ----------
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $root 'PortableDemo.exe') -Value 'isolated-test-executable'
    Set-Content -LiteralPath (Join-Path $root 'settings.ini') -Value 'theme=dark'
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty -Path $key -Name 'LastPath' -Value (Join-Path $root 'PortableDemo.exe')
    Set-ItemProperty -Path $key -Name 'Keep' -Value 'must-survive'
    [Environment]::SetEnvironmentVariable($environmentName, "$root;C:\keep", 'User')

    $firewallRule = "v2.30|Action=Allow|Active=TRUE|Dir=In|App=$(Join-Path $root 'PortableDemo.exe')|Name=PortableUninstallerE2E"
    Set-ItemProperty -Path $firewallKey -Name $firewallValueName -Value $firewallRule
    Set-ItemProperty -Path $firewallKey -Name $firewallUnrelatedName -Value 'v2.30|Action=Allow|Active=TRUE|Dir=In|App=C:\Windows\System32\notepad.exe|Name=E2E-Keep'
    New-TestShortcut $recentLnk (Join-Path $root 'PortableDemo.exe')

    & $dotnet $cli plan --root $root --no-tasks
    if ($LASTEXITCODE -ne 0) { throw 'Plan failed' }
    $planPath = Get-ChildItem (Join-Path $projectRoot 'cleanup-data\operations\*\plan.json') |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
    $plan = Get-Content -LiteralPath $planPath -Raw | ConvertFrom-Json
    if ($plan.Profile.InstallRoot -ne $root) { throw 'Wrong plan selected' }
    if ($plan.Items.Count -ne 5) { throw "Expected 5 residual items (dir/recent-lnk/registry/firewall/env), got $($plan.Items.Count)" }
    if ($plan.Items[0].Stage -ne 1) { throw 'Software body must be stage 1' }
    if ($plan.Items[-1].Stage -ne 2) { throw 'Residuals must be stage 2' }
    $firewallItem = $plan.Items | Where-Object { $_.Kind -eq 7 }
    if (-not $firewallItem) { throw 'Firewall rule residual was not discovered' }
    if ($firewallItem.Verdict -ne 1) { throw 'Firewall rule must require confirmation (not Deny)' }
    if ($firewallItem.Stage -ne 2) { throw 'Firewall rule must be stage 2' }
    $recentItem = $plan.Items | Where-Object { $_.Kind -eq 1 -and $_.Target -eq $recentLnk }
    if (-not $recentItem) { throw 'Recent shortcut residual was not discovered' }
    if ($recentItem.Verdict -ne 1) { throw 'Recent shortcut must require confirmation' }

    # 防火墙与 Recent 项默认不勾选：模拟人工逐项确认后勾选。
    $json = Get-Content -LiteralPath $planPath -Raw
    $json = Select-PlanItemAfterMarker $json '"Kind": 7'
    $json = Select-PlanItemAfterMarker $json '"Kind": 1'
    Set-Content -LiteralPath $planPath -Value $json -Encoding UTF8

    & $dotnet $cli execute $planPath --apply --confirm $plan.OperationId
    if ($LASTEXITCODE -ne 0) { throw 'Execute failed' }
    if (Test-Path -LiteralPath $root) { throw 'Portable directory was not removed' }
    if ((Get-ItemProperty -Path $key -Name 'LastPath' -ErrorAction SilentlyContinue).LastPath) { throw 'Registry path value was not removed' }
    if ((Get-ItemProperty -Path $key -Name 'Keep').Keep -ne 'must-survive') { throw 'Unrelated registry value was changed' }
    if ([Environment]::GetEnvironmentVariable($environmentName, 'User') -ne 'C:\keep') { throw 'Environment variable was not edited precisely' }
    if (Get-ItemProperty -Path $firewallKey -Name $firewallValueName -ErrorAction SilentlyContinue) { throw 'Firewall rule value was not removed' }
    if ((Get-ItemProperty -Path $firewallKey -Name $firewallUnrelatedName).$firewallUnrelatedName -notlike '*notepad.exe*') { throw 'Unrelated firewall rule was changed' }
    if (Test-Path -LiteralPath $recentLnk) { throw 'Recent shortcut was not removed' }

    & $dotnet $cli rollback $planPath --confirm $plan.OperationId
    if ($LASTEXITCODE -ne 0) { throw 'Rollback failed' }
    if (-not (Test-Path -LiteralPath $root)) { throw 'Portable directory was not restored' }
    if ((Get-Content -LiteralPath (Join-Path $root 'settings.ini') -Raw).Trim() -ne 'theme=dark') { throw 'File content was not restored' }
    if ((Get-ItemProperty -Path $key -Name 'LastPath').LastPath -ne (Join-Path $root 'PortableDemo.exe')) { throw 'Registry path value was not restored' }
    if ([Environment]::GetEnvironmentVariable($environmentName, 'User') -ne "$root;C:\keep") { throw 'Environment variable was not restored' }
    if ((Get-ItemProperty -Path $firewallKey -Name $firewallValueName).$firewallValueName -ne $firewallRule) { throw 'Firewall rule value was not restored exactly' }
    if (-not (Test-Path -LiteralPath $recentLnk)) { throw 'Recent shortcut was not restored' }

    Copy-Item -LiteralPath $planPath -Destination (Join-Path $projectRoot 'e2e-validation-plan.json') -Force
    Write-Output 'PHASE_A_ASSERTIONS=PASSED'

    # ---------- 阶段 B：真实文件占用 → 待重启登记 → 回滚取消 ----------
    $lockedRoot = Join-Path $projectRoot '.e2e\LockedDemo'
    New-Item -ItemType Directory -Path $lockedRoot -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $lockedRoot 'LockedDemo.exe') -Value 'locked-demo-executable'
    Set-Content -LiteralPath (Join-Path $lockedRoot 'settings.ini') -Value 'locked=1'
    $lockedFile = Join-Path $lockedRoot 'settings.ini'
    # 允许读、拒绝删除共享：备份可完成，回收站删除必然共享冲突。
    $lockStream = [System.IO.File]::Open($lockedFile, 'Open', 'Read', 'Read')

    & $dotnet $cli plan --root $lockedRoot --no-tasks
    if ($LASTEXITCODE -ne 0) { throw 'Locked plan failed' }
    $lockedPlanPath = Get-ChildItem (Join-Path $projectRoot 'cleanup-data\operations\*\plan.json') |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
    $lockedPlan = Get-Content -LiteralPath $lockedPlanPath -Raw | ConvertFrom-Json
    if ($lockedPlan.Profile.InstallRoot -ne $lockedRoot) { throw 'Wrong locked plan selected' }

    & $dotnet $cli execute $lockedPlanPath --apply --confirm $lockedPlan.OperationId
    if ($LASTEXITCODE -ne 0) { throw 'Locked execute reported failure' }
    $lockedResult = Get-Content -LiteralPath $lockedPlanPath -Raw | ConvertFrom-Json
    $bodyItem = $lockedResult.Items | Where-Object { $_.Kind -eq 0 }
    if ($bodyItem.Status -ne 4) { throw "Expected PendingReboot(4) for locked body, got $($bodyItem.Status)" }
    if (-not $bodyItem.BackupVerified) { throw 'Locked body backup must be verified before scheduling' }
    if ($bodyItem.RebootPendingPaths.Count -lt 1) { throw 'RebootPendingPaths must be recorded' }
    if (-not (Test-Path -LiteralPath $lockedFile)) { throw 'Locked file must survive' }
    $pending = (Get-ItemProperty -Path $pendingKey -Name 'PendingFileRenameOperations' -ErrorAction SilentlyContinue).PendingFileRenameOperations
    if (-not ($pending | Where-Object { $_ -like "*$lockedFile*" })) { throw 'PendingFileRenameOperations must contain the locked file' }

    $lockStream.Dispose(); $lockStream = $null
    & $dotnet $cli rollback $lockedPlanPath --confirm $lockedPlan.OperationId
    if ($LASTEXITCODE -ne 0) { throw 'Locked rollback failed' }
    $rolledResult = Get-Content -LiteralPath $lockedPlanPath -Raw | ConvertFrom-Json
    $rolledItem = $rolledResult.Items | Where-Object { $_.Kind -eq 0 }
    if ($rolledItem.Status -ne 6) { throw "Expected RolledBack(6) after cancel, got $($rolledItem.Status)" }
    if ($rolledItem.RebootPendingPaths.Count -ne 0) { throw 'RebootPendingPaths must be cleared after rollback' }
    $pendingAfter = (Get-ItemProperty -Path $pendingKey -Name 'PendingFileRenameOperations' -ErrorAction SilentlyContinue).PendingFileRenameOperations
    if ($pendingAfter | Where-Object { $_ -like '*LockedDemo*' }) { throw 'Pending registration was not truly cancelled' }
    if (-not (Test-Path -LiteralPath (Join-Path $lockedRoot 'LockedDemo.exe'))) { throw 'Partially recycled exe must be restored from backup' }
    if (-not (Test-Path -LiteralPath $lockedFile)) { throw 'Locked file must still exist after rollback' }

    Copy-Item -LiteralPath $lockedPlanPath -Destination (Join-Path $projectRoot 'e2e-reboot-plan.json') -Force
    Write-Output 'PHASE_B_ASSERTIONS=PASSED'
    Write-Output 'E2E_ASSERTIONS=PASSED'
    Write-Output "REPORT=$planPath"
    Write-Output "REBOOT_REPORT=$lockedPlanPath"
}
finally {
    if ($lockStream) { $lockStream.Dispose() }
    Remove-Item -Path $key -Recurse -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty -Path $firewallKey -Name $firewallValueName -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty -Path $firewallKey -Name $firewallUnrelatedName -Force -ErrorAction SilentlyContinue
    [Environment]::SetEnvironmentVariable($environmentName, $null, 'User')
    Remove-Item -LiteralPath $recentLnk -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath (Join-Path $projectRoot '.e2e') -Recurse -Force -ErrorAction SilentlyContinue
}
