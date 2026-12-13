using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Uninstaller.Core;

namespace Uninstaller.Engine;

public static class ShortcutResolver
{
    public static string Resolve(string shortcutPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new COMException("WScript.Shell 不可用");
            shell = Activator.CreateInstance(type);
            dynamic dynamicShell = shell!;
            shortcut = dynamicShell.CreateShortcut(shortcutPath);
            dynamic dynamicShortcut = shortcut!;
            return (string)dynamicShortcut.TargetPath;
        }
        catch { return ""; }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }
}

public sealed class ProfileBuilder
{
    private static readonly string[] HelperNames = ["unins", "uninstall", "setup", "update", "updater", "crash", "helper", "broker",
        "node", "npm", "npx", "7za", "7zr", "filepack", "filecheck", "opensavefolder", "resetconfig", "bootmenu",
        "inst", "install", "crack", "汉化补丁", "破解补丁", "补丁", "設定", "设置"];
    private static readonly string[] Signatures = ["readme.txt", "readme.md", "license.txt", "license", "portable.ini", "config.ini", "config.yml", "doorstop_config.ini", "appsettings.json", "settings.ini"];
    private static readonly string[] MarkerDirectories = ["Data", "Config", "Save", "Saves", "GameData", "Archive", "Resource", "Resources", "UserData",
        "存档", "补丁", "原版备份", "汉化补丁备份", "破解补丁备份"];

