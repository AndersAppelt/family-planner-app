namespace Family.Runner.Tests;

[TestFixture]
public class AppInstanceTests
{
    [Test]
    public void InstalledAppUsesTheFamilysFolderAndPortAndItsVersion() =>
        Assert.That(AppInstance.For(installedVersion: "0.0.2", home: "/Users/someone"),
            Is.EqualTo(new AppInstance(Path.Combine("/Users/someone", ".family-planner"), 7357, "0.0.2")));

    [Test]
    public void DevBuildUsesItsOwnFolderAndPortAndSaysSo() =>
        Assert.That(AppInstance.For(installedVersion: null, home: "/Users/someone"),
            Is.EqualTo(new AppInstance(Path.Combine("/Users/someone", ".family-planner-dev"), 7358, "development build")));

    [TestCase("0.0.2", "version 0.0.2")]
    [TestCase(AppInstance.DevelopmentBuild, "development build")]
    public void AdminSystemShowsTheVersion(string version, string shown) =>
        Assert.That(Web.HostScreens.VersionText(version), Is.EqualTo(shown));

    [Test]
    public void TestsRunAsADevBuild() =>
        Assert.That(AppInstance.Current, Has.Property(nameof(AppInstance.Port)).EqualTo(7358)
            .And.Property(nameof(AppInstance.Version)).EqualTo(AppInstance.DevelopmentBuild));
}
