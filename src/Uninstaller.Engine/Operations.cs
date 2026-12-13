using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Uninstaller.Core;

namespace Uninstaller.Engine;

public sealed class PlanService
{
    private readonly ResidualScanner _scanner = new();
    private readonly RiskEvaluator _risk = new();
    public string DataRoot { get; }

    public PlanService(string? dataRoot = null)
        => DataRoot = dataRoot ?? ResolveDefaultDataRoot();

    // 计划与备份默认放在项目根目录下的 cleanup-data；找不到项目根时回退到本地应用数据目录。
    public static string ResolveDefaultDataRoot()
    {
        var overridden = Environment.GetEnvironmentVariable("PORTABLE_UNINSTALLER_DATA");
        if (!string.IsNullOrWhiteSpace(overridden)) return overridden;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Uninstaller.slnx")) ||
                File.Exists(Path.Combine(directory.FullName, "Uninstaller.sln")) ||
                Directory.Exists(Path.Combine(directory.FullName, "src")))
                return Path.Combine(directory.FullName, "cleanup-data");
            directory = directory.Parent;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PortableUninstaller");
    }

    // 阶段 1 = 卸载软件本体（主目录内文件/目录）；阶段 2 = 清理残留文件夹、注册表、服务、任务、环境变量。
    public static List<ResidualItem> OrderItems(IEnumerable<ResidualItem> items, SoftwareProfile profile)
    {
        var list = items.ToList();
        foreach (var item in list)
            item.Stage = item.Kind is ResidualKind.Directory or ResidualKind.File && PathSafety.IsUnder(item.Target, profile.InstallRoot) ? 1 : 2;
        return list.OrderBy(x => x.Stage).ToList();
    }

    public UninstallPlan CreatePlan(SoftwareProfile profile, ScanOptions? options = null, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (string.IsNullOrWhiteSpace(profile.InstallRoot) || !Directory.Exists(profile.InstallRoot))
            throw new DirectoryNotFoundException("软件主目录不存在，请重新扫描或手动选择");
        if (PathSafety.IsProtected(profile.InstallRoot)) throw new InvalidOperationException("系统目录不能作为软件主目录");
        if (profile.Kind == InstallKind.Installed) throw new InvalidOperationException("检测到安装版卸载项，本工具不接管，请使用系统卸载器");
        if (profile.Kind == InstallKind.InstalledDomainUnmatched) throw new InvalidOperationException($"目录位于安装域“{profile.InstallDomain}”且未证明是独立绿色软件，已阻止生成清理计划");
        if (string.IsNullOrWhiteSpace(profile.PrimaryExe) || !File.Exists(profile.PrimaryExe) || !PathSafety.IsUnder(profile.PrimaryExe, profile.InstallRoot))
            throw new InvalidOperationException("主目录内必须存在可执行文件，且主程序必须位于该目录内；拒绝把任意数据文件夹当作软件卸载");
        options ??= new ScanOptions();
        var plan = new UninstallPlan
        {
            Profile = profile,
            BackupDirectory = ResolveOperationDirectory(profile.DisplayName)
        };
        plan.OperationId = Path.GetFileName(plan.BackupDirectory);
        plan.Items = OrderItems(_scanner.Scan(profile, options, progress, cancellationToken), profile);
        foreach (var item in plan.Items) _risk.Evaluate(item, profile);
        if (plan.Items.Count == 0) plan.Warnings.Add("未发现可证明归属的残留项");
        plan.Warnings.AddRange(ResidualScanner.CollectTraceNotes(profile));
        SavePlan(plan);
        return plan;
    }

    public string GetPlanPath(UninstallPlan plan) => Path.Combine(plan.BackupDirectory, "plan.json");

    // 面向普通用户的目录名：时间戳 + 软件名；同秒重名追加 -01、-02；非法路径字符替换为连字符。
    private string ResolveOperationDirectory(string displayName)
    {
        var baseName = SanitizeFolderName(displayName);
        if (baseName.Length == 0) baseName = "App";
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var operationsRoot = Path.Combine(DataRoot, "operations");
        var candidate = $"{stamp}-{baseName}";
        var directory = Path.Combine(operationsRoot, candidate);
        var suffix = 2;
        while (Directory.Exists(directory))
        {
            directory = Path.Combine(operationsRoot, $"{candidate}-{suffix:00}");
            suffix++;
        }
        return directory;
    }

    public static string SanitizeFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray();
        var cleaned = Regex.Replace(new string(chars), @"\s+", " ").Trim('-', '.', ' ');
        return cleaned.Length > 60 ? cleaned[..60].Trim('-', '.', ' ') : cleaned;
    }
    public void SavePlan(UninstallPlan plan)
    {
        Directory.CreateDirectory(plan.BackupDirectory);
        JsonStore.Save(GetPlanPath(plan), plan);
    }

    public UninstallPlan LoadPlan(string operationIdOrPath)
    {
        var path = File.Exists(operationIdOrPath) ? operationIdOrPath : Path.Combine(DataRoot, "operations", operationIdOrPath, "plan.json");
        return JsonStore.Load<UninstallPlan>(path);
    }

    public IReadOnlyList<string> ListPlans()
        => Directory.Exists(Path.Combine(DataRoot, "operations"))
            ? Directory.EnumerateFiles(Path.Combine(DataRoot, "operations"), "plan.json", System.IO.SearchOption.AllDirectories).OrderDescending().ToArray()
            : [];

    // 回滚资格校验：阻止未执行、重复回滚，以及在更新计划未回滚时回滚早期计划，避免新旧快照混合。
    public void ValidateRollbackEligibility(UninstallPlan plan)
    {
        if (!plan.IsApplied) throw new InvalidOperationException("尚未执行的计划无需回滚");
        if (plan.RolledBackAt.HasValue && !plan.Items.Any(x => x.ConflictDetected))
            throw new InvalidOperationException("该计划已回滚；重复回滚会用旧备份覆盖当前文件，已阻止。请回滚最近一次执行的计划。");
        var newer = new List<UninstallPlan>();
        foreach (var path in ListPlans())
        {
            UninstallPlan sibling;
            try { sibling = LoadPlan(path); } catch { continue; }
            if (string.Equals(sibling.BackupDirectory, plan.BackupDirectory, StringComparison.OrdinalIgnoreCase)) continue;
            if (!sibling.IsApplied || sibling.RolledBackAt.HasValue) continue;
            if (!string.Equals(sibling.Profile.InstallRoot, plan.Profile.InstallRoot, StringComparison.OrdinalIgnoreCase)) continue;
            if (sibling.CreatedAt > plan.CreatedAt) newer.Add(sibling);
        }
        if (newer.Count > 0)
        {
            var latest = newer.OrderByDescending(x => x.CreatedAt).First();
            throw new InvalidOperationException($"存在更新的未回滚计划（{latest.OperationId}）；请先回滚最新计划，避免新旧快照混合。");
        }
    }
}

