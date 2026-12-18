namespace Uninstaller.Core;

public sealed class RiskEvaluator
{
    private readonly string _applicationDirectory;
    public RiskEvaluator(string? applicationDirectory = null)
        => _applicationDirectory = applicationDirectory ?? AppContext.BaseDirectory;

    public void Evaluate(ResidualItem item, SoftwareProfile profile)
    {
        switch (item.Kind)
        {
            case ResidualKind.Directory:
            case ResidualKind.File:
                EvaluateFile(item, profile);
                break;
            case ResidualKind.RegistryValue:
                EvaluateRegistryValue(item);
                break;
            case ResidualKind.RegistryKey:
                item.Risk = RiskLevel.Medium;
                item.Verdict = IsSharedRegistryKey(item.RegistryKeyPath)
                    ? ProtectionVerdict.Deny : ProtectionVerdict.RequireConfirmation;
                item.Reason = item.Verdict == ProtectionVerdict.Deny
                    ? "共享或系统注册表键禁止整键删除"
                    : "整键删除必须人工确认";
                break;
            case ResidualKind.Service:
                item.Risk = RiskLevel.Medium;
                item.Verdict = ProtectionVerdict.RequireConfirmation;
                item.Reason = "服务会影响系统启动和其他组件，必须人工确认";
                break;
            case ResidualKind.ScheduledTask:
                item.Risk = RiskLevel.High;
                item.Verdict = ProtectionVerdict.RequireConfirmation;
                item.Reason = "任务动作直接引用主程序，删除前需确认";
                break;
            case ResidualKind.EnvironmentVariable:
                item.Risk = RiskLevel.High;
                item.Verdict = ProtectionVerdict.Allow;
                item.Reason = "仅移除指向该软件目录的条目，其余内容保留";
                break;
            case ResidualKind.FirewallRule:
                item.Risk = RiskLevel.Medium;
                item.Verdict = ProtectionVerdict.RequireConfirmation;
                item.Reason = "防火墙规则属于系统安全策略，仅删除引用该软件的具体规则值（不整键删除），必须人工确认";
                break;
        }

        item.Selected = item.Verdict == ProtectionVerdict.Allow && item.Risk == RiskLevel.High;
    }

    private void EvaluateFile(ResidualItem item, SoftwareProfile profile)
    {
        if (PathSafety.IsProtected(item.Target, _applicationDirectory))
        {
            item.Risk = RiskLevel.Low;
            item.Verdict = ProtectionVerdict.Deny;
            item.Reason = "系统目录或工具自身目录受到硬性保护";
            return;
        }

        if (item.Kind == ResidualKind.File && IsRecentShortcut(item.Target))
        {
            item.Risk = RiskLevel.Medium;
            item.Verdict = ProtectionVerdict.RequireConfirmation;
            item.Reason = "最近使用记录属于用户活动痕迹，默认保留；勾选后仅删除该快捷方式，可回滚";
            return;
        }

        if (PathSafety.IsUserDataLocation(item.Target) && !PathSafety.IsUnder(item.Target, profile.InstallRoot))
        {
            item.Risk = RiskLevel.Medium;
            item.Verdict = ProtectionVerdict.RequireConfirmation;
            item.Reason = "可能包含文档、存档或其他用户数据，默认保留";
            return;
        }

        if (PathSafety.IsUnder(item.Target, profile.InstallRoot))
        {
            if (item.Kind == ResidualKind.Directory && PathsEqual(item.Target, profile.InstallRoot) && ContainsPotentialUserData(profile.InstallRoot))
            {
                item.Risk = RiskLevel.Medium;
                item.Verdict = ProtectionVerdict.RequireConfirmation;
                item.Reason = "主目录中检测到文档、工程、存档或媒体文件，整目录清理默认不勾选";
                return;
            }
            if (profile.Kind != InstallKind.Portable)
            {
                var denied = profile.Kind is InstallKind.Installed or InstallKind.InstalledDomainUnmatched;
                item.Risk = denied ? RiskLevel.Low : RiskLevel.Medium;
                item.Verdict = denied ? ProtectionVerdict.Deny : ProtectionVerdict.RequireConfirmation;
                item.Reason = profile.Kind switch
                {
                    InstallKind.Installed => "安装版软件必须由系统卸载器处理",
                    InstallKind.InstalledDomainUnmatched => "候选位于安装程序目录域，未证明是独立解压软件，禁止整目录清理",
                    _ => "自动候选身份不够明确，必须人工确认，默认不勾选"
                };
                return;
            }
            if (profile.Strength == EvidenceStrength.Medium && item.Kind == ResidualKind.Directory && PathsEqual(item.Target, profile.InstallRoot))
            {
                item.Risk = RiskLevel.Medium;
                item.Verdict = ProtectionVerdict.RequireConfirmation;
                item.Reason = "中等置信度解压包（无快捷方式等直接证据），整目录清理必须人工确认";
                return;
            }
            if (item.Kind == ResidualKind.Directory && PathsEqual(item.Target, profile.InstallRoot) &&
                profile.Category is CandidateCategory.RuntimeSdk or CandidateCategory.DriverPackage or CandidateCategory.Component)
            {
                item.Risk = RiskLevel.Medium;
                item.Verdict = profile.Category == CandidateCategory.Component ? ProtectionVerdict.Deny : ProtectionVerdict.RequireConfirmation;
                item.Reason = profile.Category switch
                {
                    CandidateCategory.Component => "组件目录属于其他软件，禁止独立整目录清理",
                    CandidateCategory.DriverPackage => "驱动/安装包可能影响系统设备，整目录清理必须人工确认",
                    _ => "开发工具/运行时可能被其他项目依赖，整目录清理必须人工确认"
                };
                return;
            }
            item.Risk = RiskLevel.High;
            item.Verdict = ProtectionVerdict.Allow;
            item.Reason = "位于已确认的软件主目录内";
            return;
        }

        if (IsPublisherOnlyDataDirectory(item.Target, profile))
        {
            item.Risk = RiskLevel.Medium;
            item.Verdict = ProtectionVerdict.RequireConfirmation;
            item.Reason = "发布者目录可能包含同厂商其他软件的数据，默认不整目录删除";
            return;
        }

        if (IsApprovedDataDirectory(item.Target, profile))
        {
            item.Risk = RiskLevel.High;
            item.Verdict = ProtectionVerdict.Allow;
            item.Reason = "数据目录与产品名精确匹配，或位于精确匹配的发布者/产品目录中";
            return;
        }

        item.Risk = RiskLevel.Low;
        item.Verdict = ProtectionVerdict.Deny;
        item.Reason = "无法证明目录归属，禁止自动删除";
    }

