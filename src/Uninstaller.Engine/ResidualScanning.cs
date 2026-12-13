using System.Runtime.InteropServices;
using Microsoft.Win32;
using Uninstaller.Core;

namespace Uninstaller.Engine;

public sealed class ResidualScanner
{
    public List<ResidualItem> Scan(SoftwareProfile profile, ScanOptions options, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var items = new List<ResidualItem>();
        items.AddRange(ScanFiles(profile));
        items.AddRange(ScanRecentShortcuts(profile));
        if (options.IncludeRegistry)
        {
            progress?.Report("正在反查注册表中的完整路径引用");
            items.AddRange(ScanRegistry(profile, options.MaxRegistryResults, cancellationToken));
            progress?.Report("正在检查防火墙规则残留");
            items.AddRange(ScanFirewallRules(profile));
        }
        if (options.IncludeServicesAndTasks)
        {
            progress?.Report("正在检查服务和计划任务");
            items.AddRange(ScanServices(profile));
            items.AddRange(ScanScheduledTasks(profile));
        }
        if (options.IncludeEnvironment) items.AddRange(ScanEnvironment(profile));
        return items.GroupBy(x => $"{x.Kind}|{x.RegistryHive}|{(x.RegistryHive == "HKEY_CURRENT_USER" ? 0 : x.RegistryView)}|{x.RegistryKeyPath}|{x.RegistryValueName}|{x.Target}", StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First()).ToList();
    }

    private static List<ResidualItem> ScanFiles(SoftwareProfile profile)
    {
        var result = new List<ResidualItem>();
        if (Directory.Exists(profile.InstallRoot)) result.Add(new ResidualItem
        {
            Kind = ResidualKind.Directory,
            Target = profile.InstallRoot,
            Description = "软件主目录",
            Evidence = $"主程序：{profile.PrimaryExe}"
        });

        var names = new[] { profile.ProductName, profile.Publisher, profile.Name }
            .Where(x => !string.IsNullOrWhiteSpace(x) && x.Trim().Length >= 3)
            .Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Low"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            foreach (var name in names)
            {
                var direct = Path.Combine(root, name);
                if (Directory.Exists(direct)) AddDataDirectory(result, direct, $"目录名与软件标识精确匹配：{name}");
                var nested = Path.Combine(root, profile.Publisher, profile.ProductName);
                if (!string.IsNullOrWhiteSpace(profile.Publisher) && !string.IsNullOrWhiteSpace(profile.ProductName) && Directory.Exists(nested))
                    AddDataDirectory(result, nested, "发布者/产品名目录与版本信息精确匹配");
            }
        }
        return result.GroupBy(x => x.Target, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
    }

    private static void AddDataDirectory(List<ResidualItem> result, string path, string evidence)
        => result.Add(new ResidualItem { Kind = ResidualKind.Directory, Target = path, Description = "软件配置或数据目录", Evidence = evidence });

