using Family.Core;

namespace KampKlar.Client.Tests;

/// <summary>
/// Reads the real mit.dbu.dk with the saved session, to tell us when DBU changes a page: the parsers return
/// kampklar.unexpected_response naming what is missing. Run by hand after `KampKlar.Runner login`:
/// dotnet test tests/KampKlar/KampKlar.Client.Tests --filter TestCategory=LiveApi
/// </summary>
[TestFixture]
[Explicit("Reads the family's real KampKlar")]
[Category("LiveApi")]
public class LiveStructureTests
{
    private KampKlarClient? _client;

    [OneTimeSetUp]
    public void Connect()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".family-planner", ".kampklar-session.json");
        _client = new SessionStore(path).Load() switch
        {
            KampKlarSession session => new KampKlarClient(session.Cookies),
            Error error => throw new InconclusiveException($"{error.Code}: {error.Message}"),
        };
    }

    [OneTimeTearDown]
    public void Disconnect() => _client?.Dispose();

    [Test]
    public async Task Chooser_TeamPageAndActivityPages_ReadAsExpected()
    {
        List<Child> children = Value(await _client!.ListChildrenAsync(CancellationToken.None));
        Assert.That(children, Is.Not.Empty, "the parent is contact person for no child");

        TeamPage team = Value(await _client.GetTeamPageAsync(children[0], CancellationToken.None));
        Assert.That(team.Activities, Is.Not.Empty, "the first child's team page lists no activities");

        ActivityDetails details = Value(await _client.GetActivityDetailsAsync(children[0], team.Activities[^1].Id, CancellationToken.None));
        Assert.That(details.Participants, Is.Not.Empty, "the activity's participant list is empty");
    }

    // Only the error code and message: never the page itself, which holds the family's data.
    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };
}
