using System.Text.Json;
using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class V08Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public V08Tests() => Directory.CreateDirectory(_root);

    private static UninstallPlan BuildPlan(string root)
    {
        var package = Path.Combine(root, "VerifyApp");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "VerifyApp.exe"), new string('x', 2048));
        File.WriteAllText(Path.Combine(package, "config.ini"), "a=1");
        var profile = new ProfileBuilder().BuildFromRoot(package, null, EvidenceSource.Manual);
        return new PlanService(Path.Combine(root, "data")).CreatePlan(profile,
            new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false });
    }

    [Fact]
    public void BackupIntegrity_PassesForConsistentCopyAndMarksVerified()
    {
        var services = new PlanService(Path.Combine(_root, "data"));
        var plan = BuildPlan(_root);
        var executor = new OperationExecutor(services);
        var result = executor.Execute(plan, false);
        Assert.All(result.Items.Where(x => x.Selected), x => Assert.True(x.BackupVerified));
        Assert.All(result.Items, x => Assert.NotEqual(ExecutionStatus.Failed, x.Status));
    }

    [Fact]
    public void CorruptedBackup_IsDetectedByDirectoryStats()
    {
        var plan = BuildPlan(_root);
        var item = plan.Items.First(x => x.Kind == ResidualKind.Directory);
        var verify = typeof(OperationExecutor).GetMethod("VerifyBackup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        // 手工备份并截断一个副本文件，模拟复制损坏。
        var directory = Path.Combine(plan.BackupDirectory, item.Id.ToString("N"));
        Directory.CreateDirectory(directory);
        item.BackupPath = Path.Combine(directory, new DirectoryInfo(item.Target).Name);
        var copy = typeof(OperationExecutor).GetMethod("CopyDirectory", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        copy.Invoke(null, [item.Target, item.BackupPath, false]);
        File.WriteAllText(Path.Combine(item.BackupPath, "config.ini"), "truncated");
        var ex = Assert.Throws<System.Reflection.TargetInvocationException>(() => verify.Invoke(null, [plan, item]));
        Assert.Contains("目录副本不一致", ex.InnerException!.Message);
    }

    [Fact]
    public void AuditLog_AppendsExecuteAndRollbackEntries()
    {
        var services = new PlanService(Path.Combine(_root, "data"));
        var plan = BuildPlan(_root);
        var log = new AuditLog(services.DataRoot);
        log.Append("execute", plan);
        log.Append("rollback", plan);
        var lines = File.ReadAllLines(log.LogPath);
        Assert.Equal(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.Equal("execute", first.RootElement.GetProperty("Action").GetString());
        Assert.Equal(plan.OperationId, first.RootElement.GetProperty("OperationId").GetString());
        Assert.True(first.RootElement.GetProperty("Items").GetArrayLength() > 0);
    }

    [Fact]
    public void CrashLog_WritesExceptionDetails()
    {
        var file = CrashLog.Write(Path.Combine(_root, "data"), "测试上下文", new InvalidOperationException("测试异常"));
        var text = File.ReadAllText(file);
        Assert.Contains("测试上下文", text);
        Assert.Contains("测试异常", text);
        Assert.Contains("InvalidOperationException", text);
    }

    [Fact]
    public void SharingViolation_IsClassifiedForRebootQueue()
    {
        var method = typeof(OperationExecutor).GetMethod("IsSharingViolation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Assert.True((bool)method.Invoke(null, [new IOException()])!);
        Assert.False((bool)method.Invoke(null, [new InvalidOperationException()])!);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
