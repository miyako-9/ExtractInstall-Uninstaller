using System.Text.RegularExpressions;
using Microsoft.Win32;
using Uninstaller.Core;

namespace Uninstaller.Engine;

public sealed class InstalledEntry
{
    public string DisplayName { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string DisplayVersion { get; set; } = "";
    public string InstallLocation { get; set; } = "";
    public string DisplayIcon { get; set; } = "";
    public string UninstallString { get; set; } = "";
    public string QuietUninstallString { get; set; } = "";
    public string RegistryKey { get; set; } = "";
}

public sealed class InstalledDetector
{
    private static readonly Regex QuotedPath = new("\"([^\"]+\\.(?:exe|dll|cpl))(?:,\\d+)?\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BarePath = new("(?<path>[a-z]:\\\\[^\"\\r\\n]+?\\.(?:exe|dll|cpl))(?:,\\d+)?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public IReadOnlyList<InstalledEntry> LoadInstalledEntries()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var entries = new List<InstalledEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            if (hive == RegistryHive.CurrentUser && view == RegistryView.Registry32) continue;
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(uninstall);
            if (root is null) continue;
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name);
                if (key is null) continue;
                var registryPath = $"{hive}\\{view}\\{uninstall}\\{name}";
                if (!seen.Add(registryPath)) continue;
                entries.Add(new InstalledEntry
                {
                    DisplayName = key.GetValue("DisplayName") as string ?? name,
                    Publisher = key.GetValue("Publisher") as string ?? "",
                    DisplayVersion = key.GetValue("DisplayVersion") as string ?? "",
                    InstallLocation = key.GetValue("InstallLocation") as string ?? "",
                    DisplayIcon = key.GetValue("DisplayIcon") as string ?? "",
                    UninstallString = key.GetValue("UninstallString") as string ?? "",
                    QuietUninstallString = key.GetValue("QuietUninstallString") as string ?? "",
                    RegistryKey = registryPath
                });
            }
        }
        entries.AddRange(LoadWindowsInstallerEntries(seen));
        return entries;
    }

