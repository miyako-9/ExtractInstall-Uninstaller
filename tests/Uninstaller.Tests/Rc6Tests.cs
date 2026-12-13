using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class Rc6Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public Rc6Tests() => Directory.CreateDirectory(_root);

    private string BuildPackage(string name)
    {
        var package = Path.Combine(_root, name);
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, name + ".exe"), new string('x', 1024));
        return package;
    }

    private static ScanOptions QuietOptions => new()
    {
        IncludeDirectoryScan = false,
        IncludeRegistry = false,
        IncludeServicesAndTasks = false,
        IncludeEnvironment = false
    };

    [Fact]
    public void Cache_Fingerprint_StableWhenUnchanged_ChangesOnFileChange()
    {
        var package = BuildPackage("Alpha");
        var first = ScanCacheStore.ComputeFingerprint(package);
        var second = ScanCacheStore.ComputeFingerprint(package);
        Assert.Equal(first, second);

        File.WriteAllText(Path.Combine(package, "Alpha.exe"), new string('y', 4096));
        var afterChange = ScanCacheStore.ComputeFingerprint(package);
        Assert.NotEqual(first, afterChange);
    }

    [Fact]
    public void Cache_RoundTrip_PreservesIdentity()
    {
        var package = BuildPackage("Beta");
        var dataRoot = Path.Combine(_root, "data");
        var fingerprint = ScanCacheStore.ComputeFingerprint(package)!;
        var cache = new ScanCacheStore(dataRoot);
        cache.Load();
        cache.Set(package, fingerprint, new CachedProfile
        {
            Name = "Beta",
            InstallRoot = package,
            PrimaryExe = Path.Combine(package, "Beta.exe"),
            ExecutableNames = ["Beta.exe"]
        });
        cache.Save();

        var reloaded = new ScanCacheStore(dataRoot);
        reloaded.Load();
        Assert.True(reloaded.TryGet(package, fingerprint, out var hit));
        Assert.Equal("Beta", hit.Name);
        Assert.Equal("Beta.exe", Assert.Single(hit.ExecutableNames));
    }

    [Fact]
    public void Cache_CorruptFile_FallsBackToEmpty()
    {
        var package = BuildPackage("Gamma");
        var dataRoot = Path.Combine(_root, "data");
        Directory.CreateDirectory(dataRoot);
        File.WriteAllText(Path.Combine(dataRoot, "cache.json"), "{not json");

        var cache = new ScanCacheStore(dataRoot);
        cache.Load();
        Assert.False(cache.TryGet(package, "any-fingerprint", out _));
    }

    [Fact]
    public void Discover_ReusesCachedProfile_WhenFingerprintMatches()
    {
        var package = BuildPackage("Delta");
        var dataRoot = Path.Combine(_root, "data2");
        var fingerprint = ScanCacheStore.ComputeFingerprint(package)!;
        var cache = new ScanCacheStore(dataRoot);
        cache.Load();
        cache.Set(package, fingerprint, new CachedProfile
        {
            Name = "Delta",
            InstallRoot = package,
            PrimaryExe = Path.Combine(package, "Delta.exe"),
            ExecutableNames = ["Delta.exe"],
            Evidence = [new Evidence { Source = EvidenceSource.Manual, Detail = package, Weight = 100 }]
        });
        cache.Save();

        var result = new DiscoveryService(dataRoot).Discover(new ScanOptions
        {
            IncludeDirectoryScan = false,
            AdditionalRoots = [package],
            IncludeRegistry = false,
            IncludeServicesAndTasks = false,
            IncludeEnvironment = false
        });

        var profile = Assert.Single(result.Profiles, x => x.InstallRoot.Equals(package, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Delta", profile.Name);
        Assert.Equal(Path.Combine(package, "Delta.exe"), profile.PrimaryExe);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