    // Recent 中目标指向软件目录内程序的快捷方式：备份后可删；其余痕迹（跳转列表/预读取）仅展示。
    private static IEnumerable<ResidualItem> ScanRecentShortcuts(SoftwareProfile profile)
    {
        var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (!Directory.Exists(recent)) yield break;
        IEnumerable<string> shortcuts;
        try { shortcuts = Directory.EnumerateFiles(recent, "*.lnk", SearchOption.TopDirectoryOnly).ToList(); }
        catch { yield break; }
        foreach (var shortcut in shortcuts)
        {
            var target = ShortcutResolver.Resolve(shortcut);
            if (string.IsNullOrWhiteSpace(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (!PathSafety.IsUnder(target, profile.InstallRoot)) continue;
            yield return new ResidualItem
            {
                Kind = ResidualKind.File,
                Target = shortcut,
                Description = "最近使用记录中指向该软件的快捷方式",
                Evidence = $"快捷方式目标：{target}"
            };
        }
    }

    // 防火墙规则不在 Software 递归范围内，单独扫描；只命中 App 路径位于软件目录内的具体规则值。
    private static IEnumerable<ResidualItem> ScanFirewallRules(SoftwareProfile profile)
    {
        const string policyRoot = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
        var ruleKeys = new[]
        {
            @"FirewallRules",
            @"DomainProfile\AuthorizedApplications\List",
            @"StandardProfile\AuthorizedApplications\List"
        };
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        foreach (var relative in ruleKeys)
        {
            var keyPath = $@"{policyRoot}\{relative}";
            RegistryKey? key = null;
            try { key = baseKey.OpenSubKey(keyPath); } catch { }
            if (key is null) continue;
            using (key)
            {
                foreach (var valueName in key.GetValueNames())
                {
                    string text;
                    try
                    {
                        if (key.GetValueKind(valueName) is not (RegistryValueKind.String or RegistryValueKind.ExpandString)) continue;
                        text = key.GetValue(valueName) as string ?? "";
                    }
                    catch { continue; }
                    var app = ExtractFirewallAppPath(text);
                    if (app.Length == 0 || !PathSafety.IsUnder(app, profile.InstallRoot)) continue;
                    yield return new ResidualItem
                    {
                        Kind = ResidualKind.FirewallRule,
                        Target = $@"HKEY_LOCAL_MACHINE\{keyPath} :: {(string.IsNullOrEmpty(valueName) ? "(默认)" : valueName)}",
                        Description = "防火墙规则引用该软件目录内的程序",
                        Evidence = text.Length > 500 ? text[..500] + "…" : text,
                        RegistryHive = "HKEY_LOCAL_MACHINE",
                        RegistryKeyPath = keyPath,
                        RegistryValueName = valueName,
                        RegistryView = (int)RegistryView.Registry64
                    };
                }
            }
        }
    }

    // 兼容两种格式：旧式授权列表 "C:\app.exe:*:Enabled:名称"；新式规则 "v2.30|...|App=C:\app.exe|..."。
    internal static string ExtractFirewallAppPath(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        foreach (var segment in text.Split('|'))
        {
            var candidate = segment.Trim();
            if (candidate.StartsWith("App=", StringComparison.OrdinalIgnoreCase)) candidate = candidate[4..].Trim();
            if (candidate.Length < 4 || candidate[1] != ':' || !char.IsAsciiLetter(candidate[0])) continue;
            var suffix = candidate.IndexOf(":*", StringComparison.Ordinal);
            if (suffix > 2) candidate = candidate[..suffix];
            return candidate.TrimEnd('\\');
        }
        return "";
    }

    // 跳转列表与预读取：证据不足以精确归属，仅作为提示展示，不进入可删除清单。
    public static List<string> CollectTraceNotes(SoftwareProfile profile)
    {
        var notes = new List<string>();
        try
        {
            var automatic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Recent), "AutomaticDestinations");
            if (Directory.Exists(automatic))
            {
                var since = DateTime.Now.AddDays(-30);
                var hits = Directory.EnumerateFiles(automatic, "*.automaticDestinations-ms")
                    .Where(x => { try { return File.GetLastWriteTime(x) >= since; } catch { return false; } })
                    .Take(3).Select(Path.GetFileName).ToList();
                if (hits.Count > 0) notes.Add($"跳转列表可能存在使用痕迹（按修改时间弱匹配，仅展示不删除）：{string.Join("、", hits)}");
            }
        }
        catch { }
        try
        {
            var prefetch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
            var exeName = Path.GetFileNameWithoutExtension(profile.PrimaryExe);
            if (exeName.Length > 0 && Directory.Exists(prefetch))
            {
                var hits = Directory.EnumerateFiles(prefetch, exeName.ToUpperInvariant() + "*.pf").Take(3).Select(Path.GetFileName).ToList();
                if (hits.Count > 0) notes.Add($"预读取痕迹（系统管理目录，仅展示不删除）：{string.Join("、", hits)}");
            }
        }
        catch { }
        return notes;
    }

