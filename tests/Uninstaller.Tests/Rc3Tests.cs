using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class Rc3Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public Rc3Tests() => Directory.CreateDirectory(_root);

    private string BuildPackage(string name)
    {
        var package = Path.Combine(_root, name);
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, name + ".exe"), new string('x', 1024));
        return package;
    }

    private static UninstallPlan MakePlan(string root, string dataRoot)
    {
        var profile = new ProfileBuilder().BuildFromRoot(root, null, EvidenceSource.Manual);
        return new PlanService(dataRoot).CreatePlan(profile,
            new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false });
    }

    [Fact]
    public void SanitizeFolderName_ReplacesInvalidCharsAndCollapsesSpaces()
    {
        Assert.Equal("My App", PlanService.SanitizeFolderName("  My   App  "));
        Assert.Equal("A-B-C", PlanService.SanitizeFolderName("A<B>C?"));
        Assert.Equal("", PlanService.SanitizeFolderName("   "));
    }

    [Fact]
    public void OperationDirectory_UsesReadableNameAndIsUnique()
    {
        var package = BuildPackage("Demo App");
        var dataRoot = Path.Combine(_root, "data");
        var first = MakePlan(package, dataRoot);
        var second = MakePlan(package, dataRoot);
        Assert.Contains("Demo App", Path.GetFileName(first.BackupDirectory));
        Assert.StartsWith(DateTime.Now.ToString("yyyyMMdd-HHmm"), Path.GetFileName(first.BackupDirectory));
        Assert.NotEqual(first.BackupDirectory, second.BackupDirectory);
        Assert.Equal(Path.GetFileName(first.BackupDirectory), first.OperationId);
        Assert.Equal(Path.GetFileName(second.BackupDirectory), second.OperationId);
    }

    [Fact]
    public void BatchPlans_HaveSeparateBackupsAndDoNotInterfere()
    {
        var a = BuildPackage("Alpha");
        var b = BuildPackage("Beta");
        var services = new PlanService(Path.Combine(_root, "data"));
        var planA = services.CreatePlan(new ProfileBuilder().BuildFromRoot(a, null, EvidenceSource.Manual),
            new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false });
        var planB = services.CreatePlan(new ProfileBuilder().BuildFromRoot(b, null, EvidenceSource.Manual),
            new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false });
        Assert.NotEqual(planA.BackupDirectory, planB.BackupDirectory);
        Assert.True(Directory.Exists(planA.BackupDirectory));
        Assert.True(Directory.Exists(planB.BackupDirectory));

        var executor = new OperationExecutor(services);
        var resultA = executor.Execute(planA, false);
        Assert.True(File.Exists(Path.Combine(planB.BackupDirectory, "plan.json")));
        Assert.True(Directory.Exists(b));
        Assert.False(Directory.Exists(a));
        Assert.All(resultA.Items.Where(x => x.Selected), x => Assert.NotEqual(ExecutionStatus.Failed, x.Status));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
