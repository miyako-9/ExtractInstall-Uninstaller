using System.Text.Json.Serialization;

namespace Uninstaller.Core;

public enum InstallKind { Portable, Installed, Uncertain, InstalledDomainUnmatched }
public enum EvidenceStrength { High, Medium, Low }
public enum CandidateCategory { PortableApp, Game, RuntimeSdk, DriverPackage, Component, Unknown }
public enum RiskLevel { High, Medium, Low }
public enum ProtectionVerdict { Allow, RequireConfirmation, Deny }
public enum ResidualKind { Directory, File, RegistryValue, RegistryKey, Service, ScheduledTask, EnvironmentVariable, FirewallRule }
public enum ExecutionStatus { Planned, BackedUp, Deleted, Skipped, PendingReboot, Failed, RolledBack }
public enum EvidenceSource { Shortcut, DirectoryScan, RecentDocument, JumpList, Prefetch, Manual, VersionInfo, RegistryPath, PortableLayout, InstalledEntry }

public sealed class Evidence
{
    public EvidenceSource Source { get; set; }
    public string Detail { get; set; } = "";
    public int Weight { get; set; }
}

public sealed class SoftwareProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string PrimaryExe { get; set; } = "";
    public string InstallRoot { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";
    public string GroupKey { get; set; } = "";
    public string ParentRoot { get; set; } = "";
    public string MatchedInstallEntry { get; set; } = "";
    public string InstallDomain { get; set; } = "";
    public List<string> ChildDirectories { get; set; } = [];
    public List<string> ChildExecutables { get; set; } = [];
    public InstallKind Kind { get; set; } = InstallKind.Uncertain;
    public EvidenceStrength Strength { get; set; } = EvidenceStrength.High;
    public CandidateCategory Category { get; set; } = CandidateCategory.Unknown;
    public bool NameAmbiguous { get; set; }
    public List<string> PackageMarkers { get; set; } = [];
    public int Score { get; set; }
    public List<string> ExecutableNames { get; set; } = [];
    public List<string> SignatureFiles { get; set; } = [];
    public List<Evidence> Evidence { get; set; } = [];
    public DateTimeOffset DiscoveredAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public string DisplayName => !string.IsNullOrWhiteSpace(ProductName) && !IsEngineProduct(ProductName) ? ProductName :
        !string.IsNullOrWhiteSpace(Name) ? Name : Path.GetFileName(InstallRoot);

    // 共享引擎/运行时/补丁的产品名不覆盖文件夹显示名。
    public static bool IsEngineProduct(string productName)
    {
        var normalized = productName.Trim().ToLowerInvariant();
        if (normalized.Contains("补丁") || normalized.Contains("script engine")) return true;
        var engines = new[] { "cs2", "unity", "electron", "node.js", "nw.js", "python", "kirikiri", "microsoft® .net", "microsoft .net", "microsoft® windows® operating system" };
        return engines.Any(x => normalized == x || normalized.StartsWith(x + " "));
    }
}

public sealed class ResidualItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ResidualKind Kind { get; set; }
    public string Target { get; set; } = "";
    public string Description { get; set; } = "";
    public string Evidence { get; set; } = "";
    public RiskLevel Risk { get; set; } = RiskLevel.Low;
    public ProtectionVerdict Verdict { get; set; } = ProtectionVerdict.RequireConfirmation;
    public string Reason { get; set; } = "";
    public bool Selected { get; set; }
    public int Stage { get; set; } = 2;
    public ExecutionStatus Status { get; set; } = ExecutionStatus.Planned;
    public string BackupPath { get; set; } = "";
    public bool BackupVerified { get; set; }
    public string Error { get; set; } = "";
    // 重启后删除的已登记路径清单；回滚时逐条取消登记。
    public List<string> RebootPendingPaths { get; set; } = [];

    // Registry metadata. RegistryView: 0 = default, 64 = Registry64, 32 = Registry32.
    public string RegistryHive { get; set; } = "";
    public string RegistryKeyPath { get; set; } = "";
    public string RegistryValueName { get; set; } = "";
    public int RegistryView { get; set; }

    // Environment variable metadata.
    public string EnvironmentName { get; set; } = "";
    public string EnvironmentOriginalValue { get; set; } = "";
    public string EnvironmentNewValue { get; set; } = "";

    // 注册表回滚冲突检测：删除前捕获的值快照；回滚时当前值仍存在且与快照不一致即判定被第三方改动。
    public string RegistrySnapshotValue { get; set; } = "";
    public bool ConflictDetected { get; set; }
}

// 服务删除前的配置快照，回滚时用于 sc create + sc config 重建，替代仅注册表导入。
public sealed class ServiceSnapshot
{
    public string ServiceName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public int Type { get; set; }
    public int Start { get; set; }
    public int ErrorControl { get; set; } = 1;
    public string Group { get; set; } = "";
    public string DependOnService { get; set; } = "";
    public string DependOnGroup { get; set; } = "";
    public string ObjectName { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class UninstallPlan
{
    public string OperationId { get; set; } = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
    public SoftwareProfile Profile { get; set; } = new();
    public List<ResidualItem> Items { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? AppliedAt { get; set; }
    public DateTimeOffset? RolledBackAt { get; set; }
    public string BackupDirectory { get; set; } = "";
    public bool IsApplied { get; set; }
    public List<string> Warnings { get; set; } = [];
}

public sealed class CandidateScanResult
{
    public List<SoftwareProfile> Profiles { get; set; } = [];
    public List<SoftwareProfile> LowConfidenceProfiles { get; set; } = [];
    public List<SoftwareProfile> InstalledDomainProfiles { get; set; } = [];
    public List<string> SkippedInstalled { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public sealed class ScanOptions
{
    public bool IncludeDirectoryScan { get; set; } = true;
    public bool IncludeSubpackages { get; set; } = true;
    public bool IncludeRegistry { get; set; } = true;
    public bool IncludeServicesAndTasks { get; set; } = true;
    public bool IncludeEnvironment { get; set; } = true;
    public int MaxRegistryResults { get; set; } = 500;
    public List<string> AdditionalRoots { get; set; } = [];
}
