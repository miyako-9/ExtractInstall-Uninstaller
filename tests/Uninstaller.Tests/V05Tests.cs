using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class V05DisplayTests
{
    [Theory]
    [InlineData("0, 481, 0", "0.481.0")]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("5.05.2026033004", "5.05.2026033004")]
    [InlineData("1.9.4-beta", "1.9.4")]
    [InlineData("abc", "")]
    [InlineData("", "")]
    public void VersionNormalizer_ProducesReadableDottedVersion(string raw, string expected)
        => Assert.Equal(expected, VersionNormalizer.Normalize(raw));

    [Fact]
    public void DisplayText_MapsEnumsToChinese()
    {
        Assert.Equal("解压包·需确认", DisplayText.Strength(EvidenceStrength.Medium));
        Assert.Equal("高置信度", DisplayText.Strength(EvidenceStrength.High));
        Assert.Equal("需确认", DisplayText.Verdict(ProtectionVerdict.RequireConfirmation));
        Assert.Equal("注册表值", DisplayText.ResidualKind(ResidualKind.RegistryValue));
        Assert.Equal("运行时/工具", DisplayText.Category(CandidateCategory.RuntimeSdk));
        Assert.Equal("快捷方式", DisplayText.Source(EvidenceSource.Shortcut));
    }
}

public sealed class V05ClassifierTests
{
    private static SoftwareProfile Profile(string root, string name = "", string product = "")
        => new() { InstallRoot = root, Name = name.Length > 0 ? name : Path.GetFileName(root), ProductName = product };

    [Fact]
    public void DriverPackage_RecognizedByPathAndName()
    {
        Assert.Equal(CandidateCategory.DriverPackage, CandidateClassifier.DetermineCategory(Profile(@"D:\Driver\2.AMD VGA")));
        Assert.Equal(CandidateCategory.DriverPackage, CandidateClassifier.DetermineCategory(Profile(@"E:\Packages\NVIDIA Graphics Driver")));
    }

    [Fact]
    public void RuntimeSdk_RecognizesDevToolsAndRuntimes()
    {
        Assert.Equal(CandidateCategory.RuntimeSdk, CandidateClassifier.DetermineCategory(Profile(@"E:\apache-tomcat-10.1.59-windows-x64\apache-tomcat-10.1.59")));
        Assert.Equal(CandidateCategory.RuntimeSdk, CandidateClassifier.DetermineCategory(Profile(@"E:\dev-tools\redis")));
        Assert.Equal(CandidateCategory.RuntimeSdk, CandidateClassifier.DetermineCategory(Profile(@"E:\andriodsdk\emulator")));
        Assert.Equal(CandidateCategory.RuntimeSdk, CandidateClassifier.DetermineCategory(Profile(@"E:\lz4_win64_v1_9_4")));
    }

    [Fact]
    public void Component_RecognizedByIntermediateBinSegment()
        => Assert.Equal(CandidateCategory.Component, CandidateClassifier.DetermineCategory(Profile(@"D:\QQ1\Bin\QQLiveMPlayer")));

    [Fact]
    public void Game_RecognizedBySaveMarkersAndUnityCrashHandler()
    {
        var withSave = Profile(@"E:\games\SomeGame");
        withSave.PackageMarkers.Add("存档");
        Assert.Equal(CandidateCategory.Game, CandidateClassifier.DetermineCategory(withSave));
        var unity = Profile(@"E:\games\UnityGame");
        unity.ExecutableNames.Add("UnityCrashHandler64.exe");
        Assert.Equal(CandidateCategory.Game, CandidateClassifier.DetermineCategory(unity));
        var vn = Profile(@"E:\games\VnGame");
        vn.PackageMarkers.AddRange(["Config", "Save"]);
        Assert.Equal(CandidateCategory.Game, CandidateClassifier.DetermineCategory(vn));
    }

    [Fact]
    public void SavesWithResourceGroup_IsAppNotGame()
    {
        var profile = Profile(@"E:\Cisco Packet Tracer 9.0.1", product: "Cisco Packet Tracer");
        profile.PrimaryExe = @"E:\Cisco Packet Tracer 9.0.1\bin\PacketTracer.exe";
        profile.PackageMarkers.AddRange(["Saves", "资源目录群：templates、help、languages"]);
        Assert.Equal(CandidateCategory.PortableApp, CandidateClassifier.DetermineCategory(profile));
    }

