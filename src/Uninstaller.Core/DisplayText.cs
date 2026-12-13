using System.Text.RegularExpressions;

namespace Uninstaller.Core;

// 展示层中文映射：内部枚举值保留在 JSON 报告中，界面与 CLI 只做展示转换。
public static class DisplayText
{
    public static string Strength(EvidenceStrength strength) => strength switch
    {
        EvidenceStrength.High => "高置信度",
        EvidenceStrength.Medium => "解压包·需确认",
        _ => "低置信度"
    };

    public static string Kind(InstallKind kind) => kind switch
    {
        InstallKind.Portable => "解压软件",
        InstallKind.Installed => "安装版",
        InstallKind.InstalledDomainUnmatched => "安装域存疑",
        _ => "待确认"
    };

    public static string Category(CandidateCategory category) => category switch
    {
        CandidateCategory.PortableApp => "应用",
        CandidateCategory.Game => "游戏",
        CandidateCategory.RuntimeSdk => "运行时/工具",
        CandidateCategory.DriverPackage => "驱动/安装包",
        CandidateCategory.Component => "组件",
        _ => "未知"
    };

    public static string Verdict(ProtectionVerdict verdict) => verdict switch
    {
        ProtectionVerdict.Allow => "允许",
        ProtectionVerdict.RequireConfirmation => "需确认",
        _ => "禁止"
    };

    public static string Risk(RiskLevel risk) => risk switch
    {
        RiskLevel.High => "高",
        RiskLevel.Medium => "中",
        _ => "低"
    };

    public static string ResidualKind(ResidualKind kind) => kind switch
    {
        Uninstaller.Core.ResidualKind.Directory => "目录",
        Uninstaller.Core.ResidualKind.File => "文件",
        Uninstaller.Core.ResidualKind.RegistryValue => "注册表值",
        Uninstaller.Core.ResidualKind.RegistryKey => "注册表键",
        Uninstaller.Core.ResidualKind.Service => "服务",
        Uninstaller.Core.ResidualKind.ScheduledTask => "计划任务",
        Uninstaller.Core.ResidualKind.FirewallRule => "防火墙规则",
        _ => "环境变量"
    };

    public static string Status(ExecutionStatus status) => status switch
    {
        ExecutionStatus.Planned => "待执行",
        ExecutionStatus.BackedUp => "已备份",
        ExecutionStatus.Deleted => "已清理",
        ExecutionStatus.Skipped => "已跳过",
        ExecutionStatus.PendingReboot => "待重启",
        ExecutionStatus.Failed => "失败",
        _ => "已回滚"
    };

    public static string Source(EvidenceSource source) => source switch
    {
        EvidenceSource.Shortcut => "快捷方式",
        EvidenceSource.DirectoryScan => "目录扫描",
        EvidenceSource.RecentDocument => "最近使用",
        EvidenceSource.JumpList => "跳转列表",
        EvidenceSource.Prefetch => "预读取",
        EvidenceSource.Manual => "手动指定",
        EvidenceSource.VersionInfo => "版本信息",
        EvidenceSource.RegistryPath => "注册表路径",
        EvidenceSource.PortableLayout => "便携特征",
        _ => "卸载项"
    };

    public static string Version(string? raw) => VersionNormalizer.Normalize(raw);
}

// 版本号仅用于展示规范化；原始值保留在报告中，匹配逻辑不受影响。
public static class VersionNormalizer
{
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var match = Regex.Match(raw, @"^\s*[vV]?\s*(\d+(?:[.,_]\s*\d+){0,3})");
        if (!match.Success) return "";
        return Regex.Replace(match.Groups[1].Value, @"[,_\s]+", ".");
    }
}
