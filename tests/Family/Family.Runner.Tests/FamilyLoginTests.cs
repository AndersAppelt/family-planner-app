using Family.Core;

namespace Family.Runner.Tests;

[TestFixture]
public sealed class FamilyLoginTests
{
    [Test]
    public async Task LogsInToTheNamedConnectorWhateverItsCase()
    {
        FakeConnector school = new("School");
        FakeConnector club = new("Club");

        Result<string> result = await FamilyLogin.LoginAsync([school, club], "club", _ => { }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Said(result), Is.EqualTo("logged in to Club"));
            Assert.That(school.LoggedIn, Is.False);
            Assert.That(club.LoggedIn, Is.True);
        });
    }

    [Test]
    public async Task RefusesAnUnknownConnector()
    {
        Result<string> result = await FamilyLogin.LoginAsync([new FakeConnector("School")], "bank", _ => { }, CancellationToken.None);

        Assert.That(Said(result), Is.EqualTo("family.unknown_connector: There is no connector named bank."));
    }

    private static string Said(Result<string> result) => result switch
    {
        string message => message,
        Error error => $"{error.Code}: {error.Message}",
    };

    private sealed class FakeConnector(string name) : IConnector
    {
        public string Name => name;

        public bool LoggedIn { get; private set; }

        public Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Result<LoginStatus>>(new LoginStatus(true, "status"));

        public Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken)
        {
            LoggedIn = true;
            return Task.FromResult<Result<string>>($"logged in to {name}");
        }
    }
}
