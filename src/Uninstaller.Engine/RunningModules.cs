using System.Diagnostics;
using Uninstaller.Core;

namespace Uninstaller.Engine;

public sealed record ProcessHolder(int Id, string Name, string ModulePath);

// 运行中依赖保护：枚举进程模块，找出仍在加载软件目录内 DLL/EXE 的进程。
public static class RunningModuleHolders
{
    // 系统关键进程与桌面外壳不在“结束进程”范围内；其占用走重启后删除队列兜底。
    private static readonly HashSet<string> SystemCriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "explorer", "conhost"
    };

    public static bool IsSystemCritical(string processName) => SystemCriticalNames.Contains(processName);

    public static List<ProcessHolder> Find(string root)
    {
        var holders = new List<ProcessHolder>();
        if (string.IsNullOrWhiteSpace(root)) return holders;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == Environment.ProcessId) continue;
                foreach (ProcessModule module in process.Modules)
                {
                    var file = module.FileName;
                    if (string.IsNullOrWhiteSpace(file) || !PathSafety.IsUnder(file, root)) continue;
                    holders.Add(new ProcessHolder(process.Id, process.ProcessName, file));
                    break;
                }
            }
            catch { }
            finally { process.Dispose(); }
        }
        return holders;
    }
}