    public SoftwareProfile BuildFromRoot(string root, string? preferredExe = null, EvidenceSource source = EvidenceSource.DirectoryScan)
    {
        root = PathSafety.Normalize(root);
        var executables = SafeFiles(root, "*.exe").OrderBy(x => x).ToList();
        if (!string.IsNullOrWhiteSpace(preferredExe) && File.Exists(preferredExe) && !executables.Contains(preferredExe, StringComparer.OrdinalIgnoreCase))
            executables.Add(PathSafety.Normalize(preferredExe));

        var primary = SelectPrimaryExecutable(executables, preferredExe, root);
        var probed = false;
        if (string.IsNullOrWhiteSpace(primary))
        {
            primary = ProbeSubdirectoryPrimary(root);
            probed = !string.IsNullOrWhiteSpace(primary);
        }
        var profile = new SoftwareProfile
        {
            Name = new DirectoryInfo(root).Name,
            InstallRoot = root,
            PrimaryExe = primary,
            ExecutableNames = executables.Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToList(),
            SignatureFiles = SafeFiles(root, "*").Where(x => Signatures.Contains(Path.GetFileName(x), StringComparer.OrdinalIgnoreCase)).Select(Path.GetFileName).Cast<string>().ToList()
        };
        profile.Evidence.Add(new Evidence { Source = source, Detail = preferredExe ?? root, Weight = source == EvidenceSource.Manual ? 100 : 45 });

        if (File.Exists(primary))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(primary);
                profile.ProductName = info.ProductName?.Trim() ?? "";
                profile.Publisher = info.CompanyName?.Trim() ?? "";
                profile.Version = info.ProductVersion?.Trim() ?? info.FileVersion?.Trim() ?? "";
                profile.GroupKey = CandidateAggregator.BuildGroupKey(profile);
                if (!string.IsNullOrWhiteSpace(profile.ProductName))
                    profile.Evidence.Add(new Evidence { Source = EvidenceSource.VersionInfo, Detail = $"{profile.ProductName} / {profile.Publisher}", Weight = 10 });
            }
            catch { }
        }
        profile.PackageMarkers = MarkerDirectories.Where(dir => Directory.Exists(Path.Combine(root, dir))).ToList();
        if (executables.Any(CandidateAggregator.IsComponentExecutable)) profile.PackageMarkers.Add("含安装/补丁/设置/辅助程序");
        if (File.Exists(Path.Combine(root, "unins000.dat")) || File.Exists(Path.Combine(root, "install.dat")) || File.Exists(Path.Combine(root, "INSTALL.INF"))) profile.PackageMarkers.Add("安装器残留数据文件");
        var resourceDirs = new[] { "templates", "help", "languages", "extensions", "plugins", "sounds", "art", "backgrounds", "font", "docs" };
        var resourceHits = resourceDirs.Where(dir => Directory.Exists(Path.Combine(root, dir))).ToList();
        if (resourceHits.Count >= 3) profile.PackageMarkers.Add("资源目录群：" + string.Join("、", resourceHits.Take(5)));
        if (probed) profile.PackageMarkers.Add($"主程序位于子目录：{Path.GetFileName(Path.GetDirectoryName(primary))}");
        if (profile.SignatureFiles.Count > 0 || profile.PackageMarkers.Count > 0)
            profile.Evidence.Add(new Evidence { Source = EvidenceSource.PortableLayout, Detail = "检测到便携版目录或特征文件：" + string.Join("、", profile.SignatureFiles.Concat(profile.PackageMarkers).Take(6)), Weight = 10 });
        profile.Score = profile.Evidence.GroupBy(x => x.Source).Sum(group => group.Max(x => x.Weight));
        profile.Kind = source == EvidenceSource.Manual ? InstallKind.Portable : InstallKind.Uncertain;
        profile.Strength = source == EvidenceSource.Manual ? EvidenceStrength.High : EvidenceStrength.Low;
        return profile;
    }

    private static string SelectPrimaryExecutable(IEnumerable<string> executables, string? preferred, string root)
    {
        var list = executables.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrWhiteSpace(preferred) && list.Contains(preferred, StringComparer.OrdinalIgnoreCase)) return PathSafety.Normalize(preferred);
        // 组件/运行时/卸载器 exe 不得当选主程序。
        var standalone = list.Where(x => !CandidateAggregator.IsComponentExecutable(x)).ToList();
        return standalone.OrderByDescending(path => ScoreExecutable(path, root)).FirstOrDefault() ?? "";
    }

    private static int ScoreExecutable(string path, string root)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var score = HelperNames.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase)) ? -100 : 0;
        if (name.Equals(new DirectoryInfo(root).Name, StringComparison.OrdinalIgnoreCase)) score += 40;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.ProductName)) score += 20;
            score += (int)Math.Min(10, new FileInfo(path).Length / 1024 / 1024);
        }
        catch { }
        return score;
    }

    // 顶层只有组件 exe 时，探测一层子目录寻找真正的主程序。
    // 仅限 bin/bin64/app/program/同名子目录白名单，且包根特征必须命中，避免把软件容器目录误判为单个包。
    private static string ProbeSubdirectoryPrimary(string root)
    {
        if (!HasPackageMarkers(root)) return "";
        IEnumerable<string> directories;
        try { directories = Directory.EnumerateDirectories(root).ToList(); } catch { return ""; }
        var allowed = new[] { "bin", "bin64", "app", "program", new DirectoryInfo(root).Name };
        var ordered = directories
            .Where(d => allowed.Contains(new DirectoryInfo(d).Name, StringComparer.OrdinalIgnoreCase))
            .Where(d => !PathSafety.IsProtected(d))
            .Where(d => { try { return (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0; } catch { return false; } })
            .OrderBy(d => Array.FindIndex(allowed, a => a.Equals(new DirectoryInfo(d).Name, StringComparison.OrdinalIgnoreCase)));
        foreach (var directory in ordered)
        {
            var candidates = SafeFiles(directory, "*.exe").Where(x => !CandidateAggregator.IsComponentExecutable(x)).ToList();
            if (candidates.Count == 0) continue;
            return candidates.OrderByDescending(x => ScoreExecutable(x, directory)).First();
        }
        return "";
    }

    public static bool HasPackageMarkers(string root)
    {
        try
        {
            if (MarkerDirectories.Any(dir => Directory.Exists(Path.Combine(root, dir)))) return true;
            if (Signatures.Any(sig => File.Exists(Path.Combine(root, sig)))) return true;
            if (File.Exists(Path.Combine(root, "unins000.dat")) || File.Exists(Path.Combine(root, "install.dat")) || File.Exists(Path.Combine(root, "INSTALL.INF"))) return true;
            var resourceDirs = new[] { "templates", "help", "languages", "extensions", "plugins", "sounds", "art", "backgrounds", "font", "docs" };
            return resourceDirs.Count(dir => Directory.Exists(Path.Combine(root, dir))) >= 3;
        }
        catch { return false; }
    }

    private static IEnumerable<string> SafeFiles(string root, string pattern)
    {
        try { return Directory.EnumerateFiles(root, pattern, SearchOption.TopDirectoryOnly); }
        catch { return []; }
    }
}