public sealed class OperationExecutor
{
    private readonly PlanService _plans;
    public OperationExecutor(PlanService plans) => _plans = plans;

    public UninstallPlan Execute(UninstallPlan plan, bool stopProcesses, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (plan.IsApplied) throw new InvalidOperationException("该计划已经执行过；请先回滚或重新扫描生成计划");
        var selected = plan.Items.Where(x => x.Selected && x.Verdict != ProtectionVerdict.Deny).ToList();
        if (selected.Count == 0) throw new InvalidOperationException("没有已勾选且允许清理的项目");

        // 运行中依赖保护：仍有进程加载软件目录内模块且未勾选结束进程时，阻止清理软件本体。
        var holders = RunningModuleHolders.Find(plan.Profile.InstallRoot);
        if (holders.Count > 0 && !stopProcesses)
        {
            var names = string.Join("、", holders.Select(x => $"{x.Name}(PID {x.Id})").Distinct().Take(6));
            foreach (var item in selected.Where(x => x.Kind is ResidualKind.Directory or ResidualKind.File && PathSafety.IsUnder(x.Target, plan.Profile.InstallRoot)))
            {
                item.Verdict = ProtectionVerdict.RequireConfirmation;
                item.Selected = false;
                item.Status = ExecutionStatus.Skipped;
                item.Reason = $"进程 {names} 正在加载软件目录内的模块，已阻止本次清理；勾选“清理前结束该软件进程”后重试，或关闭相关程序。";
            }
            plan.Warnings.Add("检测到运行中依赖：" + names);
            selected = selected.Where(x => x.Selected).ToList();
            _plans.SavePlan(plan);
            if (selected.Count == 0) throw new InvalidOperationException($"软件正在被进程 {names} 使用，且未勾选结束进程；本次未删除任何内容。");
        }

        // Complete and verify all backups before the first destructive operation.
        foreach (var item in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"备份：{item.Target}");
            try
            {
                BackupItem(plan, item);
                VerifyBackup(plan, item);
                item.BackupVerified = true;
                item.Status = ExecutionStatus.BackedUp;
            }
            catch (Exception ex) { item.Status = ExecutionStatus.Failed; item.Error = "备份失败或未通过完整性校验，未执行删除：" + ex.Message; }
            _plans.SavePlan(plan);
        }