    [Fact]
    public void PortableApp_RecognizedForNormalPackage()
    {
        var profile = Profile(@"E:\Cisco Packet Tracer 9.0.1", product: "Cisco Packet Tracer");
        profile.PrimaryExe = @"E:\Cisco Packet Tracer 9.0.1\bin\PacketTracer.exe";
        profile.PackageMarkers.Add("资源目录群：templates、help、languages");
        Assert.Equal(CandidateCategory.PortableApp, CandidateClassifier.DetermineCategory(profile));
    }

    [Fact]
    public void Unknown_WhenNoEvidence()
        => Assert.Equal(CandidateCategory.Unknown, CandidateClassifier.DetermineCategory(Profile(@"E:\mystery")));

    [Fact]
    public void NameAmbiguous_FlagsShortOrGenericFolderNames()
    {
        Assert.True(CandidateClassifier.IsNameAmbiguous(Profile(@"E:\aaaaaaaaaaaaaaa\2\2")));
        Assert.True(CandidateClassifier.IsNameAmbiguous(Profile(@"C:\Users\hui\Downloads\Programs")));
        Assert.False(CandidateClassifier.IsNameAmbiguous(Profile(@"E:\Cisco Packet Tracer 9.0.1", product: "Cisco Packet Tracer")));
        Assert.False(CandidateClassifier.IsNameAmbiguous(Profile(@"E:\dev-tools\redis", product: "Redis")));
    }
}

public sealed class V05ProtectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public V05ProtectionTests() => Directory.CreateDirectory(_root);

    private ResidualItem EvaluateWholeDirectory(CandidateCategory category)
    {
        var package = Path.Combine(_root, "App");
        Directory.CreateDirectory(package);
        var profile = new SoftwareProfile
        {
            Name = "App",
            InstallRoot = package,
            PrimaryExe = Path.Combine(package, "App.exe"),
            Kind = InstallKind.Portable,
            Strength = EvidenceStrength.High,
            Category = category
        };
        var item = new ResidualItem { Kind = ResidualKind.Directory, Target = package };
        new RiskEvaluator().Evaluate(item, profile);
        return item;
    }

    [Fact]
    public void RuntimeSdkWholeDirectory_RequiresConfirmationEvenWhenHighStrength()
    {
        var item = EvaluateWholeDirectory(CandidateCategory.RuntimeSdk);
        Assert.Equal(ProtectionVerdict.RequireConfirmation, item.Verdict);
        Assert.False(item.Selected);
    }

    [Fact]
    public void DriverPackageWholeDirectory_RequiresConfirmation()
        => Assert.Equal(ProtectionVerdict.RequireConfirmation, EvaluateWholeDirectory(CandidateCategory.DriverPackage).Verdict);

    [Fact]
    public void ComponentWholeDirectory_IsDenied()
        => Assert.Equal(ProtectionVerdict.Deny, EvaluateWholeDirectory(CandidateCategory.Component).Verdict);

    [Fact]
    public void NormalPortableWholeDirectory_StillAllowed()
    {
        var item = EvaluateWholeDirectory(CandidateCategory.PortableApp);
        Assert.Equal(ProtectionVerdict.Allow, item.Verdict);
        Assert.True(item.Selected);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}

public sealed class V05DiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public V05DiscoveryTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void ComponentSubdirectory_IsDemotedToLowConfidence()
    {
        var component = Path.Combine(_root, "HostApp", "Bin", "Comp");
        Directory.CreateDirectory(Path.Combine(component, "saves"));
        File.WriteAllText(Path.Combine(component, "Comp.exe"), new string('x', 2048));

        var result = new DiscoveryService().Discover(new ScanOptions { IncludeDirectoryScan = false, AdditionalRoots = [_root] });
        Assert.Contains(result.LowConfidenceProfiles, x => x.InstallRoot.Equals(component, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.Profiles, x => x.InstallRoot.Equals(component, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void NormalPortablePackage_RemainsVisibleMediumConfidence()
    {
        var package = Path.Combine(_root, "PlainApp");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "PlainApp.exe"), new string('x', 2048));
        File.WriteAllText(Path.Combine(package, "config.ini"), "x=1");

        var result = new DiscoveryService().Discover(new ScanOptions { IncludeDirectoryScan = false, AdditionalRoots = [_root] });
        var profile = Assert.Single(result.Profiles, x => x.InstallRoot.Equals(package, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(EvidenceStrength.Medium, profile.Strength);
        Assert.Equal(CandidateCategory.PortableApp, profile.Category);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
