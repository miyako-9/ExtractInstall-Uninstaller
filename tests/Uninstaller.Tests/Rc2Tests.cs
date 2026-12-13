using System.Reflection;
using System.Runtime.InteropServices;
using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class Rc2Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));
    private readonly List<string> _recentFiles = [];

    public Rc2Tests() => Directory.CreateDirectory(_root);

    private static string InvokeExtractor(string text)
    {
        var method = typeof(ResidualScanner).GetMethod("ExtractFirewallAppPath", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)method.Invoke(null, [text])!;
    }

    private string BuildPackage(string name = "Rc2App")
    {
        var package = Path.Combine(_root, name);
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, name + ".exe"), new string('x', 1024));
        File.WriteAllText(Path.Combine(package, "settings.ini"), "a=1");
        return package;
    }

    private string CreateRecentShortcut(string targetExe)
    {
        var shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Recent),
            $"Rc2Test-{Guid.NewGuid():N}.lnk");
        object? shell = null;
        object? shortcut = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell")!;
            shell = Activator.CreateInstance(type);
            dynamic dynamicShell = shell!;
            shortcut = dynamicShell.CreateShortcut(shortcutPath);
            ((dynamic)shortcut!).TargetPath = targetExe;
            ((dynamic)shortcut!).Save();
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
        _recentFiles.Add(shortcutPath);
        return shortcutPath;
    }

    [Fact]
    public void FirewallAppPath_ParsesModernAndLegacyFormats()
    {
        Assert.Equal(@"C:\Apps\Demo\demo.exe",
            InvokeExtractor(@"v2.30|Action=Allow|Active=TRUE|Dir=In|App=C:\Apps\Demo\demo.exe|Name=Demo"));
        Assert.Equal(@"C:\Apps\Demo\demo.exe",
            InvokeExtractor(@"C:\Apps\Demo\demo.exe:*:Enabled:Demo"));
        Assert.Equal("", InvokeExtractor(@"v2.30|Action=Allow|Dir=In|Protocol=6|LPort=80|Name=NoApp"));
        Assert.Equal("", InvokeExtractor(@"v2.30|App=\Device\HarddiskVolume2\app.exe|Name=Device"));
        Assert.Equal("", InvokeExtractor(""));
    }

    [Fact]
    public void FirewallRule_RequiresConfirmationAndNeverDenyBySharedKey()
    {
        var item = new ResidualItem
        {
            Kind = ResidualKind.FirewallRule,
            RegistryHive = "HKEY_LOCAL_MACHINE",
            RegistryKeyPath = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules",
            RegistryValueName = "{TEST-GUID}",
            RegistryView = 64
        };
        new RiskEvaluator().Evaluate(item, new SoftwareProfile { InstallRoot = @"C:\Apps\Demo" });
        Assert.Equal(ProtectionVerdict.RequireConfirmation, item.Verdict);
        Assert.False(item.Selected);
        Assert.Contains("防火墙", item.Reason);
    }

    [Fact]
    public void RecentShortcut_RequiresConfirmationInsteadOfDeny()
    {
        var package = BuildPackage();
        var shortcut = CreateRecentShortcut(Path.Combine(package, "Rc2App.exe"));
        var item = new ResidualItem { Kind = ResidualKind.File, Target = shortcut };
        new RiskEvaluator().Evaluate(item, new SoftwareProfile { InstallRoot = package, Kind = InstallKind.Portable });
        Assert.Equal(ProtectionVerdict.RequireConfirmation, item.Verdict);
        Assert.Equal(RiskLevel.Medium, item.Risk);
        Assert.False(item.Selected);
    }

    [Fact]
    public void RecentShortcut_IsDiscoveredAsFileResidualInStage2()
    {
        var package = BuildPackage();
        var shortcut = CreateRecentShortcut(Path.Combine(package, "Rc2App.exe"));
        var profile = new ProfileBuilder().BuildFromRoot(package, null, EvidenceSource.Manual);
        var plan = new PlanService(Path.Combine(_root, "data")).CreatePlan(profile,
            new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false });
        var item = plan.Items.FirstOrDefault(x => x.Kind == ResidualKind.File &&
            x.Target.Equals(shortcut, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(item);
        Assert.Equal(2, item!.Stage);
        Assert.Equal(ProtectionVerdict.RequireConfirmation, item.Verdict);
        Assert.Contains("Rc2App.exe", item.Evidence);
    }

    [Fact]
    public void PendingRenameFilter_RemovesOnlyMatchingPairsIncludingDevicePrefix()
    {
        var entries = new[]
        {
            @"\??\C:\Apps\Demo\locked.dll", "",
            @"\??\C:\Other\keep.dll", @"\??\C:\Other\renamed.dll",
            @"C:\Apps\Demo\second.dll", ""
        };
        var filtered = RebootDeleter.FilterEntries(entries, [@"C:\Apps\Demo\locked.dll", @"C:\Apps\Demo\second.dll"]);
        Assert.Equal(2, filtered.Length);
        Assert.Equal(@"\??\C:\Other\keep.dll", filtered[0]);
        Assert.Equal(@"\??\C:\Other\renamed.dll", filtered[1]);
        Assert.Empty(RebootDeleter.FilterEntries([@"\??\C:\Apps\Demo\locked.dll", ""], [@"C:\Apps\Demo\locked.dll"]));
    }

    [Fact]
    public void RunningModuleHolders_EmptyForUnusedDirectoryAndExcludesSelf()
    {
        var package = BuildPackage();
        Assert.Empty(RunningModuleHolders.Find(package));
        // 工具自身目录必然被当前进程加载，但当前进程必须被排除。
        var holders = RunningModuleHolders.Find(AppContext.BaseDirectory);
        Assert.All(holders, x => Assert.NotEqual(Environment.ProcessId, x.Id));
        Assert.True(RunningModuleHolders.IsSystemCritical("explorer"));
        Assert.False(RunningModuleHolders.IsSystemCritical("Rc2App"));
    }

    [Fact]
    public void ScheduleTree_MissingTargetReturnsEmptyWithoutError()
    {
        var (scheduled, error) = RebootDeleter.ScheduleTree(Path.Combine(_root, "not-exists.dll"));
        Assert.Empty(scheduled);
        Assert.Equal("", error);
    }

    [Fact]
    public void LockedFile_ExecuteNeverDeletesAndReportsOccupancy()
    {
        var package = BuildPackage();
        var exe = Path.Combine(package, "Rc2App.exe");
        var services = new PlanService(Path.Combine(_root, "data"));
        var profile = new ProfileBuilder().BuildFromRoot(package, null, EvidenceSource.Manual);
        var plan = services.CreatePlan(profile,
            new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false });
        // 独占删除但允许读：备份可完成，回收站删除必然遇到共享冲突。
        using var lockStream = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = new OperationExecutor(services).Execute(plan, false);
        var item = result.Items.First(x => x.Kind == ResidualKind.Directory && x.Target == package);
        Assert.True(item.BackupVerified);
        Assert.True(File.Exists(exe));
        if (item.Status == ExecutionStatus.PendingReboot)
        {
            // 管理员环境：登记成功，回滚必须能真正取消登记。
            Assert.NotEmpty(item.RebootPendingPaths);
            var rolledBack = new OperationExecutor(services).Rollback(result);
            var rolledItem = rolledBack.Items.First(x => x.Id == item.Id);
            Assert.Equal(ExecutionStatus.RolledBack, rolledItem.Status);
            Assert.Empty(rolledItem.RebootPendingPaths);
        }
        else
        {
            // 非管理员：登记失败必须显式报错，不得静默宣称待重启。
            Assert.Equal(ExecutionStatus.Failed, item.Status);
            Assert.Contains("占用", item.Error);
        }
        lockStream.Dispose();
        Assert.True(File.Exists(exe));
    }

    [Fact]
    public void TraceNotes_DoNotThrowAndPrefetchStaysEvidenceOnly()
    {
        var package = BuildPackage();
        var profile = new ProfileBuilder().BuildFromRoot(package, null, EvidenceSource.Manual);
        var notes = ResidualScanner.CollectTraceNotes(profile);
        Assert.All(notes, x => Assert.Contains("仅展示不删除", x));
    }

    public void Dispose()
    {
        foreach (var file in _recentFiles) { try { File.Delete(file); } catch { } }
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