        if (stopProcesses) StopProfileProcesses(plan.Profile);
        foreach (var stage in new[] { 1, 2 })
        {
            var batch = selected.Where(x => x.Status == ExecutionStatus.BackedUp && x.Stage == stage).ToList();
            if (batch.Count == 0) continue;
            progress?.Report(stage == 1 ? "阶段 1：卸载软件主目录" : "阶段 2：清理残留文件夹、注册表与其他痕迹");
            foreach (var item in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report($"清理：{item.Target}");
                try { DeleteItem(item, plan.Profile); item.Status = ExecutionStatus.Deleted; }
                catch (Exception ex) when (item.Kind is ResidualKind.Directory or ResidualKind.File && IsSharingViolation(ex))
                {
                    // 文件被占用：逐文件登记重启后删除，不强制绕过占用；登记失败（如无管理员权限）则保持 Failed。
                    var (scheduled, error) = RebootDeleter.ScheduleTree(item.Target);
                    if (error.Length == 0 && scheduled.Count > 0)
                    {
                        item.Status = ExecutionStatus.PendingReboot;
                        item.RebootPendingPaths = scheduled;
                        item.Error = $"文件被占用，已登记重启后删除（{scheduled.Count} 项）；回滚可取消登记。";
                    }
                    else if (error.Length == 0 && !File.Exists(item.Target) && !Directory.Exists(item.Target))
                    {
                        item.Status = ExecutionStatus.Deleted;
                    }
                    else
                    {
                        foreach (var path in scheduled) { try { RebootDeleter.Cancel(path); } catch { } }
                        item.Status = ExecutionStatus.Failed;
                        item.Error = "文件被占用，且登记重启删除失败：" + (error.Length > 0 ? error : "目标状态不明");
                    }
                }
                catch (Exception ex) { item.Status = ExecutionStatus.Failed; item.Error = ex.Message; }
                _plans.SavePlan(plan);
            }
        }
        foreach (var item in plan.Items.Where(x => !x.Selected)) item.Status = ExecutionStatus.Skipped;
        plan.IsApplied = true;
        plan.AppliedAt = DateTimeOffset.Now;
        _plans.SavePlan(plan);
        new AuditLog(_plans.DataRoot).Append("execute", plan);
        return plan;
    }

    public UninstallPlan Rollback(UninstallPlan plan, IProgress<string>? progress = null, CancellationToken cancellationToken = default, bool forceConflicts = false)
    {
        _plans.ValidateRollbackEligibility(plan);
        foreach (var item in plan.Items.Where(x => x.Status == ExecutionStatus.Deleted).Reverse())
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"还原：{item.Target}");
            try
            {
                RestoreItem(plan, item, forceConflicts);
                if (!item.ConflictDetected) { item.Status = ExecutionStatus.RolledBack; item.Error = ""; }
            }
            catch (Exception ex) { item.Error = "回滚失败：" + ex.Message; }
            _plans.SavePlan(plan);
        }
        foreach (var item in plan.Items.Where(x => x.Status == ExecutionStatus.PendingReboot))
        {
            try
            {
                RebootDeleter.CancelAll(item.RebootPendingPaths.Count > 0 ? item.RebootPendingPaths : [item.Target]);
                item.Status = ExecutionStatus.RolledBack;
                item.RebootPendingPaths = [];
                item.Error = "";
                // 目录可能被部分清理（未占用文件已进回收站）：从备份补回缺失内容，占用中的原文件跳过。
                if (item.Kind is ResidualKind.Directory or ResidualKind.File && !string.IsNullOrWhiteSpace(item.BackupPath))
                {
                    try { RestoreItem(plan, item); }
                    catch (Exception restoreEx) { item.Error = "已取消重启删除登记，但部分文件还原失败：" + restoreEx.Message; }
                }
            }
            catch (Exception ex) { item.Error = "取消重启删除登记失败：" + ex.Message; }
        }
        plan.RolledBackAt = DateTimeOffset.Now;
        _plans.SavePlan(plan);
        new AuditLog(_plans.DataRoot).Append("rollback", plan);
        return plan;
    }

    private static void BackupItem(UninstallPlan plan, ResidualItem item)
    {
        var directory = Path.Combine(plan.BackupDirectory, item.Id.ToString("N"));
        Directory.CreateDirectory(directory);
        switch (item.Kind)
        {
            case ResidualKind.Directory:
                if (!Directory.Exists(item.Target)) throw new DirectoryNotFoundException(item.Target);
                item.BackupPath = Path.Combine(directory, new DirectoryInfo(item.Target).Name);
                CopyDirectory(item.Target, item.BackupPath);
                break;
            case ResidualKind.File:
                if (!File.Exists(item.Target)) throw new FileNotFoundException(item.Target);
                item.BackupPath = Path.Combine(directory, Path.GetFileName(item.Target));
                File.Copy(item.Target, item.BackupPath, true);
                break;
            case ResidualKind.RegistryValue:
            case ResidualKind.FirewallRule:
                item.BackupPath = Path.Combine(directory, "registry.reg");
                ExportRegistry(item, item.BackupPath);
                item.RegistrySnapshotValue = ReadCurrentRegistryValue(item);
                break;
            case ResidualKind.RegistryKey:
                item.BackupPath = Path.Combine(directory, "registry.reg");
                ExportRegistry(item, item.BackupPath);
                break;
            case ResidualKind.Service:
                var snapshot = ReadServiceSnapshot(item);
                item.BackupPath = Path.Combine(directory, "service.json");
                JsonStore.Save(item.BackupPath, snapshot);
                // 注册表导出作为兜底回滚快照。
                ExportRegistry(item, Path.Combine(directory, "registry.reg"));
                break;
            case ResidualKind.ScheduledTask:
                item.BackupPath = Path.Combine(directory, "task.xml");
                var xml = Run("schtasks.exe", ["/Query", "/TN", item.Target, "/XML"], Encoding.Unicode);
                if (xml.ExitCode != 0) throw new InvalidOperationException(xml.Error);
                File.WriteAllText(item.BackupPath, xml.Output, Encoding.Unicode);
                break;
        }
    }

    private static void DeleteItem(ResidualItem item, SoftwareProfile profile)
    {
        switch (item.Kind)
        {
            case ResidualKind.Directory:
                if (!Directory.Exists(item.Target)) return;
                FileSystem.DeleteDirectory(item.Target, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                break;
            case ResidualKind.File:
                if (!File.Exists(item.Target)) return;
                FileSystem.DeleteFile(item.Target, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                break;
            case ResidualKind.RegistryValue:
            case ResidualKind.FirewallRule:
                using (var baseKey = OpenBase(item))
                using (var key = baseKey.OpenSubKey(item.RegistryKeyPath, true) ?? throw new InvalidOperationException("注册表键不存在或没有写权限"))
                    key.DeleteValue(item.RegistryValueName, false);
                break;
            case ResidualKind.RegistryKey:
                using (var baseKey = OpenBase(item))
                    baseKey.DeleteSubKeyTree(item.RegistryKeyPath, false);
                break;
            case ResidualKind.EnvironmentVariable:
                using (var baseKey = OpenBase(item))
                using (var key = baseKey.OpenSubKey(item.RegistryKeyPath, true) ?? throw new InvalidOperationException("环境变量键没有写权限"))
                    key.SetValue(item.EnvironmentName, item.EnvironmentNewValue, key.GetValueKind(item.EnvironmentName));
                break;
            case ResidualKind.Service:
                RunChecked("sc.exe", ["stop", item.Target], allowFailure: true);
                RunChecked("sc.exe", ["delete", item.Target]);
                break;
            case ResidualKind.ScheduledTask:
                RunChecked("schtasks.exe", ["/Delete", "/TN", item.Target, "/F"]);
                break;
        }
    }

    private static void RestoreItem(UninstallPlan plan, ResidualItem item, bool forceRestore = false)
    {
        switch (item.Kind)
        {
            case ResidualKind.Directory:
                CopyDirectory(item.BackupPath, item.Target, skipLockedExisting: true);
                break;
            case ResidualKind.File:
                Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
                File.Copy(item.BackupPath, item.Target, true);
                break;
            case ResidualKind.RegistryValue:
            case ResidualKind.FirewallRule:
                if (HasRegistryValueConflict(item))
                {
                    item.ConflictDetected = true;
                    if (!forceRestore) return;
                }
                RunChecked("reg.exe", ["import", item.BackupPath]);
                item.ConflictDetected = false;
                break;
            case ResidualKind.RegistryKey:
                if (HasRegistryKeyConflict(item))
                {
                    item.ConflictDetected = true;
                    if (!forceRestore) return;
                }
                RunChecked("reg.exe", ["import", item.BackupPath]);
                item.ConflictDetected = false;
                break;
            case ResidualKind.Service:
                RestoreService(item);
                break;
            case ResidualKind.EnvironmentVariable:
                using (var baseKey = OpenBase(item))
                using (var key = baseKey.OpenSubKey(item.RegistryKeyPath, true) ?? baseKey.CreateSubKey(item.RegistryKeyPath, true))
                    key.SetValue(item.EnvironmentName, item.EnvironmentOriginalValue, RegistryValueKind.ExpandString);
                break;
            case ResidualKind.ScheduledTask:
                RunChecked("schtasks.exe", ["/Create", "/TN", item.Target, "/XML", item.BackupPath, "/F"]);
                break;
        }
    }

    // 注册表值仍存在且与删除前快照不一致，判定被第三方改动；值已被删除或键已不存在则无冲突。
    internal static bool HasRegistryValueConflict(ResidualItem item)
    {
        try
        {
            using var baseKey = OpenBase(item);
            using var key = baseKey.OpenSubKey(item.RegistryKeyPath);
            if (key is null) return false;
            if (!key.GetValueNames().Contains(item.RegistryValueName, StringComparer.OrdinalIgnoreCase)) return false;
            var current = ReadCurrentRegistryValue(item);
            return !string.Equals(current, item.RegistrySnapshotValue, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // 配置键在删除后被第三方重新创建，判定冲突；键仍不存在则无冲突。
    internal static bool HasRegistryKeyConflict(ResidualItem item)
    {
        try
        {
            using var baseKey = OpenBase(item);
            using var key = baseKey.OpenSubKey(item.RegistryKeyPath);
            return key is not null;
        }
        catch { return false; }
    }

    private static string ReadCurrentRegistryValue(ResidualItem item)
    {
        try
        {
            using var baseKey = OpenBase(item);
            using var key = baseKey.OpenSubKey(item.RegistryKeyPath);
            if (key is null) return "";
            var raw = key.GetValue(item.RegistryValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return raw is string[] array ? string.Join("\n", array) : raw as string ?? "";
        }
        catch { return ""; }
    }

    private static ServiceSnapshot ReadServiceSnapshot(ResidualItem item)
    {
        using var baseKey = OpenBase(item);
        using var key = baseKey.OpenSubKey(item.RegistryKeyPath) ?? throw new InvalidOperationException("服务键不存在或没有写权限");
        static string MultiString(RegistryKey key, string name)
        {
            var raw = key.GetValue(name) as string[];
            return raw is null ? "" : string.Join(' ', raw);
        }
        return new ServiceSnapshot
        {
            ServiceName = item.Target,
            DisplayName = key.GetValue("DisplayName") as string ?? item.Target,
            ImagePath = key.GetValue("ImagePath") as string ?? "",
            Type = Convert.ToInt32(key.GetValue("Type") ?? 16),
            Start = Convert.ToInt32(key.GetValue("Start") ?? 3),
            ErrorControl = Convert.ToInt32(key.GetValue("ErrorControl") ?? 1),
            Group = key.GetValue("Group") as string ?? "",
            DependOnService = MultiString(key, "DependOnService"),
            DependOnGroup = MultiString(key, "DependOnGroup"),
            ObjectName = key.GetValue("ObjectName") as string ?? "",
            Description = key.GetValue("Description") as string ?? ""
        };
    }

    private static void RestoreService(ResidualItem item)
    {
        var snapshot = JsonStore.Load<ServiceSnapshot>(item.BackupPath);
        if (string.IsNullOrWhiteSpace(snapshot.ServiceName)) throw new InvalidOperationException("服务快照缺少服务名");

        // 服务已存在则不覆盖，避免改动第三方重建的配置。
        try
        {
            using var baseKey = OpenBase(item);
            using var existing = baseKey.OpenSubKey(item.RegistryKeyPath);
            if (existing is not null) return;
        }
        catch { }

        var startArg = snapshot.Start switch
        {
            0 => "boot", 1 => "system", 2 => "auto", 3 => "demand", 4 => "disabled", _ => "demand"
        };
        var typeArg = snapshot.Type switch
        {
            1 => "own", 2 => "share", 16 => "kernel", 32 => "filesys", 64 => "rec", _ => "own"
        };
        var createArgs = new List<string> { "create", snapshot.ServiceName, "binPath=", snapshot.ImagePath, "type=", typeArg, "start=", startArg };
        if (!string.IsNullOrWhiteSpace(snapshot.DisplayName)) { createArgs.Add("DisplayName="); createArgs.Add(snapshot.DisplayName); }
        if (!string.IsNullOrWhiteSpace(snapshot.ObjectName)) { createArgs.Add("obj="); createArgs.Add(snapshot.ObjectName); }
        RunChecked("sc.exe", createArgs);

        var configArgs = new List<string> { "config", snapshot.ServiceName };
        if (!string.IsNullOrWhiteSpace(snapshot.Group)) { configArgs.Add("group="); configArgs.Add(snapshot.Group); }
        if (!string.IsNullOrWhiteSpace(snapshot.DependOnService)) { configArgs.Add("depend="); configArgs.Add(snapshot.DependOnService); }
        if (!string.IsNullOrWhiteSpace(snapshot.DependOnGroup)) { configArgs.Add("depend="); configArgs.Add(snapshot.DependOnGroup); }
        if (!string.IsNullOrWhiteSpace(snapshot.Description)) { configArgs.Add("description="); configArgs.Add(snapshot.Description); }
        if (configArgs.Count > 2) RunChecked("sc.exe", configArgs);
    }

    // 备份完整性校验：删除前置条件。目录比对文件数与总字节，文件比对长度与 SHA256，注册表/任务比对导出内容。
    private static void VerifyBackup(UninstallPlan plan, ResidualItem item)
    {
        if (string.IsNullOrWhiteSpace(item.BackupPath)) throw new InvalidOperationException("备份路径为空");
        switch (item.Kind)
        {
            case ResidualKind.Directory:
                if (!Directory.Exists(item.Target)) break;
                var (sourceFiles, sourceBytes) = DirectoryStats(item.Target);
                var (backupFiles, backupBytes) = DirectoryStats(item.BackupPath);
                if (sourceFiles != backupFiles || sourceBytes != backupBytes)
                    throw new InvalidOperationException($"目录副本不一致（源 {sourceFiles} 文件/{sourceBytes} 字节，备份 {backupFiles} 文件/{backupBytes} 字节）");
                break;
            case ResidualKind.File:
                if (!File.Exists(item.Target)) break;
                var source = new FileInfo(item.Target);
                var backup = new FileInfo(item.BackupPath);
                if (!backup.Exists || source.Length != backup.Length || !Sha256(item.Target).Equals(Sha256(item.BackupPath), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("文件副本长度或 SHA256 不一致");
                break;
            case ResidualKind.RegistryValue:
            case ResidualKind.RegistryKey:
            case ResidualKind.EnvironmentVariable:
            case ResidualKind.FirewallRule:
                if (!File.Exists(item.BackupPath) || new FileInfo(item.BackupPath).Length == 0 ||
                    !File.ReadAllText(item.BackupPath).Contains(item.RegistryKeyPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("注册表导出为空或不包含目标键");
                break;
            case ResidualKind.Service:
                if (!File.Exists(item.BackupPath) || new FileInfo(item.BackupPath).Length == 0)
                    throw new InvalidOperationException("服务快照为空");
                var serviceSnapshot = JsonStore.Load<ServiceSnapshot>(item.BackupPath);
                if (string.IsNullOrWhiteSpace(serviceSnapshot.ServiceName) || string.IsNullOrWhiteSpace(serviceSnapshot.ImagePath))
                    throw new InvalidOperationException("服务快照缺少服务名或 ImagePath");
                break;
            case ResidualKind.ScheduledTask:
                if (!File.Exists(item.BackupPath) || new FileInfo(item.BackupPath).Length == 0 ||
                    !File.ReadAllText(item.BackupPath).Contains(Path.GetFileName(item.Target), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("任务 XML 导出为空或不包含任务名");
                break;
        }
    }

    private static (int Files, long Bytes) DirectoryStats(string root)
    {
        var files = 0;
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                files++;
                bytes += new FileInfo(file).Length;
            }
            foreach (var child in Directory.EnumerateDirectories(directory))
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
        }
        return (files, bytes);
    }

    private static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    private static bool IsSharingViolation(Exception ex) => ex switch
    {
        IOException io when (uint)(io.HResult & 0xFFFF) is 32 or 33 => true,
        IOException => true,
        UnauthorizedAccessException => true,
        _ => false
    };

    private static RegistryKey OpenBase(ResidualItem item)
    {
        var view = item.RegistryView == 32 ? RegistryView.Registry32 : RegistryView.Registry64;
        return RegistryKey.OpenBaseKey(ResidualScanner.ParseHive(item.RegistryHive), view);
    }

    private static void ExportRegistry(ResidualItem item, string destination)
    {
        var arguments = new List<string> { "export", $@"{item.RegistryHive}\{item.RegistryKeyPath}", destination, "/y" };
        if (item.RegistryView == 32) arguments.Add("/reg:32");
        if (item.RegistryView == 64) arguments.Add("/reg:64");
        RunChecked("reg.exe", arguments);
    }

    private static void StopProfileProcesses(SoftwareProfile profile)
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == Environment.ProcessId || RunningModuleHolders.IsSystemCritical(process.ProcessName)) continue;
                var owns = false;
                try
                {
                    var file = process.MainModule?.FileName;
                    owns = !string.IsNullOrWhiteSpace(file) && PathSafety.IsUnder(file, profile.InstallRoot);
                }
                catch { }
                if (!owns)
                {
                    // 主程序不在软件目录、但加载了目录内 DLL 的进程同样结束（系统关键进程除外）。
                    try { owns = process.Modules.Cast<ProcessModule>().Any(x => PathSafety.IsUnder(x.FileName ?? "", profile.InstallRoot)); }
                    catch { }
                }
                if (!owns) continue;
                process.CloseMainWindow();
                if (!process.WaitForExit(2000)) process.Kill(true);
                process.WaitForExit(3000);
            }
            catch { }
            finally { process.Dispose(); }
        }
    }

    private static void CopyDirectory(string source, string destination, bool skipLockedExisting = false)
    {
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException(source);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
            var destinationFile = Path.Combine(destination, Path.GetFileName(file));
            try { File.Copy(file, destinationFile, true); }
            catch (IOException) when (skipLockedExisting && File.Exists(destinationFile))
            {
                // 回滚场景：原文件被占用但从未被删除，内容仍在原位，跳过覆盖。
            }
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)), skipLockedExisting);
        }
    }

    private static void RunChecked(string fileName, IEnumerable<string> arguments, bool allowFailure = false)
    {
        var result = Run(fileName, arguments);
        if (!allowFailure && result.ExitCode != 0) throw new InvalidOperationException($"{fileName} 退出码 {result.ExitCode}：{result.Error}{result.Output}");
    }

    private static (int ExitCode, string Output, string Error) Run(string fileName, IEnumerable<string> arguments, Encoding? outputEncoding = null)
    {
        var start = new ProcessStartInfo { FileName = fileName, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        if (outputEncoding is not null) start.StandardOutputEncoding = outputEncoding;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"无法启动 {fileName}");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Trim(), error.Trim());
    }
}
