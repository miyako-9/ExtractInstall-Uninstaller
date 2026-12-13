using Uninstaller.Core;

namespace Uninstaller.Engine;

public static class CandidateAggregator
{
    private static readonly HashSet<string> ComponentDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin64", "lib", "libs", "resources", "resource", "cef", "locales", "locale", "data", "config",
        "assets", "runtime", "runtimes", "plugins", "plugin", "modules", "module", "helpers", "helper",
        "crashpad", "update", "updater", "redist", "redistributable", "common", "support",
        "nodejs", "node_modules", "engines", "backup", "backups", "patch", "patches",
        "备份", "原版备份", "补丁", "汉化补丁", "汉化补丁备份", "破解补丁", "破解补丁备份", "squirreltemp"
    };

    private static readonly HashSet<string> ComponentExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "unins", "unins000", "uninstall", "uninstaller", "uninst", "setup", "install", "installer", "inst",
        "update", "updater", "upgrade", "crash", "crashhandler", "crashreporter", "bugreport",
        "helper", "broker", "service", "tray", "launcher", "bootmenu",
        "node", "npm", "npx", "7za", "7zr", "filepack", "filepack31", "filecheck",
        "opensavefolder", "resetconfig", "unitycrashhandler64", "unitycrashhandler32",
        "assistant", "linguist", "lconvert", "lrelease", "lupdate", "qtwebengineprocess", "miniunz", "minizip", "meta"
    };

    public static List<SoftwareProfile> Aggregate(IEnumerable<SoftwareProfile> profiles)
    {
        var items = profiles.GroupBy(x => x.InstallRoot, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
        foreach (var profile in items) profile.GroupKey = BuildGroupKey(profile);

        foreach (var child in items.OrderByDescending(x => x.InstallRoot.Length).ToList())
        {
            if (!items.Contains(child) || child.Evidence.Any(x => x.Source == EvidenceSource.Manual)) continue;
            var parent = items.Where(x => x != child && IsAncestor(x.InstallRoot, child.InstallRoot))
                .Where(x => HasSameIdentity(x, child) || (IsComponentProfile(child) && child.GroupKey.Length == 0))
                .OrderByDescending(x => x.InstallRoot.Length).FirstOrDefault();
            if (parent is null) continue;
            Merge(parent, child);
            items.Remove(child);
        }
        return items;
    }

    public static bool IsComponentDirectory(string path)
        => ComponentDirectories.Contains(new DirectoryInfo(path).Name) || IsVersionDirectory(new DirectoryInfo(path).Name);

    public static bool IsComponentExecutable(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return ComponentExecutables.Any(component => name.Equals(component, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(component + "-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(component + "_", StringComparison.OrdinalIgnoreCase)) ||
            name.Contains("notifsys", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("notification", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("crashreporter", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("crashhandler", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("patch", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("_patch", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("patch_", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("crack", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("补丁") || name.Contains("設定") || name.Contains("卸载");
    }

    public static string BuildGroupKey(SoftwareProfile profile)
    {
        var product = InstalledDetector.NormalizeIdentity(profile.ProductName);
        var publisher = InstalledDetector.NormalizeIdentity(profile.Publisher);
        return product.Length > 0 && publisher.Length > 0 ? $"{publisher}|{product}" : "";
    }

    private static bool IsComponentProfile(SoftwareProfile profile)
        => IsComponentDirectory(profile.InstallRoot) ||
           (!string.IsNullOrWhiteSpace(profile.PrimaryExe) && IsComponentExecutable(profile.PrimaryExe));

    private static bool HasSameIdentity(SoftwareProfile left, SoftwareProfile right)
        => left.GroupKey.Length > 0 && right.GroupKey.Length > 0 && left.GroupKey == right.GroupKey;

    private static bool IsAncestor(string parent, string child)
    {
        try { return !PathSafety.Normalize(parent).Equals(PathSafety.Normalize(child), StringComparison.OrdinalIgnoreCase) && PathSafety.IsUnder(child, parent); }
        catch { return false; }
    }

    private static void Merge(SoftwareProfile parent, SoftwareProfile child)
    {
        if (!PathSafety.IsUnder(child.InstallRoot, parent.InstallRoot)) return;
        parent.ChildDirectories.Add(child.InstallRoot);
        parent.ChildDirectories.AddRange(child.ChildDirectories);
        parent.ChildExecutables.AddRange(child.ExecutableNames.Select(name => Path.Combine(child.InstallRoot, name)));
        parent.ChildExecutables.AddRange(child.ChildExecutables);
        if (!string.IsNullOrWhiteSpace(child.PrimaryExe)) parent.ChildExecutables.Add(child.PrimaryExe);
        parent.ExecutableNames.AddRange(child.ExecutableNames);
        parent.SignatureFiles.AddRange(child.SignatureFiles);
        parent.Evidence.AddRange(child.Evidence);
        parent.Evidence.Add(new Evidence { Source = EvidenceSource.DirectoryScan, Detail = $"组件目录已归并：{child.InstallRoot}", Weight = 0 });

        parent.ChildDirectories = parent.ChildDirectories.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        parent.ChildExecutables = parent.ChildExecutables.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        parent.ExecutableNames = parent.ExecutableNames.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        parent.SignatureFiles = parent.SignatureFiles.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        parent.Evidence = parent.Evidence.GroupBy(x => $"{x.Source}|{x.Detail}", StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
        parent.Score = parent.Evidence.GroupBy(x => x.Source).Sum(group => group.Max(x => x.Weight));
        if (string.IsNullOrWhiteSpace(parent.ProductName)) parent.ProductName = child.ProductName;
        if (string.IsNullOrWhiteSpace(parent.Publisher)) parent.Publisher = child.Publisher;
        ReselectPrimaryIfNeeded(parent);
        parent.GroupKey = BuildGroupKey(parent);
    }

    // 归并后父画像主程序为空或组件时，从合并集合中重选真正的主程序。
    private static void ReselectPrimaryIfNeeded(SoftwareProfile parent)
    {
        if (!string.IsNullOrWhiteSpace(parent.PrimaryExe) && !IsComponentExecutable(parent.PrimaryExe)) return;
        var candidates = parent.ExecutableNames.Select(name => Path.Combine(parent.InstallRoot, name))
            .Concat(parent.ChildExecutables)
            .Where(File.Exists)
            .Where(path => !IsComponentExecutable(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(path => Path.GetFileNameWithoutExtension(path).Equals(new DirectoryInfo(parent.InstallRoot).Name, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenByDescending(path => { try { return new FileInfo(path).Length; } catch { return 0; } })
            .FirstOrDefault();
        if (candidates is null) return;
        parent.PrimaryExe = PathSafety.Normalize(candidates);
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(candidates);
            if (!string.IsNullOrWhiteSpace(info.ProductName)) parent.ProductName = info.ProductName.Trim();
            if (!string.IsNullOrWhiteSpace(info.CompanyName)) parent.Publisher = info.CompanyName.Trim();
            parent.Version = info.ProductVersion?.Trim() ?? info.FileVersion?.Trim() ?? parent.Version;
        }
        catch { }
    }

    private static bool IsVersionDirectory(string name)
        => System.Text.RegularExpressions.Regex.IsMatch(name, @"^(?:app[-_ ]?)?v?\d+(?:\.\d+){1,3}(?:[-_a-z0-9.]*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
