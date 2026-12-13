using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class SubpackageTests : IDisposable
{
    private readonly string _container = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));

    public SubpackageTests() => Directory.CreateDirectory(_container);

    [Fact]
    public void ContainerRoot_DiscoversNestedSubpackagesAsMediumConfidence()
    {
        var gameA = Path.Combine(_container, "GameA", "GameA");
        var gameB = Path.Combine(_container, "GameB");
        Directory.CreateDirectory(gameA);
        Directory.CreateDirectory(gameB);
        File.WriteAllText(Path.Combine(gameA, "GameA.exe"), "placeholder");
        File.WriteAllText(Path.Combine(gameA, "config.ini"), "k=v");
        File.WriteAllText(Path.Combine(gameB, "GameB.exe"), "placeholder");
        File.WriteAllText(Path.Combine(gameB, "uninst.exe"), "placeholder");
        var dataOnly = Path.Combine(_container, "ux0");
        Directory.CreateDirectory(dataOnly);
        File.WriteAllText(Path.Combine(dataOnly, "save.dat"), "user data");

        var result = new DiscoveryService().Discover(new ScanOptions
        {
            IncludeDirectoryScan = false,
            AdditionalRoots = [_container]
        });
        var profiles = result.Profiles.Where(x => PathSafety.IsUnder(x.InstallRoot, _container)).ToList();
        Assert.Equal(2, profiles.Count);
        Assert.All(profiles, p =>
        {
            Assert.Equal(InstallKind.Portable, p.Kind);
            Assert.Equal(EvidenceStrength.Medium, p.Strength);
        });
        Assert.DoesNotContain(profiles, p => p.InstallRoot.EndsWith("ux0", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MediumConfidencePackage_DirectoryRequiresConfirmation()
    {
        var root = Path.Combine(_container, "GameC");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "GameC.exe"), "placeholder");
        var profile = new SoftwareProfile { InstallRoot = root, PrimaryExe = Path.Combine(root, "GameC.exe"), Kind = InstallKind.Portable, Strength = EvidenceStrength.Medium };
        var item = new ResidualItem { Kind = ResidualKind.Directory, Target = root };
        new RiskEvaluator().Evaluate(item, profile);
        Assert.Equal(ProtectionVerdict.RequireConfirmation, item.Verdict);
        Assert.False(item.Selected);
    }

    [Fact]
    public void RuntimePatchAndSettingsExecutables_AreComponents()
    {
        Assert.True(CandidateAggregator.IsComponentExecutable(@"E:\Game\bin\nodejs\node.exe"));
        Assert.True(CandidateAggregator.IsComponentExecutable(@"E:\Game\UnityCrashHandler64.exe"));
        Assert.True(CandidateAggregator.IsComponentExecutable(@"E:\Game\patch_install.exe"));
        Assert.True(CandidateAggregator.IsComponentExecutable(@"E:\Game\汉化补丁.exe"));
        Assert.True(CandidateAggregator.IsComponentExecutable(@"E:\Game\エンジン設定.exe"));
        Assert.False(CandidateAggregator.IsComponentExecutable(@"E:\Game\dispatch.exe"));
        Assert.False(CandidateAggregator.IsComponentExecutable(@"E:\Game\Game.exe"));
    }

    [Fact]
    public void PrimarySelection_AvoidsCrashHandlerAndPrefersFolderMatch()
    {
        var root = Path.Combine(_container, "MyGame");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "MyGame.exe"), "placeholder");
        File.WriteAllText(Path.Combine(root, "UnityCrashHandler64.exe"), new string('x', 4096));
        var profile = new ProfileBuilder().BuildFromRoot(root);
        Assert.Equal(Path.Combine(root, "MyGame.exe"), profile.PrimaryExe);
    }

    [Fact]
    public void EngineProductName_DoesNotOverrideFolderDisplayName()
    {
        var profile = new SoftwareProfile { Name = "Erewhon", ProductName = "YU-RIS Script Engine" };
        Assert.Equal("Erewhon", profile.DisplayName);
        profile = new SoftwareProfile { Name = "妹调教日记", ProductName = "cs2" };
        Assert.Equal("妹调教日记", profile.DisplayName);
        profile = new SoftwareProfile { Name = "Folder", ProductName = "RealApp" };
        Assert.Equal("RealApp", profile.DisplayName);
    }

    [Fact]
    public void BackupAndPatchDirectories_AreComponentDirectories()
    {
        Assert.True(CandidateAggregator.IsComponentDirectory(@"E:\Game\原版备份"));
        Assert.True(CandidateAggregator.IsComponentDirectory(@"E:\Game\汉化补丁备份"));
        Assert.True(CandidateAggregator.IsComponentDirectory(@"E:\Game\bin\nodejs"));
        Assert.False(CandidateAggregator.IsComponentDirectory(@"E:\Games\GameA"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_container)) Directory.Delete(_container, true); } catch { }
    }
}
