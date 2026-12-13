using System.Text.Json;

namespace Uninstaller.Core;

public static class JsonStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static void Save<T>(string path, T value)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporary = fullPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options));
        File.Move(temporary, fullPath, true);
    }

    public static T Load<T>(string path)
        => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
           ?? throw new InvalidDataException($"无法读取 JSON：{path}");
}
