using System.Runtime.InteropServices;
using System.Text;
using Uninstaller.Core;

namespace Uninstaller.Engine;

/// <summary>
/// 目录身份快照：仅缓存与磁盘文件直接相关的画像字段，分类/证据强度等结果每次扫描重新计算。
/// </summary>
public sealed class CachedProfile
{
    public string Name { get; set; } = "";
    public string InstallRoot { get; set; } = "";
    public string PrimaryExe { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";
    public string GroupKey { get; set; } = "";
    public List<string> ExecutableNames { get; set; } = [];
    public List<string> SignatureFiles { get; set; } = [];
    public List<string> PackageMarkers { get; set; } = [];
    public List<Evidence> Evidence { get; set; } = [];

    public static CachedProfile From(SoftwareProfile profile) => new()
    {
        Name = profile.Name,
        InstallRoot = profile.InstallRoot,
        PrimaryExe = profile.PrimaryExe,
        ProductName = profile.ProductName,
        Publisher = profile.Publisher,
        Version = profile.Version,
        GroupKey = profile.GroupKey,
        ExecutableNames = profile.ExecutableNames,
        SignatureFiles = profile.SignatureFiles,
        PackageMarkers = profile.PackageMarkers,
        Evidence = profile.Evidence
    };

    public SoftwareProfile ToProfile() => new()
    {
        Name = Name,
        InstallRoot = InstallRoot,
        PrimaryExe = PrimaryExe,
        ProductName = ProductName,
        Publisher = Publisher,
        Version = Version,
        GroupKey = GroupKey,
        ExecutableNames = ExecutableNames,
        SignatureFiles = SignatureFiles,
        PackageMarkers = PackageMarkers,
        Evidence = Evidence
    };
}

public sealed class CachedEntry
{
    public string Fingerprint { get; set; } = "";
    public CachedProfile Profile { get; set; } = new();
}

/// <summary>
/// 候选目录扫描缓存：key 为规范化目录，指纹含顶层文件/目录名、文件长度与修改时间、目录写时间、卷序列号。
/// 指纹不匹配或缓存损坏时自动回退全量重建；目录不存在则不参与缓存。
/// </summary>
public sealed class ScanCacheStore
{
    private readonly string _path;
    private readonly Dictionary<string, CachedEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _changed;

    public ScanCacheStore(string dataRoot) => _path = Path.Combine(dataRoot, "cache.json");

    public static string? ComputeFingerprint(string root)
    {
        if (!Directory.Exists(root)) return null;
        try
        {
            var directory = new DirectoryInfo(root);
            var entries = new List<string>();
            foreach (var file in directory.EnumerateFiles())
                entries.Add($"F:{file.Name}:{file.Length}:{file.LastWriteTimeUtc.Ticks}");
            foreach (var sub in directory.EnumerateDirectories())
                entries.Add($"D:{sub.Name}:{sub.LastWriteTimeUtc.Ticks}");
            entries.Sort(StringComparer.OrdinalIgnoreCase);
            var builder = new StringBuilder();
            builder.Append(directory.FullName).Append('|')
                .Append(directory.LastWriteTimeUtc.Ticks).Append('|')
                .Append(VolumeSerial(directory.FullName)).Append('|')
                .Append(string.Join(";", entries));
            return builder.ToString();
        }
        catch { return null; }
    }

    public bool TryGet(string root, string fingerprint, out CachedProfile profile)
    {
        profile = new CachedProfile();
        if (_entries.TryGetValue(root, out var entry) && string.Equals(entry.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            profile = entry.Profile;
            return true;
        }
        return false;
    }

    public void Set(string root, string fingerprint, CachedProfile profile)
    {
        _entries[root] = new CachedEntry { Fingerprint = fingerprint, Profile = profile };
        _changed = true;
    }

    public void Remove(string root)
    {
        if (_entries.Remove(root)) _changed = true;
    }

    public void Load()
    {
        _entries.Clear();
        _changed = false;
        if (!File.Exists(_path)) return;
        try
        {
            var loaded = JsonStore.Load<Dictionary<string, CachedEntry>>(_path);
            foreach (var pair in loaded) _entries[pair.Key] = pair.Value;
        }
        catch { _entries.Clear(); _changed = false; }
    }

    public void Save()
    {
        if (!_changed) return;
        try { JsonStore.Save(_path, _entries); _changed = false; }
        catch { /* 缓存写入失败不影响本次扫描，下次重建 */ }
    }

    private static string VolumeSerial(string root)
    {
        try
        {
            var drive = Path.GetPathRoot(root);
            if (string.IsNullOrEmpty(drive)) return "0";
            var volumeSerial = 0u;
            if (GetVolumeInformation(drive, null, 0, out volumeSerial, out _, out _, null, 0))
                return volumeSerial.ToString();
            return "0";
        }
        catch { return "0"; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(string lpRootPathName, StringBuilder? lpVolumeNameBuffer, int nVolumeNameSize,
        out uint lpVolumeSerialNumber, out int lpMaximumComponentLength, out int lpFileSystemFlags, StringBuilder? lpFileSystemNameBuffer, int nFileSystemNameSize);
}
