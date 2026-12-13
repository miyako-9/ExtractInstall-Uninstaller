using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Uninstaller.Engine;

public sealed record UpdateInfo(string LatestVersion, string DownloadUrl, string? Note, bool IsNewer);

/// <summary>
/// 静默检查新版本：仅读取清单 JSON 并比对版本，不自动下载、不自动安装。
/// 未配置清单地址或网络/解析失败时返回 null，调用方按“离线/无渠道”处理。
/// </summary>
public static class UpdateChecker
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public static string CurrentVersion
    {
        get
        {
            var info = Assembly.GetEntryAssembly()?.GetName().Version?.ToString();
            var informational = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return !string.IsNullOrWhiteSpace(informational) ? informational.Split('+')[0] : info ?? "1.0.0";
        }
    }

    public static string? DefaultManifestUrl => Environment.GetEnvironmentVariable("PORTABLE_UNINSTALLER_UPDATE_URL");

    public static async Task<UpdateInfo?> CheckAsync(string? manifestUrl = null, CancellationToken cancellationToken = default)
    {
        var url = string.IsNullOrWhiteSpace(manifestUrl) ? DefaultManifestUrl : manifestUrl;
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            using var response = await Http.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var manifest = JsonSerializer.Deserialize<UpdateManifest>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Latest)) return null;
            var isNewer = CompareVersion(manifest.Latest, CurrentVersion) > 0;
            return new UpdateInfo(manifest.Latest, manifest.DownloadUrl ?? "", manifest.Note, isNewer);
        }
        catch { return null; }
    }

    // 简化语义版本比较：主.次.补丁 数值比较；同版本号时预览版（含 -）低于正式版。
    internal static int CompareVersion(string a, string b)
    {
        var pa = Parse(a);
        var pb = Parse(b);
        for (var i = 0; i < 3; i++)
        {
            var cmp = pa.Numbers[i].CompareTo(pb.Numbers[i]);
            if (cmp != 0) return cmp;
        }
        return pa.IsPrerelease.CompareTo(pb.IsPrerelease) * -1;
    }

    private static (int[] Numbers, bool IsPrerelease) Parse(string version)
    {
        var trimmed = version.Trim().TrimStart('v', 'V');
        var parts = trimmed.Split('-', '+');
        var numeric = parts[0].Split('.');
        var numbers = new int[3];
        for (var i = 0; i < 3; i++)
            numbers[i] = i < numeric.Length && int.TryParse(numeric[i], out var n) ? n : 0;
        return (numbers, parts.Length > 1);
    }

    private sealed class UpdateManifest
    {
        [JsonPropertyName("latest")] public string Latest { get; set; } = "";
        [JsonPropertyName("downloadUrl")] public string DownloadUrl { get; set; } = "";
        [JsonPropertyName("note")] public string? Note { get; set; }
    }
}
