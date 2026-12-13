using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class Rc5Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public Rc5Tests() => Directory.CreateDirectory(_root);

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
    public void Report_Markdown_ContainsProfileItemsDenyReasonWarningsAndBackupPath()
    {
        var a = BuildPackage("Alpha");
        var services = new PlanService(Path.Combine(_root, "data"));
        var plan = services.CreatePlan(new ProfileBuilder().BuildFromRoot(a, null, EvidenceSource.Manual), QuietOptions);

        var deny = plan.Items.First();
        deny.Verdict = ProtectionVerdict.Deny;
        deny.Reason = "系统目录禁止整键删除";
        plan.Warnings.Add("跳转列表仅展示不删除");

        var markdown = PlanReport.ToMarkdown(plan);

        Assert.Contains("Alpha", markdown);
        Assert.Contains(plan.BackupDirectory, markdown);
        Assert.Contains("系统目录禁止整键删除", markdown);
        Assert.Contains("跳转列表仅展示不删除", markdown);
        Assert.Contains("待执行", markdown);
        Assert.Contains("卸载", markdown);
        Assert.Contains(deny.Target, markdown);
    }

    [Fact]
    public void Report_Markdown_ReflectsAppliedAndRolledBackState()
    {
        var a = BuildPackage("Beta");
        var services = new PlanService(Path.Combine(_root, "data"));
        var plan = services.CreatePlan(new ProfileBuilder().BuildFromRoot(a, null, EvidenceSource.Manual), QuietOptions);

        plan.IsApplied = true;
        Assert.Contains("已执行", PlanReport.ToMarkdown(plan));

        plan.RolledBackAt = DateTimeOffset.Now;
        Assert.Contains("已回滚", PlanReport.ToMarkdown(plan));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