    private static IEnumerable<InstalledEntry> LoadWindowsInstallerEntries(HashSet<string> seen)
    {
        const string userData = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData";
        var entries = new List<InstalledEntry>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var userDataKey = baseKey.OpenSubKey(userData);
            if (userDataKey is null) continue;
            foreach (var user in userDataKey.GetSubKeyNames())
            {
                using var products = userDataKey.OpenSubKey($@"{user}\Products");
                if (products is null) continue;
                foreach (var product in products.GetSubKeyNames())
                {
                    try
                    {
                        using var key = products.OpenSubKey($@"{product}\InstallProperties");
                        if (key is null) continue;
                        var registryPath = $"LocalMachine\\{view}\\{userData}\\{user}\\Products\\{product}\\InstallProperties";
                        if (!seen.Add(registryPath)) continue;
                        var location = key.GetValue("InstallLocation") as string ?? "";
                        var icon = key.GetValue("DisplayIcon") as string ?? "";
                        if (location.Length == 0 && icon.Length == 0) continue;
                        entries.Add(new InstalledEntry
                        {
                            DisplayName = key.GetValue("DisplayName") as string ?? product,
                            Publisher = key.GetValue("Publisher") as string ?? "",
                            DisplayVersion = key.GetValue("DisplayVersion") as string ?? "",
                            InstallLocation = location,
                            DisplayIcon = icon,
                            UninstallString = key.GetValue("UninstallString") as string ?? "",
                            RegistryKey = registryPath
                        });
                    }
                    catch (System.Security.SecurityException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        return entries;
    }

    public string? FindInstalledEntry(SoftwareProfile profile, IEnumerable<InstalledEntry>? entries = null)
        => MatchInstalledEntry(profile, entries ?? LoadInstalledEntries())?.DisplayName;

    public InstalledEntry? MatchInstalledEntry(SoftwareProfile profile, IEnumerable<InstalledEntry> entries)
        => entries.FirstOrDefault(entry => Matches(profile, entry));

    public string GetInstallDomain(string path, IEnumerable<InstalledEntry>? entries = null)
    {
        var roots = new List<string?>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "WindowsApps"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Package Cache"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
        };
        var domain = roots.Where(x => !string.IsNullOrWhiteSpace(x)).FirstOrDefault(root => PathSafety.IsUnder(path, root!));
        if (domain is not null) return domain;
        if (entries is not null)
            foreach (var entry in entries)
                if (TryNormalizeDirectory(entry.InstallLocation, out var location) && IsSpecificInstallDirectory(location) && PathSafety.IsUnder(path, location))
                    return location;
        return "";
    }

    public static string NormalizeIdentity(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var normalized = value.Trim().ToLowerInvariant().Replace('（', '(').Replace('）', ')');
        normalized = Regex.Replace(normalized, @"\((?:x86|x64|64\s*-?\s*bit|32\s*-?\s*bit|amd64|win64|version\s+[\d.]+)[^)]*\)", "");
        normalized = Regex.Replace(normalized, @"\b(?:x86|x64|64\s*-?\s*bit|32\s*-?\s*bit|amd64|win64)\b", "");
        normalized = normalized.Trim();
        normalized = Regex.Replace(normalized, @"\s+v?(?:\d+\.)+\d+[a-z0-9-]*$", "");
        normalized = Regex.Replace(normalized, @"[\s_.\-,，。]", "");
        return normalized;
    }

    public static IReadOnlyList<string> ExtractPaths(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        var expanded = Environment.ExpandEnvironmentVariables(value);
        return QuotedPath.Matches(expanded).Select(x => x.Groups[1].Value)
            .Concat(BarePath.Matches(expanded).Select(x => x.Groups["path"].Value))
            .Where(Path.IsPathRooted).Select(TryNormalizePath).Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private bool Matches(SoftwareProfile profile, InstalledEntry entry)
    {
        var identityMatch = HasCombinedIdentity(profile, entry);
        var profileRoot = TryNormalizePath(profile.InstallRoot);
        if (profileRoot.Length == 0) return false;
        var primaryDirectory = string.IsNullOrWhiteSpace(profile.PrimaryExe) ? "" : Path.GetDirectoryName(profile.PrimaryExe) ?? "";
        var entryDirectories = new List<string>();
        if (TryNormalizeDirectory(entry.InstallLocation, out var location)) entryDirectories.Add(location);
        foreach (var value in new[] { entry.DisplayIcon, entry.UninstallString, entry.QuietUninstallString })
        foreach (var path in ExtractPaths(value))
        {
            if (!string.IsNullOrWhiteSpace(profile.PrimaryExe) && PathsEqual(path, profile.PrimaryExe)) return true;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) entryDirectories.Add(directory);
        }

        foreach (var directory in entryDirectories.Where(IsSpecificInstallDirectory).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (PathsEqual(profileRoot, directory) || PathSafety.IsUnder(primaryDirectory, directory)) return true;
            // 只有候选上级画像与卸载项身份一致时，才允许反向目录归属；否则组件必须位于安装目录内。
            if (identityMatch && PathSafety.IsUnder(directory, profileRoot)) return true;
        }

        // 安装域内允许产品+发布者辅助判断；安装域外还必须有直接快捷方式证据和一致版本，避免同名绿色软件被误排除。
        return identityMatch && (GetInstallDomain(profileRoot).Length > 0 ||
            (HasDirectEvidence(profile) && VersionsMatch(profile.Version, entry)));
    }

    private static bool HasCombinedIdentity(SoftwareProfile profile, InstalledEntry entry)
    {
        var product = NormalizeIdentity(profile.ProductName);
        var display = NormalizeIdentity(entry.DisplayName);
        var publisher = NormalizeIdentity(profile.Publisher);
        var entryPublisher = NormalizeIdentity(entry.Publisher);
        return product.Length >= 2 && display.Length >= 2 && publisher.Length >= 2 && entryPublisher.Length >= 2 && product == display && PublishersMatch(publisher, entryPublisher);
    }

    private static bool PublishersMatch(string left, string right)
    {
        if (left == right) return true;
        var suffixes = new[] { "foundation", "inc", "incorporated", "corporation", "corp", "ltd", "limited", "llc", "company", "co" };
        return suffixes.Any(suffix => left == right + suffix || right == left + suffix);
    }

    private static bool HasDirectEvidence(SoftwareProfile profile)
        => profile.Evidence.Any(x => x.Source is EvidenceSource.Manual or EvidenceSource.Shortcut or EvidenceSource.RecentDocument);

    private static bool VersionsMatch(string profileVersion, InstalledEntry entry)
    {
        var version = NormalizeVersion(profileVersion);
        if (version.Length == 0) return false;
        if (version == NormalizeVersion(entry.DisplayVersion)) return true;
        var match = Regex.Match(entry.DisplayName, @"(?<!\d)v?\d+(?:\.\d+){1,3}(?!\d)");
        return match.Success && version == NormalizeVersion(match.Value);
    }

    private static string NormalizeVersion(string? value)
        => string.IsNullOrWhiteSpace(value) ? "" : Regex.Replace(value.Trim().TrimStart('v', 'V'), @"[^0-9.]", "").Trim('.');

    private static bool IsSpecificInstallDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.GetPathRoot(path)?.TrimEnd('\\').Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) == true) return false;
        var generic = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };
        return !generic.Where(x => !string.IsNullOrWhiteSpace(x)).Any(x => PathsEqual(path, x));
    }

    private static bool TryNormalizeDirectory(string? value, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(value)) return false;
        var candidate = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"')).TrimEnd('\\');
        if (!Path.IsPathRooted(candidate)) return false;
        normalized = TryNormalizePath(candidate);
        return normalized.Length > 0;
    }

    private static string TryNormalizePath(string path)
    {
        try { return PathSafety.ResolveRealPath(path); } catch { return ""; }
    }

    private static bool PathsEqual(string left, string right)
        => left.Length > 0 && right.Length > 0 && TryNormalizePath(left).Equals(TryNormalizePath(right), StringComparison.OrdinalIgnoreCase);
}
