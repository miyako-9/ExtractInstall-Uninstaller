using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class SubdirectoryPrimaryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public SubdirectoryPrimaryTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void RootWithOnlyUninstaller_ProbesBinForPrimary()
    {
        var package = Path.Combine(_root, "DemoApp");
        var bin = Path.Combine(package, "bin");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(Path.Combine(package, "saves"));
        File.WriteAllText(Path.Combine(package, "unins000.exe"), "placeholder");
        File.WriteAllText(Path.Combine(bin, "DemoApp.exe"), new string('x', 2048));
        File.WriteAllText(Path.Combine(bin, "QtWebEngineProcess.exe"), "placeholder");

        var profile = new ProfileBuilder().BuildFromRoot(package);
        Assert.Equal(Path.Combine(bin, "DemoApp.exe"), profile.PrimaryExe);
        Assert.Contains(profile.PackageMarkers, m => m.StartsWith("主程序位于子目录"));
    }

    [Fact]
    public void UninstallerOnlyRoot_BinIsNotSkippedAndPackageIsMediumConfidence()
    {
        var package = Path.Combine(_root, "DemoApp");
        var bin = Path.Combine(package, "bin");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(Path.Combine(package, "saves"));
        File.WriteAllText(Path.Combine(package, "unins000.exe"), "placeholder");
        File.WriteAllText(Path.Combine(bin, "DemoApp.exe"), new string('x', 2048));

        // 通过容器目录发现（目录扫描证据）→ 中等置信度；显式指定目录本身属手动证据，为高置信度。
        var result = new DiscoveryService().Discover(new ScanOptions { IncludeDirectoryScan = false, AdditionalRoots = [_root] });
        var profiles = result.Profiles.Where(x => PathSafety.IsUnder(x.InstallRoot, package)).ToList();
        var merged = Assert.Single(profiles);
        Assert.Equal(package, merged.InstallRoot);
        Assert.Equal(Path.Combine(bin, "DemoApp.exe"), merged.PrimaryExe);
        Assert.Equal(EvidenceStrength.Medium, merged.Strength);
    }

    [Fact]
    public void NormalRootWithBin_KeepsTopLevelPrimary()
    {
        var package = Path.Combine(_root, "NormalApp");
        var bin = Path.Combine(package, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(package, "NormalApp.exe"), "placeholder");
        File.WriteAllText(Path.Combine(bin, "helper.exe"), "placeholder");

        var result = new DiscoveryService().Discover(new ScanOptions { IncludeDirectoryScan = false, AdditionalRoots = [package] });
        var profiles = result.Profiles.Where(x => PathSafety.IsUnder(x.InstallRoot, package)).ToList();
        var profile = Assert.Single(profiles);
        Assert.Equal(Path.Combine(package, "NormalApp.exe"), profile.PrimaryExe);
    }

    [Fact]
    public void BinWithOnlyToolExecutables_DoesNotCreateProfile()
    {
        var package = Path.Combine(_root, "ToolsOnly");
        var bin = Path.Combine(package, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(package, "unins000.exe"), "placeholder");
        File.WriteAllText(Path.Combine(bin, "linguist.exe"), "placeholder");
        File.WriteAllText(Path.Combine(bin, "lconvert.exe"), "placeholder");

        var profile = new ProfileBuilder().BuildFromRoot(package);
        Assert.Equal("", profile.PrimaryExe);
    }

    [Fact]
    public void Merge_ReselectsPrimaryWhenParentPrimaryIsComponent()
    {
        var package = Path.Combine(_root, "MergeApp");
        var bin = Path.Combine(package, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(package, "unins000.exe"), "placeholder");
        File.WriteAllText(Path.Combine(bin, "MergeApp.exe"), new string('x', 2048));

        var parent = new SoftwareProfile
        {
            Name = "MergeApp",
            InstallRoot = package,
            PrimaryExe = Path.Combine(package, "unins000.exe"),
            ExecutableNames = ["unins000.exe"]
        };
        var child = new SoftwareProfile
        {
            Name = "bin",
            InstallRoot = bin,
            PrimaryExe = Path.Combine(bin, "MergeApp.exe"),
            ExecutableNames = ["MergeApp.exe"]
        };
        var merged = Assert.Single(CandidateAggregator.Aggregate([parent, child]));
        Assert.Equal(Path.Combine(bin, "MergeApp.exe"), merged.PrimaryExe);
    }

    [Fact]
    public void QtToolExecutables_AreComponents()
    {
        Assert.True(CandidateAggregator.IsComponentExecutable(@"E:\App\bin\QtWebEngineProcess.exe"));
        Assert.True(CandidateAggregator.IsComponentExecutable(@"E:\App\bin\linguist.exe"));
        Assert.True(CandidateAggregator.IsComponentExecutable(@"E:\App\bin\miniunz.exe"));
        Assert.False(CandidateAggregator.IsComponentExecutable(@"E:\App\bin\PacketTracer.exe"));
    }

    [Fact]
    public void PackageMarkers_RecognizeInstallerRemnantsAndResourceGroups()
    {
        var package = Path.Combine(_root, "MarkerApp");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "unins000.dat"), "data");
        Assert.True(ProfileBuilder.HasPackageMarkers(package));
        var resource = Path.Combine(_root, "ResourceApp");
        foreach (var dir in new[] { "templates", "help", "languages" }) Directory.CreateDirectory(Path.Combine(resource, dir));
        Assert.True(ProfileBuilder.HasPackageMarkers(resource));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
