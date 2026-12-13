using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Tests;

public sealed class DiscoveryTests
{
    private readonly InstalledDetector _detector = new();

    [Fact]
    public void InstallLocationParent_ExcludesNestedComponentDirectory()
    {
        var profile = Profile(@"E:\Apps\Demo\bin\helper.exe", "Demo", "ACME");
        var entry = new InstalledEntry { DisplayName = "Demo", InstallLocation = @"E:\Apps\Demo" };
        Assert.Equal("Demo", _detector.FindInstalledEntry(profile, [entry]));
    }

    [Fact]
    public void UninstallCommandWithArguments_IsExtractedAndMatched()
    {
        var profile = Profile(@"E:\Apps\Demo\App.exe", "Demo", "ACME");
        var entry = new InstalledEntry { DisplayName = "Demo", UninstallString = "\"E:\\Apps\\Demo\\unins000.exe\" /VERYSILENT" };
        Assert.Equal("Demo", _detector.FindInstalledEntry(profile, [entry]));
        Assert.Contains(@"E:\Apps\Demo\unins000.exe", InstalledDetector.ExtractPaths(entry.UninstallString));
    }

    [Fact]
    public void PortableParent_ContainingInstalledSoftware_IsNotExcludedWithoutIdentity()
    {
        var profile = Profile(@"E:\Portable\Tools\App.exe", "PortableTools", "OtherCorp");
        var entry = new InstalledEntry { DisplayName = "InstalledDemo", InstallLocation = @"E:\Portable\Tools\InstalledDemo" };
        Assert.Null(_detector.FindInstalledEntry(profile, [entry]));
    }

    [Fact]
    public void DirectoryBoundary_PreventsSimilarSiblingNameMatch()
    {
        var profile = Profile(@"E:\Apps\Demo-other\App.exe", "Demo", "ACME");
        var entry = new InstalledEntry { DisplayName = "Demo", InstallLocation = @"E:\Apps\Demo" };
        Assert.Null(_detector.FindInstalledEntry(profile, [entry]));
    }

    [Fact]
    public void CombinedIdentity_MatchesOnlyInsideInstallDomain()
    {
        var installDomain = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var installed = Profile(Path.Combine(installDomain, "ACME", "Demo", "Demo.exe"), "Demo (x64)", "ACME, Inc.");
        var portable = Profile(@"E:\Portable\Demo\Demo.exe", "Demo (x64)", "ACME, Inc.");
        var entry = new InstalledEntry { DisplayName = "Demo", Publisher = "acme inc" };
        Assert.Equal("Demo", _detector.FindInstalledEntry(installed, [entry]));
        Assert.Null(_detector.FindInstalledEntry(portable, [entry]));
    }

    [Fact]
    public void MatchingIdentityAndVersion_WithShortcut_CanExcludeOutsideStandardDomain()
    {
        var profile = Profile(@"E:\Runtime\Python\python.exe", "Python", "Python Software Foundation");
        profile.Version = "3.13.2";
        profile.Evidence.Add(new Evidence { Source = EvidenceSource.Shortcut, Detail = "Python.lnk" });
        var entry = new InstalledEntry { DisplayName = "Python 3.13.2 (32-bit)", Publisher = "Python Software Foundation", DisplayVersion = "3.13.2" };
        Assert.Equal(entry.DisplayName, _detector.FindInstalledEntry(profile, [entry]));
        profile.Version = "3.12.0";
        Assert.Null(_detector.FindInstalledEntry(profile, [entry]));
    }

    [Fact]
    public void BackgroundNotificationExecutable_IsComponentNotStandaloneSoftware()
        => Assert.True(CandidateAggregator.IsComponentExecutable(@"C:\Vendor\NhNotifSys\nahimic\nahimicNotifSys.exe"));

    [Fact]
    public void ParentAndChildWithSameProduct_AreAggregated()
    {
        var parent = Profile(@"E:\Portable\Demo\Demo.exe", "Demo", "ACME");
        var child = Profile(@"E:\Portable\Demo\bin\helper.exe", "Demo", "ACME");
        var result = CandidateAggregator.Aggregate([parent, child]);
        var merged = Assert.Single(result);
        Assert.Equal(parent.InstallRoot, merged.InstallRoot);
        Assert.Contains(child.InstallRoot, merged.ChildDirectories);
        Assert.Contains(child.PrimaryExe, merged.ChildExecutables);
        Assert.NotEmpty(merged.GroupKey);
    }

    [Fact]
    public void DifferentProductInsideComponentDirectory_IsNotMerged()
    {
        var parent = Profile(@"E:\Portable\Tools\Tools.exe", "Tools", "ACME");
        var child = Profile(@"E:\Portable\Tools\bin\Other.exe", "Other", "OtherCorp");
        var result = CandidateAggregator.Aggregate([parent, child]);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void ComponentWithoutIdentity_IsFoldedIntoParent()
    {
        var parent = Profile(@"E:\Portable\Demo\Demo.exe", "Demo", "ACME");
        var child = Profile(@"E:\Portable\Demo\resources\helper.exe", "", "");
        var result = CandidateAggregator.Aggregate([parent, child]);
        Assert.Single(result);
        Assert.Contains(child.InstallRoot, result[0].ChildDirectories);
    }

    [Fact]
    public void InstalledDomainUnmatched_IsDeniedAndCannotCreatePlan()
    {
        var root = Path.Combine(Path.Combine(Path.GetTempPath(), "uninstaller-tests"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var exe = Path.Combine(root, "Demo.exe");
            File.WriteAllText(exe, "placeholder");
            var profile = Profile(exe, "Demo", "ACME");
            profile.Kind = InstallKind.InstalledDomainUnmatched;
            profile.InstallDomain = root;
            var item = new ResidualItem { Kind = ResidualKind.Directory, Target = root };
            new RiskEvaluator().Evaluate(item, profile);
            Assert.Equal(ProtectionVerdict.Deny, item.Verdict);
            Assert.False(item.Selected);
            Assert.Throws<InvalidOperationException>(() => new PlanService(Path.Combine(root, "data")).CreatePlan(profile,
                new ScanOptions { IncludeRegistry = false, IncludeServicesAndTasks = false, IncludeEnvironment = false }));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void IdentityNormalization_RemovesArchitectureAndVersion()
    {
        Assert.Equal("demo", InstalledDetector.NormalizeIdentity("Demo (x64) 1.2.3"));
        Assert.Equal("acmeinc", InstalledDetector.NormalizeIdentity(" ACME, Inc. "));
    }

    private static SoftwareProfile Profile(string exe, string product, string publisher) => new()
    {
        Name = Path.GetFileName(Path.GetDirectoryName(exe) ?? exe),
        InstallRoot = Path.GetDirectoryName(exe)!,
        PrimaryExe = exe,
        ProductName = product,
        Publisher = publisher,
        ExecutableNames = [Path.GetFileName(exe)]
    };
}
