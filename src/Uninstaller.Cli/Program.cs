using System.Text;
using Uninstaller.Core;
using Uninstaller.Engine;

Console.OutputEncoding = Encoding.UTF8;
var plans = new PlanService();
try { return await RunAsync(args); }
catch (Exception ex)
{
    var log = CrashLog.Write(plans.DataRoot, "命令行未处理异常", ex);
    Console.Error.WriteLine($"错误：{ex.Message}\n诊断日志：{log}");
    return 1;
}

async Task<int> RunAsync(string[] args)
{
    if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { Help(); return 0; }
    switch (args[0].ToLowerInvariant())
    {
        case "scan":
        {
            var options = new ScanOptions();
            var roots = ValuesAfter(args, "--root");
            options.AdditionalRoots.AddRange(roots);
            if (roots.Count > 0) options.IncludeDirectoryScan = args.Contains("--all-dirs");
            options.IncludeSubpackages = !args.Contains("--no-subpackages");
            Console.WriteLine(options.IncludeDirectoryScan ? "扫描范围：快捷方式 + 常见目录 + 各磁盘目录" : $"扫描范围：快捷方式 + 指定目录及其子包（{roots.Count} 个根）");
            var progress = new Progress<string>(Console.WriteLine);
            var result = await Task.Run(() => new DiscoveryService().Discover(options, progress));
            foreach (var profile in result.Profiles)
                Console.WriteLine($"{profile.DisplayName}\n  路径：{profile.InstallRoot}\n  主程序：{profile.PrimaryExe}\n  分类：{DisplayText.Category(profile.Category)}；评分：{profile.Score}；证据强度：{DisplayText.Strength(profile.Strength)}{(profile.NameAmbiguous ? "；名称歧义，请核对" : "")}\n  证据：{string.Join("、", profile.Evidence.Select(x => DisplayText.Source(x.Source)))}");
            foreach (var skipped in result.SkippedInstalled) Console.WriteLine($"已排除安装版：{skipped}");
            foreach (var profile in result.LowConfidenceProfiles) Console.WriteLine($"低置信度（默认不处理）：{profile.DisplayName}\n  路径：{profile.InstallRoot}");
            foreach (var profile in result.InstalledDomainProfiles) Console.WriteLine($"安装域存疑（已隔离）：{profile.DisplayName}\n  路径：{profile.InstallRoot}\n  安装域：{profile.InstallDomain}");
            var file = Path.Combine(plans.DataRoot, "scans", $"scan-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            JsonStore.Save(file, result);
            Console.WriteLine($"共 {result.Profiles.Count(x => x.Strength == EvidenceStrength.High)} 个高置信度候选，{result.Profiles.Count(x => x.Strength == EvidenceStrength.Medium)} 个解压包（需确认），其中运行时/驱动 {result.Profiles.Count(x => x.Category is CandidateCategory.RuntimeSdk or CandidateCategory.DriverPackage)} 个（整目录清理需人工确认）；{result.LowConfidenceProfiles.Count} 个低置信度项，{result.InstalledDomainProfiles.Count} 个安装域存疑；扫描结果：{file}");
            return 0;
        }
        case "plan":
        {
            var root = ValueAfter(args, "--root") ?? throw new ArgumentException("plan 需要 --root <软件目录>");
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
            var profile = new ProfileBuilder().BuildFromRoot(root, null, EvidenceSource.Manual);
            CandidateClassifier.Classify(profile);
            var detector = new InstalledDetector();
            var entries = detector.LoadInstalledEntries();
            var installed = detector.FindInstalledEntry(profile, entries);
            if (installed is not null) throw new InvalidOperationException($"检测到安装版卸载项“{installed}”，本工具不接管，请使用系统卸载器");
            var domain = detector.GetInstallDomain(profile.InstallRoot, entries);
            if (domain.Length > 0) throw new InvalidOperationException($"目录位于安装域“{domain}”且未匹配卸载项，为避免误删已阻止生成计划");
            var options = new ScanOptions
            {
                IncludeDirectoryScan = false,
                IncludeRegistry = !args.Contains("--no-registry"),
                IncludeServicesAndTasks = !args.Contains("--no-tasks"),
                IncludeEnvironment = !args.Contains("--no-env")
            };
            var plan = await Task.Run(() => plans.CreatePlan(profile, options, new Progress<string>(Console.WriteLine)));
            PrintPlan(plan);
            Console.WriteLine($"计划文件：{plans.GetPlanPath(plan)}");
            Console.WriteLine($"确认无误后可执行：execute \"{plans.GetPlanPath(plan)}\" --apply --confirm {plan.OperationId}");
            return 0;
        }
        case "show":
        {
            var plan = plans.LoadPlan(RequiredArg(args));
            PrintPlan(plan);
            return 0;
        }
        case "execute":
        {
            if (!args.Contains("--apply")) throw new ArgumentException("默认仅预览。真实清理必须显式提供 --apply");
            var plan = plans.LoadPlan(RequiredArg(args));
            var confirmation = ValueAfter(args, "--confirm");
            if (confirmation != plan.OperationId) throw new ArgumentException($"必须提供 --confirm {plan.OperationId}");
            var result = await Task.Run(() => new OperationExecutor(plans).Execute(plan, args.Contains("--stop-processes"), new Progress<string>(Console.WriteLine)));
            PrintPlan(result);
            Console.WriteLine($"执行报告：{plans.GetPlanPath(result)}");
            return result.Items.Any(x => x.Status == ExecutionStatus.Failed) ? 2 : 0;
        }
        case "rollback":
        {
            var plan = plans.LoadPlan(RequiredArg(args));
            var confirmation = ValueAfter(args, "--confirm");
            if (confirmation != plan.OperationId) throw new ArgumentException($"必须提供 --confirm {plan.OperationId}");
            var result = await Task.Run(() => new OperationExecutor(plans).Rollback(plan, new Progress<string>(Console.WriteLine)));
            PrintPlan(result);
            return result.Items.Any(x => !string.IsNullOrWhiteSpace(x.Error)) ? 2 : 0;
        }
        case "plans":
            foreach (var path in plans.ListPlans())
            {
                try
                {
                    var p = plans.LoadPlan(path);
                    var status = !p.IsApplied ? "待执行" : p.RolledBackAt.HasValue ? "已回滚" : "已执行";
                    Console.WriteLine($"[{status}] {p.OperationId}  {p.Profile.DisplayName}  {p.BackupDirectory}");
                }
                catch (Exception ex) { Console.WriteLine($"[读取失败] {path}  {ex.Message}"); }
            }
            return 0;
        case "report":
        {
            var plan = plans.LoadPlan(RequiredArg(args));
            var markdown = PlanReport.ToMarkdown(plan);
            var outPath = ValueAfter(args, "--out");
            if (!string.IsNullOrWhiteSpace(outPath))
            {
                var full = Path.GetFullPath(outPath);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, markdown, Encoding.UTF8);
                Console.WriteLine($"报告已导出：{full}");
            }
            else Console.WriteLine(markdown);
            return 0;
        }
        case "update":
        {
            var info = await UpdateChecker.CheckAsync();
            if (info is null)
            {
                Console.WriteLine("未配置更新渠道或当前离线，暂未检查到新版本。");
                return 0;
            }
            Console.WriteLine(info.IsNewer
                ? $"发现新版本：{info.LatestVersion}\r\n下载地址：{info.DownloadUrl}"
                : $"当前已是最新版本：{UpdateChecker.CurrentVersion}");
            if (!string.IsNullOrWhiteSpace(info.Note)) Console.WriteLine($"说明：{info.Note}");
            return 0;
        }
        default:
            Help();
            return 1;
    }
}

