using Uninstaller.Core;

namespace Uninstaller.Engine;

// 候选分类只影响展示分组与风险确认级别，不放宽任何删除保护。
public static class CandidateClassifier
{
    private static readonly string[] RuntimeTokens =
        ["tomcat", "visualvm", "redis", "openjdk", "platform-tools", "emulator", "maven", "gradle", "nginx", "mysql", "mariadb", "lz4", "ffmpeg", "nodejs", "androidsdk", "andriodsdk", "android-sdk"];
    private static readonly HashSet<string> RuntimeSegments = new(StringComparer.OrdinalIgnoreCase)
        { "jdk", "jre", "java", "python", "py3", "node", "nodejs", "sdk", "dev-tools", ".devtools", "andriodsdk", "androidsdk", "android-sdk", "platform-tools", "emulator", "redis", "tomcat", "visualvm", "maven", "gradle", "nginx", "mysql", "php" };
    private static readonly HashSet<string> DriverSegments = new(StringComparer.OrdinalIgnoreCase) { "driver", "drivers", "驱动" };
    private static readonly string[] DriverTokens = ["vga", "chipset", "nvidia", "geforce", "驱动", "driver"];
    private static readonly HashSet<string> ComponentSegments = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "bin64", "lib", "libs", "plugins", "plugin", "modules", "redist", "runtime", "runtimes", "common", "support" };
    private static readonly HashSet<string> GameMarkers = new(StringComparer.OrdinalIgnoreCase)
        { "GameData", "存档", "原版备份", "汉化补丁备份", "破解补丁备份" };
    private static readonly HashSet<string> WeakSaveMarkers = new(StringComparer.OrdinalIgnoreCase) { "Save", "Saves" };
    private static readonly string[] GameEngines = ["kirikiri", "unity", "cs2", "nw.js", "renpy", "rpg maker"];
    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "program", "programs", "app", "data", "dist", "scripts", "temp", "tools", "新建文件夹", "new folder" };

    public static void Classify(SoftwareProfile profile)
    {
        profile.Category = DetermineCategory(profile);
        profile.NameAmbiguous = IsNameAmbiguous(profile);
    }

    public static CandidateCategory DetermineCategory(SoftwareProfile profile)
    {
        var name = (profile.Name + " " + profile.ProductName).ToLowerInvariant();
        var segments = PathSegments(profile.InstallRoot);
        var intermediate = segments.SkipLast(1).ToList();
        var leaf = segments.Count > 0 ? segments[^1] : profile.Name;

        if (intermediate.Any(DriverSegments.Contains) || DriverTokens.Any(name.Contains)) return CandidateCategory.DriverPackage;
        if (RuntimeTokens.Any(name.Contains) || segments.Any(RuntimeSegments.Contains) ||
            name.StartsWith("jdk") || name.StartsWith("jre") || name.StartsWith("python") || name.StartsWith("node-v"))
            return CandidateCategory.RuntimeSdk;
        if (intermediate.Any(ComponentSegments.Contains) || CandidateAggregator.IsComponentDirectory(profile.InstallRoot))
            return CandidateCategory.Component;
        if (profile.PackageMarkers.Any(GameMarkers.Contains) || GameEngines.Any(name.Contains) ||
            profile.ExecutableNames.Any(x => x.StartsWith("unitycrashhandler", StringComparison.OrdinalIgnoreCase)) ||
            profile.SignatureFiles.Contains("doorstop_config.ini", StringComparer.OrdinalIgnoreCase) ||
            (profile.PackageMarkers.Any(WeakSaveMarkers.Contains) &&
             !profile.PackageMarkers.Any(x => x.StartsWith("资源目录群")) &&
             profile.PackageMarkers.Any(x => x.Equals("Config", StringComparison.OrdinalIgnoreCase) || x.Equals("Data", StringComparison.OrdinalIgnoreCase))))
            return CandidateCategory.Game;
        if (!string.IsNullOrWhiteSpace(profile.PrimaryExe) && !CandidateAggregator.IsComponentExecutable(profile.PrimaryExe) &&
            (profile.SignatureFiles.Count > 0 || profile.PackageMarkers.Count > 0 || profile.Strength == EvidenceStrength.High))
            return CandidateCategory.PortableApp;
        return CandidateCategory.Unknown;
    }

    public static bool IsNameAmbiguous(SoftwareProfile profile)
    {
        var leaf = new DirectoryInfo(profile.InstallRoot).Name;
        if (leaf.Length > 2 && !GenericNames.Contains(leaf)) return false;
        return string.IsNullOrWhiteSpace(profile.ProductName) || SoftwareProfile.IsEngineProduct(profile.ProductName);
    }

    private static List<string> PathSegments(string path)
    {
        try
        {
            return PathSafety.Normalize(path).Split('\\', StringSplitOptions.RemoveEmptyEntries)
                .Where(x => !x.EndsWith(':')).ToList();
        }
        catch { return []; }
    }
}
