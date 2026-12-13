namespace Uninstaller.Core;

public static class PathSafety
{
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        var fullPath = Path.GetFullPath(expanded);
        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root) && fullPath.Equals(root, StringComparison.OrdinalIgnoreCase)) return fullPath;
        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        try
        {
            var fullPath = Normalize(path);
            var fullRoot = Normalize(root);
            if (fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase)) return true;
            var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static string ResolveRealPath(string path)
    {
        var normalized = Normalize(path);
        try
        {
            FileSystemInfo info = Directory.Exists(normalized)
                ? new DirectoryInfo(normalized)
                : new FileInfo(normalized);
            var target = info.ResolveLinkTarget(true);
            return target is null ? normalized : Normalize(target.FullName);
        }
        catch { return normalized; }
    }

    public static bool IsProtected(string path, string? applicationDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string full;
        try { full = ResolveRealPath(path); } catch { return true; }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var protectedRoots = new List<string>
        {
            windows,
            Path.Combine(windows, "System32"),
            Path.Combine(windows, "SysWOW64"),
            Path.Combine(windows, "WinSxS"),
            Path.Combine(windows, "Boot"),
            Path.Combine(windows, "servicing")
        };
        if (!string.IsNullOrWhiteSpace(applicationDirectory)) protectedRoots.Add(applicationDirectory);
        return protectedRoots.Any(root => !string.IsNullOrWhiteSpace(root) && IsUnder(full, root));
    }

    public static bool IsUserDataLocation(string path)
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return new[] { documents, desktop, pictures, videos }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Any(root => IsUnder(path, root));
    }
}
