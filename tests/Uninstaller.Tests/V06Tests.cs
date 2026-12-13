using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class V06StageAndDataRootTests
{
    [Fact]
    public void OrderItems_PutsSoftwareBodyBeforeResiduals()
    {
        var profile = new SoftwareProfile { InstallRoot = @"E:\DemoApp", Name = "DemoApp" };
        var body = new ResidualItem { Kind = ResidualKind.Directory, Target = @"E:\DemoApp" };
        var registry = new ResidualItem { Kind = ResidualKind.RegistryValue, Target = @"HKCU\Software\DemoApp\LastPath" };
        var external = new ResidualItem { Kind = ResidualKind.Directory, Target = @"C:\Users\demo\AppData\Roaming\DemoApp" };
        var ordered = PlanService.OrderItems([registry, external, body], profile);
        Assert.Equal([1, 2, 2], ordered.Select(x => x.Stage));
        Assert.Same(body, ordered[0]);
    }

    [Fact]
    public void DefaultDataRoot_LivesUnderProjectRoot()
    {
        var service = new PlanService();
        Assert.Equal("cleanup-data", Path.GetFileName(service.DataRoot));
        var parent = Directory.GetParent(service.DataRoot)!.FullName;
        Assert.True(File.Exists(Path.Combine(parent, "Uninstaller.slnx")) || File.Exists(Path.Combine(parent, "Uninstaller.sln")));
    }

    [Fact]
    public void CreatePlan_MarksMainDirectoryAsStageOne()
    {
        var root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));
        var package = Path.Combine(root, "StageApp");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "StageApp.exe"), new string('x', 2048));
        try
        {
            var profile = new ProfileBuilder().BuildFromRoot(package, null, EvidenceSource.Manual);
            var plan = new PlanService(Path.Combine(root, "data")).CreatePlan(profile, new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false });
            Assert.NotEmpty(plan.Items);
            Assert.All(plan.Items.Where(x => PathSafety.IsUnder(x.Target, package)), x => Assert.Equal(1, x.Stage));
            Assert.Equal(1, plan.Items[0].Stage);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
