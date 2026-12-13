using Microsoft.Win32;
using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class Rc7Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));
    private readonly string _keyPath = $"Software\\UninstallerTests\\{Guid.NewGuid():N}";

    public Rc7Tests() => Directory.CreateDirectory(_root);

    [Fact]
    public void VersionCompare_NumericAndPrerelease()
    {
        Assert.True(UpdateChecker.CompareVersion("1.2.3", "1.2.2") > 0);
        Assert.Equal(0, UpdateChecker.CompareVersion("1.2.3", "v1.2.3"));
        Assert.True(UpdateChecker.CompareVersion("2.0.0", "1.9.9") > 0);
        Assert.True(UpdateChecker.CompareVersion("1.0.0-rc2.3", "1.0.0") < 0);
        Assert.True(UpdateChecker.CompareVersion("1.0.0", "1.0.0-rc2.3") > 0);
    }

    [Fact]
    public void ServiceSnapshot_RoundTrip_PreservesFields()
    {
        var snapshot = new ServiceSnapshot
        {
            ServiceName = "demo-svc",
            DisplayName = "演示服务",
            ImagePath = "C:\\tools\\demo.exe",
            Type = 16,
            Start = 3,
            ErrorControl = 1,
            Group = "NetDDEGroup",
            DependOnService = "RpcSs",
            DependOnGroup = "",
            ObjectName = "LocalSystem",
            Description = "演示说明"
        };
        var path = Path.Combine(_root, "service.json");
        JsonStore.Save(path, snapshot);
        var back = JsonStore.Load<ServiceSnapshot>(path);

        Assert.Equal(snapshot.ServiceName, back.ServiceName);
        Assert.Equal(snapshot.DisplayName, back.DisplayName);
        Assert.Equal(snapshot.ImagePath, back.ImagePath);
        Assert.Equal(snapshot.Type, back.Type);
        Assert.Equal(snapshot.Start, back.Start);
        Assert.Equal(snapshot.Group, back.Group);
        Assert.Equal(snapshot.DependOnService, back.DependOnService);
        Assert.Equal(snapshot.ObjectName, back.ObjectName);
        Assert.Equal(snapshot.Description, back.Description);
    }

    [Fact]
    public void RegistryValueConflict_SameSnapshotNoConflict_ChangedValueConflict()
    {
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(_keyPath, true);
        key.SetValue("BinPath", "C:\\old.exe");

        var item = new ResidualItem
        {
            RegistryHive = "HKEY_CURRENT_USER",
            RegistryKeyPath = _keyPath,
            RegistryValueName = "BinPath",
            RegistrySnapshotValue = "C:\\old.exe"
        };

        Assert.False(OperationExecutor.HasRegistryValueConflict(item));

        key.SetValue("BinPath", "C:\\third-party.exe");
        Assert.True(OperationExecutor.HasRegistryValueConflict(item));

        key.DeleteValue("BinPath", false);
        Assert.False(OperationExecutor.HasRegistryValueConflict(item));
    }

    [Fact]
    public void RegistryKeyConflict_AbsentNoConflict_RecreatedConflict()
    {
        var item = new ResidualItem
        {
            RegistryHive = "HKEY_CURRENT_USER",
            RegistryKeyPath = _keyPath,
            RegistryValueName = "BinPath"
        };

        Assert.False(OperationExecutor.HasRegistryKeyConflict(item));

        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using (baseKey.CreateSubKey(_keyPath, true)) { }
        Assert.True(OperationExecutor.HasRegistryKeyConflict(item));
    }

    public void Dispose()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            baseKey.DeleteSubKeyTree(_keyPath, false);
        }
        catch { }
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
