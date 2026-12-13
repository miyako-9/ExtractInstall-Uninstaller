using System.Text.Json;
using Uninstaller.Core;

namespace Uninstaller.Engine;

// 只追加的审计日志：执行与回滚的每个动作留痕，便于事后追溯。
public sealed class AuditLog
{
    private readonly object _sync = new();

    public AuditLog(string dataRoot) => LogPath = Path.Combine(dataRoot, "logs", "audit.jsonl");

    public string LogPath { get; }

    public void Append(string action, UninstallPlan plan)
    {
        var entry = new
        {
            Timestamp = DateTimeOffset.Now,
            Action = action,
            OperationId = plan.OperationId,
            Software = plan.Profile.DisplayName,
            InstallRoot = plan.Profile.InstallRoot,
            BackupDirectory = plan.BackupDirectory,
            Items = plan.Items.Select(x => new
            {
                x.Kind,
                x.Stage,
                x.Target,
                x.Selected,
                x.Status,
                x.Verdict,
                x.BackupVerified,
                x.Error
            })
        };
        var line = JsonSerializer.Serialize(entry) + Environment.NewLine;
        lock (_sync)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, line);
        }
    }
}

// 崩溃日志：进程不再静默退出，异常类型、堆栈、版本与系统信息写入数据根 logs。
public static class CrashLog
{
    public static string Write(string dataRoot, string context, Exception exception)
    {
        var directory = Path.Combine(dataRoot, "logs");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, $"crash-{DateTime.Now:yyyyMMdd-HHmmssfff}.log");
        var text = $"时间：{DateTimeOffset.Now}\n上下文：{context}\n版本：{typeof(CrashLog).Assembly.GetName().Version}\n系统：{Environment.OSVersion}\n异常：{exception}";
        try { File.WriteAllText(file, text); } catch { }
        return file;
    }
}
