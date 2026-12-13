using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Uninstaller.Engine;

// 重启后删除队列：登记与取消成对出现，回滚时可撤销尚未生效的登记。
// 注意：MoveFileEx(target, null, DELAY_UNTIL_REBOOT) 是“登记删除”；
// 取消必须从 PendingFileRenameOperations 中移除对应条目，再次调用 MoveFileEx 只会重复登记。
public static class RebootDeleter
{
    private const uint MoveFileDelayUntilReboot = 0x4;
    private const string SessionManagerKey = @"SYSTEM\CurrentControlSet\Control\Session Manager";
    private const string PendingValueName = "PendingFileRenameOperations";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string? existingName, string? newName, uint flags);

    public static void Schedule(string target)
    {
        if (!MoveFileEx(target, null, MoveFileDelayUntilReboot))
            throw new InvalidOperationException($"登记重启删除失败（Win32 错误 {Marshal.GetLastWin32Error()}，通常需要管理员权限）");
    }

    // 目录占用时逐文件登记：先文件后目录（深目录在前），保证重启时按序删除。
    // 返回已成功登记的路径与首个失败原因；调用方决定部分登记时回退。
    public static (List<string> Scheduled, string Error) ScheduleTree(string target)
    {
        var scheduled = new List<string>();
        try
        {
            if (File.Exists(target))
            {
                Schedule(target);
                scheduled.Add(target);
                return (scheduled, "");
            }
            if (!Directory.Exists(target)) return (scheduled, "");
            var files = new List<string>();
            var directories = new List<string>();
            Collect(target, files, directories);
            foreach (var file in files)
            {
                Schedule(file);
                scheduled.Add(file);
            }
            foreach (var directory in directories.OrderByDescending(x => x.Length))
            {
                Schedule(directory);
                scheduled.Add(directory);
            }
            return (scheduled, "");
        }
        catch (Exception ex) { return (scheduled, ex.Message); }
    }

    private static void Collect(string root, List<string> files, List<string> directories)
    {
        foreach (var file in Directory.EnumerateFiles(root))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
            files.Add(file);
        }
        foreach (var child in Directory.EnumerateDirectories(root))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
            Collect(child, files, directories);
            directories.Add(child);
        }
        directories.Add(root);
    }

    public static void Cancel(string target) => CancelAll([target]);

    public static void CancelAll(IEnumerable<string> targets)
    {
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(SessionManagerKey, true)
            ?? throw new InvalidOperationException("无法打开会话管理器注册表键（需要管理员权限）");
        if (key.GetValue(PendingValueName) is not string[] entries || entries.Length == 0) return;
        var filtered = FilterEntries(entries, targets);
        if (filtered.Length == entries.Length) return;
        if (filtered.Length == 0) key.DeleteValue(PendingValueName, false);
        else key.SetValue(PendingValueName, filtered, RegistryValueKind.MultiString);
    }

    // PendingFileRenameOperations 为成对的 REG_MULTI_SZ：源路径、目标路径（删除登记的目标为空串）。
    public static string[] FilterEntries(string[] entries, IEnumerable<string> targets)
    {
        var set = targets.Select(StripDevicePrefix).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        for (var i = 0; i < entries.Length; i += 2)
        {
            var source = entries[i];
            var destination = i + 1 < entries.Length ? entries[i + 1] : "";
            if (set.Contains(StripDevicePrefix(source))) continue;
            result.Add(source);
            result.Add(destination);
        }
        return result.ToArray();
    }

    internal static string StripDevicePrefix(string path)
        => path.StartsWith(@"\??\", StringComparison.Ordinal) ? path[4..] : path;
}