public sealed class DiscoveryService
{
    private readonly ProfileBuilder _builder = new();
    private readonly InstalledDetector _installed = new();
    private readonly string _dataRoot;

    public DiscoveryService(string? dataRoot = null)
        => _dataRoot = dataRoot ?? PlanService.ResolveDefaultDataRoot();

    public CandidateScanResult Discover(ScanOptions options, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var result = new CandidateScanResult();
        var cache = new ScanCacheStore(_dataRoot);
        cache.Load();
        var roots = new Dictionary<string, (string Preferred, List<Evidence> Evidence)>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in options.AdditionalRoots.Where(Directory.Exists))
        {
            AddRoot(roots, root, "", new Evidence { Source = EvidenceSource.Manual, Detail = root, Weight = 100 });
            if (!options.IncludeSubpackages) continue;
            // 显式指定的容器目录：递归发现子包（双层同名目录、游戏包、模拟器等）。
            foreach (var child in SafeDirectories(root, 3))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SafeHasExe(child)) continue;
                AddRoot(roots, child, "", new Evidence { Source = EvidenceSource.DirectoryScan, Detail = child, Weight = 45 });
            }
        }

        foreach (var shortcut in EnumerateShortcuts())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = ShortcutResolver.Resolve(shortcut);
            if (!IsUsableExe(target)) continue;
            var root = Path.GetDirectoryName(target)!;
            var source = shortcut.Contains("\\Recent\\", StringComparison.OrdinalIgnoreCase) ? EvidenceSource.RecentDocument : EvidenceSource.Shortcut;
            AddRoot(roots, root, target, new Evidence { Source = source, Detail = shortcut, Weight = source == EvidenceSource.Shortcut ? 60 : 50 });
        }

        if (options.IncludeDirectoryScan)
        {
            foreach (var root in EnumerateScanDirectories(options.AdditionalRoots))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SafeHasExe(root)) continue;
                AddRoot(roots, root, "", new Evidence { Source = EvidenceSource.DirectoryScan, Detail = root, Weight = 45 });
            }
        }

        // 包根回溯：组件目录（bin 等）中的程序归属到具备包根特征的父目录。
        var adjusted = new Dictionary<string, (string Preferred, List<Evidence> Evidence)>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in roots)
        {
            var target = pair.Key;
            var parent = Path.GetDirectoryName(pair.Key);
            if (parent is not null && CandidateAggregator.IsComponentDirectory(pair.Key) && Directory.Exists(parent) &&
                !PathSafety.IsProtected(parent) && !SafeHasStandaloneExe(parent) && ProfileBuilder.HasPackageMarkers(parent))
            {
                target = parent;
            }
            foreach (var evidence in pair.Value.Evidence) AddRoot(adjusted, target, pair.Value.Preferred, evidence);
            if (!target.Equals(pair.Key, StringComparison.OrdinalIgnoreCase))
                AddRoot(adjusted, target, pair.Value.Preferred, new Evidence { Source = EvidenceSource.PortableLayout, Detail = $"包根回溯：{pair.Key} → {target}", Weight = 5 });
        }
        roots = adjusted;

        progress?.Report($"发现 {roots.Count} 个原始目录，正在读取软件身份");
        var installedEntries = _installed.LoadInstalledEntries();
        var rawProfiles = new List<SoftwareProfile>();
        foreach (var pair in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var source = pair.Value.Evidence.Any(x => x.Source == EvidenceSource.Manual) ? EvidenceSource.Manual :
                    pair.Value.Evidence.Any(x => x.Source == EvidenceSource.Shortcut) ? EvidenceSource.Shortcut :
                    pair.Value.Evidence.Any(x => x.Source == EvidenceSource.RecentDocument) ? EvidenceSource.RecentDocument : EvidenceSource.DirectoryScan;
                var fingerprint = ScanCacheStore.ComputeFingerprint(pair.Key);
                if (fingerprint is null) { cache.Remove(pair.Key); continue; }
                SoftwareProfile profile;
                if (fingerprint is not null && cache.TryGet(pair.Key, fingerprint, out var cached))
                {
                    profile = cached.ToProfile();
                }
                else
                {
                    profile = _builder.BuildFromRoot(pair.Key, pair.Value.Preferred, source);
                    if (fingerprint is not null) cache.Set(pair.Key, fingerprint, CachedProfile.From(profile));
                }
                foreach (var evidence in pair.Value.Evidence.Where(e => profile.Evidence.All(x => x.Source != e.Source || x.Detail != e.Detail))) profile.Evidence.Add(evidence);
                profile.Score = profile.Evidence.GroupBy(x => x.Source).Sum(group => group.Max(x => x.Weight));
                if (!string.IsNullOrWhiteSpace(profile.PrimaryExe)) rawProfiles.Add(profile);
            }
            catch (Exception ex) { result.Warnings.Add($"{pair.Key}：{ex.Message}"); }
        }

        var profiles = CandidateAggregator.Aggregate(rawProfiles);
        progress?.Report($"已归并为 {profiles.Count} 个软件画像，正在核对安装版和安装域");
        foreach (var profile in profiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CandidateClassifier.Classify(profile);
            var installed = _installed.MatchInstalledEntry(profile, installedEntries);
            if (installed is not null)
            {
                profile.Kind = InstallKind.Installed;
                profile.MatchedInstallEntry = installed.DisplayName;
                result.SkippedInstalled.Add($"{profile.DisplayName}（{installed.DisplayName}；{installed.RegistryKey}）");
                continue;
            }
            profile.InstallDomain = _installed.GetInstallDomain(profile.InstallRoot, installedEntries);
            if (profile.InstallDomain.Length > 0)
            {
                profile.Kind = InstallKind.InstalledDomainUnmatched;
                profile.Evidence.Add(new Evidence { Source = EvidenceSource.InstalledEntry, Detail = $"位于安装域但未匹配卸载项：{profile.InstallDomain}", Weight = 0 });
                result.InstalledDomainProfiles.Add(profile);
                continue;
            }
            var hasDirectEvidence = profile.Evidence.Any(x => x.Source is EvidenceSource.Manual or EvidenceSource.Shortcut or EvidenceSource.RecentDocument);
            var isStandalone = !string.IsNullOrWhiteSpace(profile.PrimaryExe) && !CandidateAggregator.IsComponentExecutable(profile.PrimaryExe);
            var hasPackageEvidence = profile.SignatureFiles.Count > 0 || profile.PackageMarkers.Count > 0;
            if (hasDirectEvidence && isStandalone)
            {
                profile.Kind = InstallKind.Portable;
                profile.Strength = EvidenceStrength.High;
                result.Profiles.Add(profile);
            }
            else if (isStandalone && hasPackageEvidence && profile.Category != CandidateCategory.Component)
            {
                // 中等置信度解压包：可见，但整目录清理必须人工确认。
                profile.Kind = InstallKind.Portable;
                profile.Strength = EvidenceStrength.Medium;
                profile.Evidence.Add(new Evidence { Source = EvidenceSource.PortableLayout, Detail = "目录扫描 + 包根特征，无直接快捷方式证据", Weight = 0 });
                result.Profiles.Add(profile);
            }
            else
            {
                profile.Kind = InstallKind.Uncertain;
                profile.Strength = EvidenceStrength.Low;
                if (profile.Category == CandidateCategory.Component)
                    profile.Evidence.Add(new Evidence { Source = EvidenceSource.PortableLayout, Detail = "组件目录：属于其他软件的一部分，不作为独立软件清理", Weight = 0 });
                result.LowConfidenceProfiles.Add(profile);
            }
        }
        result.Profiles = result.Profiles.OrderByDescending(x => x.Score).ThenBy(x => x.GroupKey).ThenBy(x => x.DisplayName).ToList();
        result.LowConfidenceProfiles = result.LowConfidenceProfiles.OrderBy(x => x.DisplayName).ToList();
        result.InstalledDomainProfiles = result.InstalledDomainProfiles.OrderBy(x => x.DisplayName).ToList();
        cache.Save();
        return result;
    }

    private static bool IsSharedInstallDirectory(string path)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };
        return roots.Any(root => !string.IsNullOrWhiteSpace(root) && PathSafety.IsUnder(path, root));
    }

    private static bool IsExcludedScanDirectory(string path)
    {
        var name = new DirectoryInfo(path).Name;
        if (name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("ProgramData", StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrWhiteSpace(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)) &&
            PathSafety.IsUnder(path, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))) return true;
        return false;
    }

    private static void AddRoot(Dictionary<string, (string Preferred, List<Evidence> Evidence)> roots, string root, string preferred, Evidence evidence)
    {
        try { root = PathSafety.Normalize(root); } catch { return; }
        if (PathSafety.IsProtected(root)) return;
        if (!roots.TryGetValue(root, out var value)) value = ("", []);
        if (!string.IsNullOrWhiteSpace(preferred)) value.Preferred = preferred;
        value.Evidence.Add(evidence);
        roots[root] = value;
    }

    private static IEnumerable<string> EnumerateShortcuts()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.Recent),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")
        };
        return roots.Where(Directory.Exists).SelectMany(root => SafeEnumerate(root, "*.lnk")).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private IEnumerable<string> EnumerateScanDirectories(IEnumerable<string> additionalRoots)
    {
        var roots = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads",
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
        };
        roots.AddRange(additionalRoots);
        try { roots.AddRange(DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable).Select(d => d.RootDirectory.FullName)); } catch { }

        foreach (var root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsExcludedScanDirectory(root)) continue;
            yield return root;
            foreach (var directory in SafeDirectories(root, 2)) yield return directory;
        }
    }

    private static IEnumerable<string> SafeDirectories(string root, int depth)
    {
        if (depth < 0) yield break;
        IEnumerable<string> children;
        try { children = Directory.EnumerateDirectories(root); } catch { yield break; }
        foreach (var child in children)
        {
            if (PathSafety.IsProtected(child) || IsExcludedScanDirectory(child)) continue;
            if (CandidateAggregator.IsComponentDirectory(child) && SafeHasStandaloneExe(root)) continue;
            FileAttributes attributes;
            try { attributes = File.GetAttributes(child); } catch { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
            yield return child;
            foreach (var nested in SafeDirectories(child, depth - 1)) yield return nested;
        }
    }

    private static IEnumerable<string> SafeEnumerate(string root, string pattern)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(current.Path, pattern, SearchOption.TopDirectoryOnly); } catch { continue; }
            foreach (var file in files) yield return file;
            if (current.Depth >= 3) continue;
            IEnumerable<string> directories;
            try { directories = Directory.EnumerateDirectories(current.Path, "*", SearchOption.TopDirectoryOnly); } catch { continue; }
            foreach (var directory in directories)
                if (!PathSafety.IsProtected(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0)
                    pending.Push((directory, current.Depth + 1));
        }
    }

    private static bool SafeHasExe(string root)
    {
        try { return Directory.EnumerateFiles(root, "*.exe", SearchOption.TopDirectoryOnly).Any(); }
        catch { return false; }
    }

    private static bool SafeHasStandaloneExe(string root)
    {
        try { return Directory.EnumerateFiles(root, "*.exe", SearchOption.TopDirectoryOnly).Any(x => !CandidateAggregator.IsComponentExecutable(x)); }
        catch { return false; }
    }

    private static bool IsUsableExe(string path) => !string.IsNullOrWhiteSpace(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path) && !PathSafety.IsProtected(path);
}
