using System.Net;
using Family.Core;
using KampKlar.Client;
using Microsoft.Data.Sqlite;

namespace KampKlar.Sync.Tests;

[TestFixture]
public class KampKlarConnectorTests
{
    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("kampklar-connector-tests").FullName;

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task Status_NoSavedSession_NeedsLogin()
    {
        KampKlarConnector connector = Connector(_ => throw new AssertionException("No request without a session."));

        LoginStatus status = Value(await connector.StatusAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(status.LoginNeeded, Is.True);
            Assert.That(status.Message, Does.StartWith("kampklar.no_session:"));
        });
    }

    [Test]
    public async Task Status_TeamPageAnswers_IsLoggedInAndKeepsTheSession()
    {
        SaveSession();
        KampKlarConnector connector = Connector(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>") });

        LoginStatus status = Value(await connector.StatusAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(status.LoginNeeded, Is.False);
            Assert.That(status.Message, Does.StartWith("Logged in to Mit DBU"));
            Assert.That(Value(new SessionStore(SessionPath).Load()).Cookies, Is.Empty);
        });
    }

    [Test]
    public async Task Status_SentToTheLoginPage_NeedsLogin()
    {
        SaveSession();
        KampKlarConnector connector = Connector(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("/Login.aspx", UriKind.Relative) },
        });

        LoginStatus status = Value(await connector.StatusAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(status.LoginNeeded, Is.True);
            Assert.That(status.Message, Does.StartWith("kampklar.not_logged_in:"));
        });
    }

    [Test]
    public async Task Status_ServerError_IsAnError()
    {
        SaveSession();
        KampKlarConnector connector = Connector(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        Result<LoginStatus> result = await connector.StatusAsync(CancellationToken.None);

        Assert.That(ErrorCode(result), Is.EqualTo("kampklar.request_failed"));
    }

    [Test]
    public async Task Sync_NoSavedSession_IsAnError()
    {
        KampKlarConnector connector = Connector(_ => throw new AssertionException("No request without a session."));

        Result<SyncReport> result = await connector.SyncAsync(CancellationToken.None);

        Assert.That(ErrorCode(result), Is.EqualTo("kampklar.no_session"));
    }

    // The sample activity page shows Bea's status, so reading Alma's activities fails while Bea's are saved.
    [Test]
    public async Task Sync_ReportsALinePerChildThatSyncedAndAnErrorPerChildThatFailed()
    {
        SaveSession();
        KampKlarConnector connector = Connector(KampKlarSyncTests.Answer);

        SyncReport report = Value(await connector.SyncAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(report.Lines, Has.Count.EqualTo(1));
            Assert.That(report.Lines[0], Does.StartWith("Bea Eksempel: 4 activities;"));
            Assert.That(report.Errors.Select(error => $"{error.Code} {error.Message}"), Has.Exactly(1).StartsWith("kampklar.wrong_child Alma Eksempel: "));
        });
    }

    private string SessionPath => Path.Combine(_folder, ".kampklar-session.json");

    [Test]
    public async Task People_AreTheSyncedChildrenByName()
    {
        using (KampKlarStore store = Value(KampKlarStore.Open(Path.Combine(_folder, "family.db"))))
        {
            DateOnly today = new(2026, 12, 4);
            _ = Value(store.SaveChild(new ChildActivities(new Child("Bea Eksempel", "U10 Piger", "Eksempel IF", "target"), new TeamPage("U10 Piger", "Eksempel IF", []), []), today)); // read back below
            _ = Value(store.SaveChild(new ChildActivities(new Child("Al Eksempel", "U8 Drenge", "Eksempel IF", "target"), new TeamPage("U8 Drenge", "Eksempel IF", []), []), today)); // read back below
        }

        IReadOnlyList<AppPerson> people = Value(await Connector(_ => throw new AssertionException("No request.")).PeopleAsync(CancellationToken.None));

        Assert.That(people, Is.EqualTo(new[] { new AppPerson("Al Eksempel", "Al Eksempel"), new AppPerson("Bea Eksempel", "Bea Eksempel") }));
    }

    private void SaveSession() => _ = Value(new SessionStore(SessionPath).Save(new KampKlarSession(DateTimeOffset.Now, [])));

    private KampKlarConnector Connector(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        new(_folder, _ => new KampKlarClient(new CookieContainer(), [], _ => new FakeHandler(answer), new KampKlarSyncTests.FixedTime()));

    private static string ErrorCode<T>(Result<T> result) where T : notnull => result switch
    {
        T value => $"no error but {value}",
        Error error => error.Code,
    };

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };
}