    private static bool PathsEqual(string left, string right)
    {
        try { return PathSafety.Normalize(left).Equals(PathSafety.Normalize(right), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static bool IsRecentShortcut(string path)
        => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
           PathSafety.IsUnder(path, Environment.GetFolderPath(Environment.SpecialFolder.Recent));

    private static bool ContainsPotentialUserData(string root)
    {
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pdf", ".odt",
            ".jpg", ".jpeg", ".png", ".gif", ".mp3", ".mp4", ".mkv", ".zip", ".7z", ".rar",
            ".sav", ".save", ".sln", ".csproj", ".vbproj", ".py", ".java", ".c", ".cpp", ".h", ".cs"
        };
        try
        {
            var count = 0;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0 && count < 5000)
            {
                var directory = pending.Pop();
                foreach (var file in Directory.EnumerateFiles(directory))
                    if (extensions.Contains(Path.GetExtension(file))) return true;
                    else if (++count >= 5000) break;
                foreach (var child in Directory.EnumerateDirectories(directory))
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
            }
        }
        catch { return true; }
        return false;
    }

    private static bool IsApprovedDataDirectory(string path, SoftwareProfile profile)
    {
        var productNames = new[] { profile.ProductName, profile.Name }
            .Where(x => !string.IsNullOrWhiteSpace(x) && x.Trim().Length >= 3)
            .Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var directoryName = new DirectoryInfo(path).Name;
        if (!productNames.Contains(directoryName, StringComparer.OrdinalIgnoreCase)) return false;

        foreach (var root in DataRoots())
        {
            if (IsDirectChild(path, root)) return true;
            var parent = Directory.GetParent(path);
            if (parent is not null && !string.IsNullOrWhiteSpace(profile.Publisher) &&
                parent.Name.Equals(profile.Publisher.Trim(), StringComparison.OrdinalIgnoreCase) && IsDirectChild(parent.FullName, root)) return true;
        }
        return false;
    }

    private static bool IsPublisherOnlyDataDirectory(string path, SoftwareProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Publisher)) return false;
        var directoryName = new DirectoryInfo(path).Name;
        if (!directoryName.Equals(profile.Publisher.Trim(), StringComparison.OrdinalIgnoreCase) ||
            directoryName.Equals(profile.ProductName.Trim(), StringComparison.OrdinalIgnoreCase) ||
            directoryName.Equals(profile.Name.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        return DataRoots().Any(root => IsDirectChild(path, root));
    }

    private static IEnumerable<string> DataRoots() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Low")
    }.Where(x => !string.IsNullOrWhiteSpace(x));

    private static bool IsDirectChild(string path, string root)
    {
        try { return string.Equals(PathSafety.Normalize(Directory.GetParent(path)?.FullName ?? ""), PathSafety.Normalize(root), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static void EvaluateRegistryValue(ResidualItem item)
    {
        if (IsSharedRegistryKey(item.RegistryKeyPath) &&
            item.RegistryKeyPath.Contains("\\Services\\", StringComparison.OrdinalIgnoreCase))
        {
            item.Risk = RiskLevel.Low;
            item.Verdict = ProtectionVerdict.Deny;
            item.Reason = "系统服务键不通过普通注册表值清理";
            return;
        }
        item.Risk = RiskLevel.High;
        item.Verdict = ProtectionVerdict.Allow;
        item.Reason = "仅删除包含完整软件路径的注册表值，保留所属键及其他值";
    }

    private static bool IsSharedRegistryKey(string keyPath)
    {
        var normalized = keyPath.Replace('/', '\\').Trim('\\');
        return normalized.Equals("Software", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Software\\Microsoft\\Windows", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("SYSTEM\\CurrentControlSet\\Services", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Software\\Classes", StringComparison.OrdinalIgnoreCase);
    }
}
