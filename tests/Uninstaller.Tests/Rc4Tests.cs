using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class Rc4Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public Rc4Tests() => Directory.CreateDirectory(_root);

    private string BuildPackage(string name)
    {
        var package = Path.Combine(_root, name);
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, name + ".exe"), new string('x', 1024));
        return package;
    }

    private static ScanOptions QuietOptions => new()
    {
        IncludeRegistry = false,
        IncludeServicesAndTasks = false,
        IncludeEnvironment = false
    };

    [Fact]
    public void Rollback_Eligibility_BlocksUnappliedAlreadyRolledBackAndStalePlan()
    {
        var a = BuildPackage("Alpha");
        var services = new PlanService(Path.Combine(_root, "data"));

        var p0 = services.CreatePlan(new ProfileBuilder().BuildFromRoot(a, null, EvidenceSource.Manual), QuietOptions);
        var p1 = services.CreatePlan(new ProfileBuilder().BuildFromRoot(a, null, EvidenceSource.Manual), QuietOptions);
        var p2 = services.CreatePlan(new ProfileBuilder().BuildFromRoot(a, null, EvidenceSource.Manual), QuietOptions);
        p2.CreatedAt = p1.CreatedAt.AddSeconds(1);
        p1.IsApplied = true;
        p2.IsApplied = true;
        services.SavePlan(p1);
        services.SavePlan(p2);

        // 未执行：拒绝。
        Assert.Throws<InvalidOperationException>(() => services.ValidateRollbackEligibility(p0));

        // 早期计划存在更新的未回滚计划：拒绝并指向最新计划。
        var stale = Assert.Throws<InvalidOperationException>(() => services.ValidateRollbackEligibility(p1));
        Assert.Contains("更新的未回滚计划", stale.Message);
        Assert.Contains(p2.OperationId, stale.Message);

        // 最新计划：通过。
        services.ValidateRollbackEligibility(p2);

        // 已回滚计划再次回滚：拒绝，避免旧备份覆盖当前文件。
        p1.RolledBackAt = DateTimeOffset.Now;
        services.SavePlan(p1);
        var rolled = Assert.Throws<InvalidOperationException>(() => services.ValidateRollbackEligibility(p1));
        Assert.Contains("已回滚", rolled.Message);
    }

    [Fact]
    public void Rollback_DifferentRoots_AreIndependent()
    {
        var a = BuildPackage("Alpha");
        var b = BuildPackage("Beta");
        var services = new PlanService(Path.Combine(_root, "data"));
        var p1 = services.CreatePlan(new ProfileBuilder().BuildFromRoot(a, null, EvidenceSource.Manual), QuietOptions);
        var p2 = services.CreatePlan(new ProfileBuilder().BuildFromRoot(b, null, EvidenceSource.Manual), QuietOptions);
        p1.IsApplied = true;
        p2.IsApplied = true;
        services.SavePlan(p1);
        services.SavePlan(p2);
        // 不同软件互不构成“更新计划”，各自可回滚。
        services.ValidateRollbackEligibility(p1);
        services.ValidateRollbackEligibility(p2);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