    private static IEnumerable<ResidualItem> ScanRegistry(SoftwareProfile profile, int maximum, CancellationToken cancellationToken)
    {
        var results = new List<ResidualItem>();
        var roots = new[]
        {
            (RegistryHive.CurrentUser, @"Software"),
            (RegistryHive.CurrentUser, @"Software\Classes"),
            (RegistryHive.LocalMachine, @"Software"),
            (RegistryHive.LocalMachine, @"Software\Classes")
        };
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var root in roots)
        {
            if (results.Count >= maximum) break;
            using var baseKey = RegistryKey.OpenBaseKey(root.Item1, view);
            using var key = baseKey.OpenSubKey(root.Item2);
            if (key is not null) SearchRegistryKey(key, root.Item1, view, root.Item2, profile, results, maximum, cancellationToken);
        }

        // Configuration keys without path-valued settings are only offered for manual confirmation.
        if (!string.IsNullOrWhiteSpace(profile.Publisher) && !string.IsNullOrWhiteSpace(profile.ProductName))
        {
            var relative = $@"Software\{profile.Publisher}\{profile.ProductName}";
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(relative);
                if (key is null) continue;
                results.Add(new ResidualItem
                {
                    Kind = ResidualKind.RegistryKey,
                    Target = $@"{HiveName(hive)}\{relative}",
                    Description = "发布者/产品名精确匹配的软件配置键",
                    Evidence = $"{profile.Publisher}\\{profile.ProductName}",
                    RegistryHive = HiveName(hive),
                    RegistryKeyPath = relative,
                    RegistryView = (int)view
                });
            }
        }
        return results;
    }

    private static void SearchRegistryKey(RegistryKey key, RegistryHive hive, RegistryView view, string path, SoftwareProfile profile,
        List<ResidualItem> results, int maximum, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (results.Count >= maximum) return;
        try
        {
            foreach (var valueName in key.GetValueNames())
            {
                if (results.Count >= maximum) break;
                var kind = key.GetValueKind(valueName);
                if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString or RegistryValueKind.MultiString)) continue;
                var raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                var text = raw is string[] array ? string.Join("\n", array) : raw as string ?? "";
                if (!ReferencesProfile(text, profile)) continue;
                results.Add(new ResidualItem
                {
                    Kind = ResidualKind.RegistryValue,
                    Target = $@"{HiveName(hive)}\{path} :: {(string.IsNullOrEmpty(valueName) ? "(默认)" : valueName)}",
                    Description = "注册表值数据包含软件完整路径",
                    Evidence = text.Length > 500 ? text[..500] + "…" : text,
                    RegistryHive = HiveName(hive),
                    RegistryKeyPath = path,
                    RegistryValueName = valueName,
                    RegistryView = (int)view
                });
            }
            foreach (var childName in key.GetSubKeyNames())
            {
                if (results.Count >= maximum) break;
                using var child = key.OpenSubKey(childName);
                if (child is not null) SearchRegistryKey(child, hive, view, $@"{path}\{childName}", profile, results, maximum, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    private static IEnumerable<ResidualItem> ScanServices(SoftwareProfile profile)
    {
        var results = new List<ResidualItem>();
        const string services = @"SYSTEM\CurrentControlSet\Services";
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var root = baseKey.OpenSubKey(services);
            if (root is null) continue;
            foreach (var name in root.GetSubKeyNames())
            {
                try
                {
                    using var key = root.OpenSubKey(name);
                    var imagePath = key?.GetValue("ImagePath") as string ?? "";
                    if (!ReferencesProfile(imagePath, profile)) continue;
                    results.Add(new ResidualItem
                    {
                        Kind = ResidualKind.Service,
                        Target = name,
                        Description = "服务 ImagePath 指向该软件",
                        Evidence = imagePath,
                        RegistryHive = "HKEY_LOCAL_MACHINE",
                        RegistryKeyPath = $@"{services}\{name}",
                        RegistryView = (int)view
                    });
                }
                catch { }
            }
        }
        return results;
    }

    private static IEnumerable<ResidualItem> ScanScheduledTasks(SoftwareProfile profile)
    {
        var result = new List<ResidualItem>();
        object? service = null;
        object? root = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return result;
            service = Activator.CreateInstance(type);
            dynamic dynamicService = service!;
            dynamicService.Connect();
            root = dynamicService.GetFolder("\\");
            CollectTasks(root, profile, result);
        }
        catch { }
        finally
        {
            if (root is not null) Marshal.FinalReleaseComObject(root);
            if (service is not null) Marshal.FinalReleaseComObject(service);
        }
        return result;
    }

    private static void CollectTasks(object folder, SoftwareProfile profile, List<ResidualItem> result)
    {
        dynamic dynamicFolder = folder;
        dynamic tasks = dynamicFolder.GetTasks(1);
        try
        {
            foreach (var task in tasks)
            {
                try
                {
                    dynamic dynamicTask = task;
                    string name = dynamicTask.Path;
                    dynamic definition = dynamicTask.Definition;
                    dynamic actions = definition.Actions;
                    foreach (var action in actions)
                    {
                        string actionPath = "";
                        string arguments = "";
                        try { actionPath = action.Path; arguments = action.Arguments; } catch { }
                        if (ReferencesProfile(actionPath + " " + arguments, profile))
                        {
                            result.Add(new ResidualItem { Kind = ResidualKind.ScheduledTask, Target = name, Description = "计划任务动作引用该软件", Evidence = $"{actionPath} {arguments}".Trim() });
                            break;
                        }
                    }
                }
                catch { }
                finally { if (task is not null) Marshal.FinalReleaseComObject(task); }
            }
        }
        finally { if (tasks is not null) Marshal.FinalReleaseComObject(tasks); }

        dynamic folders = dynamicFolder.GetFolders(0);
        try
        {
            foreach (var child in folders)
            {
                try { CollectTasks(child, profile, result); }
                catch { }
                finally { if (child is not null) Marshal.FinalReleaseComObject(child); }
            }
        }
        finally { if (folders is not null) Marshal.FinalReleaseComObject(folders); }
    }

    private static IEnumerable<ResidualItem> ScanEnvironment(SoftwareProfile profile)
    {
        var locations = new[]
        {
            (RegistryHive.CurrentUser, @"Environment"),
            (RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment")
        };
        foreach (var location in locations)
        {
            using var baseKey = RegistryKey.OpenBaseKey(location.Item1, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(location.Item2);
            if (key is null) continue;
            foreach (var name in key.GetValueNames())
            {
                var original = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (string.IsNullOrWhiteSpace(original) || !ReferencesProfile(original, profile)) continue;
                var kept = original.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(entry => !PathSafety.IsUnder(ExpandPath(entry), profile.InstallRoot) && !entry.Equals(profile.PrimaryExe, StringComparison.OrdinalIgnoreCase));
                var updated = string.Join(';', kept);
                yield return new ResidualItem
                {
                    Kind = ResidualKind.EnvironmentVariable,
                    Target = $@"{HiveName(location.Item1)}\{location.Item2} :: {name}",
                    Description = "仅移除指向软件目录的环境变量条目",
                    Evidence = original,
                    RegistryHive = HiveName(location.Item1),
                    RegistryKeyPath = location.Item2,
                    RegistryValueName = name,
                    RegistryView = (int)RegistryView.Registry64,
                    EnvironmentName = name,
                    EnvironmentOriginalValue = original,
                    EnvironmentNewValue = updated
                };
            }
        }
    }

    private static string ExpandPath(string value)
    {
        try { return PathSafety.Normalize(Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'))); }
        catch { return value; }
    }

    private static bool ReferencesProfile(string value, SoftwareProfile profile)
        => !string.IsNullOrWhiteSpace(value) &&
           ((!string.IsNullOrWhiteSpace(profile.PrimaryExe) && value.Contains(profile.PrimaryExe, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(profile.InstallRoot) && value.Contains(profile.InstallRoot, StringComparison.OrdinalIgnoreCase)));

    internal static string HiveName(RegistryHive hive) => hive switch
    {
        RegistryHive.CurrentUser => "HKEY_CURRENT_USER",
        RegistryHive.LocalMachine => "HKEY_LOCAL_MACHINE",
        RegistryHive.ClassesRoot => "HKEY_CLASSES_ROOT",
        RegistryHive.Users => "HKEY_USERS",
        _ => hive.ToString()
    };

    internal static RegistryHive ParseHive(string hive) => hive switch
    {
        "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
        "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
        "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
        "HKEY_USERS" => RegistryHive.Users,
        _ => throw new ArgumentException($"不支持的注册表根键：{hive}")
    };
}
