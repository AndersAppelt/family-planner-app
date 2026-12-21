using Family.Core;

namespace Family.Runner.Tests;

[TestFixture]
public sealed class HostServiceTests
{
    private string _folder = null!;

    private string AgentPath => Path.Combine(_folder, $"{HostService.Label}.plist");

    private string LogPath => Path.Combine(_folder, "family-host.log");

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("host-service-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public async Task Remove_InstalledAgent_IsUnloadedAndDeletedWithItsLog()
    {
        File.WriteAllText(AgentPath, "<plist/>");
        File.WriteAllText(LogPath, "the token");
        List<string> unloaded = [];

        string said = Said(await HostService.RemoveAsync(AgentPath, LogPath, agent => Unloaded(unloaded, agent)));

        Assert.Multiple(() =>
        {
            Assert.That(unloaded, Is.EqualTo(new[] { AgentPath }));
            Assert.That(File.Exists(AgentPath), Is.False);
            Assert.That(File.Exists(LogPath), Is.False);
            Assert.That(said, Does.Contain("Removed the launchd agent"));
        });
    }

    // An agent that isn't running fails to unload; it is removed all the same.
    [Test]
    public async Task Remove_AgentThatFailsToUnload_IsStillDeleted()
    {
        File.WriteAllText(AgentPath, "<plist/>");

        string said = Said(await HostService.RemoveAsync(AgentPath, LogPath, _ => Task.FromResult<Result<int>>(5)));

        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(AgentPath), Is.False);
            Assert.That(said, Does.Contain("Removed the launchd agent"));
        });
    }

    [Test]
    public async Task Remove_NoAgent_DoesNothingAndSaysNothing()
    {
        List<string> unloaded = [];

        string said = Said(await HostService.RemoveAsync(AgentPath, LogPath, agent => Unloaded(unloaded, agent)));

        Assert.Multiple(() =>
        {
            Assert.That(unloaded, Is.Empty);
            Assert.That(said, Is.Empty);
        });
    }

    private static Task<Result<int>> Unloaded(List<string> unloaded, string agent)
    {
        unloaded.Add(agent);
        return Task.FromResult<Result<int>>(0);
    }

    private static string Said(Result<string> result) => result switch
    {
        string message => message,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };
}
