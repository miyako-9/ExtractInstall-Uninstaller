using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public class PathSafetyTests
{
    [Fact]
    public void IsUnder_UsesDirectoryBoundary_NotStringPrefix()
    {
        Assert.True(PathSafety.IsUnder(@"E:\Apps\Demo\sub\file.txt", @"E:\Apps\Demo"));
        Assert.True(PathSafety.IsUnder(@"E:\Apps\Demo", @"E:\Apps\Demo"));
        Assert.False(PathSafety.IsUnder(@"E:\Apps\Demo-other\file.txt", @"E:\Apps\Demo"));
        Assert.False(PathSafety.IsUnder(@"E:\Apps", @"E:\Apps\Demo"));
    }

    [Fact]
    public void DriveRoot_NormalizationPreservesRoot()
    {
        Assert.Equal(@"E:\", PathSafety.Normalize(@"E:\"));
        Assert.True(PathSafety.IsUnder(@"E:\Apps\Demo", @"E:\"));
    }

    [Fact]
    public void DirectoryOnlyCandidate_IsNotPortableByDefault()
    {
        var root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Demo.exe"), "placeholder");
            var profile = new ProfileBuilder().BuildFromRoot(root);
            Assert.Equal(InstallKind.Uncertain, profile.Kind);
            var item = new ResidualItem { Kind = ResidualKind.Directory, Target = root };
            new RiskEvaluator().Evaluate(item, profile);
            Assert.Equal(ProtectionVerdict.RequireConfirmation, item.Verdict);
            Assert.False(item.Selected);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void PortableDirectoryWithUserSave_IsNotSelectedByDefault()
    {
        var root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Demo.exe"), "placeholder");
            File.WriteAllText(Path.Combine(root, "slot1.sav"), "user save");
            var profile = new ProfileBuilder().BuildFromRoot(root, null, EvidenceSource.Manual);
            var item = new ResidualItem { Kind = ResidualKind.Directory, Target = root };
            new RiskEvaluator().Evaluate(item, profile);
            Assert.Equal(ProtectionVerdict.RequireConfirmation, item.Verdict);
            Assert.False(item.Selected);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ProtectedWindowsDirectory_IsDenied()
    {
        var evaluator = new RiskEvaluator(@"C:\Apps\UninstallerTool");
        var item = new ResidualItem { Kind = ResidualKind.Directory, Target = Environment.GetFolderPath(Environment.SpecialFolder.Windows) };
        evaluator.Evaluate(item, new SoftwareProfile { InstallRoot = @"E:\Apps\Demo" });
        Assert.Equal(ProtectionVerdict.Deny, item.Verdict);
        Assert.False(item.Selected);
    }

    [Fact]
    public void UnrelatedDirectory_IsDenied()
    {
        var evaluator = new RiskEvaluator(@"C:\Apps\UninstallerTool");
        var item = new ResidualItem { Kind = ResidualKind.Directory, Target = @"E:\Unrelated\Data" };
        evaluator.Evaluate(item, new SoftwareProfile { InstallRoot = @"E:\Apps\Demo", Name = "Demo" });
        Assert.Equal(ProtectionVerdict.Deny, item.Verdict);
    }

    [Fact]
    public void RegistryValueOnly_IsHighConfidence()
    {
        var evaluator = new RiskEvaluator();
        var item = new ResidualItem { Kind = ResidualKind.RegistryValue, RegistryKeyPath = @"Software\Demo\Recent", RegistryValueName = "Path" };
        evaluator.Evaluate(item, new SoftwareProfile());
        Assert.Equal(ProtectionVerdict.Allow, item.Verdict);
        Assert.True(item.Selected);
    }
}

public sealed class OperationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));
    private readonly string _data;

    public OperationTests()
    {
        _data = Path.Combine(_root, "operation-data");
        Directory.CreateDirectory(Path.Combine(_root, "PortableDemo"));
        File.WriteAllText(Path.Combine(_root, "PortableDemo", "PortableDemo.exe"), "test executable placeholder");
        File.WriteAllText(Path.Combine(_root, "PortableDemo", "settings.ini"), "theme=dark");
    }

    [Fact]
    public void PlanRejectsDataFolderWithoutExecutable()
    {
        var dataOnly = Path.Combine(_root, "DataOnly");
        Directory.CreateDirectory(dataOnly);
        File.WriteAllText(Path.Combine(dataOnly, "notes.txt"), "user data");
        var profile = new ProfileBuilder().BuildFromRoot(dataOnly, null, EvidenceSource.Manual);
        Assert.Throws<InvalidOperationException>(() => new PlanService(_data).CreatePlan(profile,
            new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false }));
    }

    [Fact]
    public void PlanExecuteRollback_RestoresIsolatedPortableDirectory()
    {
        var portableRoot = Path.Combine(_root, "PortableDemo");
        var services = new PlanService(_data);
        var profile = new ProfileBuilder().BuildFromRoot(portableRoot, null, EvidenceSource.Manual);
        var plan = services.CreatePlan(profile, new ScanOptions { IncludeDirectoryScan = false, IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false });

        var item = Assert.Single(plan.Items);
        Assert.True(item.Selected);
        Assert.Equal(ProtectionVerdict.Allow, item.Verdict);
        Assert.False(plan.IsApplied);

        new OperationExecutor(services).Execute(plan, false);
        Assert.False(Directory.Exists(portableRoot));
        Assert.True(File.Exists(Path.Combine(item.BackupPath, "settings.ini")));

        new OperationExecutor(services).Rollback(plan);
        Assert.True(Directory.Exists(portableRoot));
        Assert.Equal("theme=dark", File.ReadAllText(Path.Combine(portableRoot, "settings.ini")));
        Assert.Equal(ExecutionStatus.RolledBack, item.Status);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
