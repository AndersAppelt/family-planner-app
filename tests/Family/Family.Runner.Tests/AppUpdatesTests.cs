using Family.Core;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace Family.Runner.Tests;

[TestFixture]
public class AppUpdatesTests
{
    private string _packages = null!;

    [SetUp]
    public void SetUp() => _packages = Directory.CreateTempSubdirectory("app-updates-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_packages, recursive: true);

    [Test]
    public async Task ANewerReleaseIsAvailable()
    {
        Result<UpdateCheck> check = await AppUpdates.CheckAsync(Installed("0.0.2", new Releases("0.0.2", "0.0.3")));

        Assert.That(AppUpdates.Notice(check), Is.EqualTo("Version 0.0.3 is available"));
    }

    [Test]
    public async Task TheInstalledReleaseIsTheLatest()
    {
        Result<UpdateCheck> check = await AppUpdates.CheckAsync(Installed("0.0.3", new Releases("0.0.2", "0.0.3")));

        Assert.That(AppUpdates.Notice(check), Is.Null);
    }

    [Test]
    public async Task GitHubCanNotBeReached()
    {
        Result<UpdateCheck> check = await AppUpdates.CheckAsync(Installed("0.0.2", new Unreachable()));

        Assert.That(AppUpdates.Notice(check), Is.EqualTo("Could not look for a new version on GitHub: Response status code does not indicate success: 401 (Unauthorized)."));
    }

    [Test]
    public async Task ADevBuildNeverLooks() =>
        Assert.That(AppUpdates.Notice(await AppUpdates.CheckAsync()), Is.Null);

    [Test]
    public async Task AFailedDownloadSaysSoAndLeavesTheAppAsItIs()
    {
        UpdateManager manager = Installed("0.0.2", new Releases("0.0.2", "0.0.3"));
        UpdateCheck check = await AppUpdates.CheckAsync(manager) switch
        {
            UpdateCheck found => found,
            Error error => throw new AssertionException(error.Message),
        };

        Result<string> installed = await AppUpdates.DownloadAndApplyOnExitAsync(manager, check.Update!, CancellationToken.None);

        Assert.That(AppUpdates.InstallNotice(installed), Does.StartWith("Could not update to version 0.0.3: "));
    }

    [Test]
    public void AfterTheDownloadTheHeaderSaysToReload() =>
        Assert.That(AppUpdates.InstallNotice("0.0.3"),
            Is.EqualTo("Updating to version 0.0.3. Reload this page in a moment, then reload the family server in your AI app."));

    private UpdateManager Installed(string version, IUpdateSource source) =>
        new(source, null, new TestVelopackLocator("Family", version, _packages, null));

    private sealed class Releases(params string[] versions) : IUpdateSource
    {
        public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) =>
            Task.FromResult(new VelopackAssetFeed
            {
                Assets = [.. versions.Select(version => new VelopackAsset
                {
                    PackageId = "Family",
                    Version = SemanticVersion.Parse(version),
                    Type = VelopackAssetType.Full,
                    FileName = $"Family-{version}-full.nupkg",
                })],
            });

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancellationToken = default) =>
            Task.FromException(new HttpRequestException("The connection was reset."));
    }

    private sealed class Unreachable : IUpdateSource
    {
        public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) =>
            Task.FromException<VelopackAssetFeed>(new HttpRequestException("Response status code does not indicate success: 401 (Unauthorized)."));

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The check never downloads.");
    }
}