static void PrintPlan(UninstallPlan plan)
{
    Console.WriteLine($"\n软件：{plan.Profile.DisplayName}\n操作 ID：{plan.OperationId}\n备份目录：{plan.BackupDirectory}");
    foreach (var warning in plan.Warnings) Console.WriteLine($"提示（仅展示，不会删除）：{warning}");
    foreach (var item in plan.Items)
        Console.WriteLine($"[{(item.Selected ? '√' : ' ')}] {(item.Stage == 1 ? "卸载" : "残留"),-4} {DisplayText.ResidualKind(item.Kind),-6} 风险:{DisplayText.Risk(item.Risk)} {DisplayText.Verdict(item.Verdict),-4} {DisplayText.Status(item.Status),-4}{(item.ConflictDetected ? " 冲突待确认" : "")} {item.Target}\n    依据：{item.Evidence}\n    判定：{item.Reason}{(string.IsNullOrWhiteSpace(item.Error) ? "" : "\n    错误：" + item.Error)}");
}

static string RequiredArg(string[] args) => args.Length > 1 ? args[1] : throw new ArgumentException("缺少计划文件或操作 ID");
static string? ValueAfter(string[] args, string name)
{
    var index = Array.FindIndex(args, x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
static List<string> ValuesAfter(string[] args, string name)
{
    var values = new List<string>();
    for (var i = 0; i < args.Length - 1; i++) if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) values.Add(args[i + 1]);
    return values;
}
static void Help() => Console.WriteLine("""
解压软件卸载工具（默认只扫描，不删除）

scan [--root <目录>] [--all-dirs]       扫描候选；指定 root 时默认递归识别其子包
     [--no-subpackages]                 关闭指定目录的子包递归
plan --root <目录> [--no-registry]      生成清理计划，默认勾选高置信度安全项
     [--no-tasks] [--no-env]            覆盖主目录、数据目录、注册表、防火墙规则、
                                        最近使用快捷方式、服务、任务、环境变量
show <计划文件|操作ID>                  查看计划与每项证据
execute <计划文件|操作ID> --apply       备份并清理勾选项；软件仍在运行且未加
     --confirm <操作ID> [--stop-processes]  --stop-processes 时自动阻止清理主目录
rollback <计划文件|操作ID> --confirm <操作ID>  从备份回滚
plans                                   列出历史计划
report <计划文件|操作ID> [--out <文件>]  导出 Markdown 预览报告
update                                  静默检查新版本（仅提示，不自动下载）

完整清理 HKLM、服务或系统环境变量时，请以管理员身份运行。
""");
