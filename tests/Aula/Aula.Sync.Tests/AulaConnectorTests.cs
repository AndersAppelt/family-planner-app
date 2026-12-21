using System.Net;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class AulaConnectorTests
{
    private const string OkBody = """{ "status": { "code": 0 }, "data": { "id": 7 } }""";
    private static readonly DateTimeOffset LoggedInAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("aula-connector-tests").FullName;

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task Status_NoSavedSession_NeedsLogin()
    {
        AulaConnector connector = Connector(_ => throw new AssertionException("No request without a session."));

        LoginStatus status = Value(await connector.StatusAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(status.LoginNeeded, Is.True);
            Assert.That(status.Message, Does.StartWith("aula.no_session:"));
        });
    }

    [Test]
    public async Task Status_SessionAccepted_IsLoggedInAndSavesTheSessionAgain()
    {
        SaveSession();
        AulaConnector connector = Connector(_ => Reply(HttpStatusCode.OK, OkBody));

        LoginStatus status = Value(await connector.StatusAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(status.LoginNeeded, Is.False);
            Assert.That(status.Message, Does.StartWith("Logged in to Aula"));
            Assert.That(new SessionStore(SessionPath).Load()!.SavedAt, Is.GreaterThan(LoggedInAt));
        });
    }

    [Test]
    public async Task Status_SessionRejected_NeedsLogin()
    {
        SaveSession();
        AulaConnector connector = Connector(_ => Reply(HttpStatusCode.Unauthorized, ""));

        LoginStatus status = Value(await connector.StatusAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(status.LoginNeeded, Is.True);
            Assert.That(status.Message, Does.StartWith("aula.not_logged_in:"));
        });
    }

    [Test]
    public async Task Status_NoApiVersionAnswers_IsAnError()
    {
        SaveSession();
        AulaConnector connector = Connector(_ => Reply(HttpStatusCode.Gone, ""));

        Result<LoginStatus> result = await connector.StatusAsync(CancellationToken.None);

        Assert.That(ErrorCode(result), Is.EqualTo("aula.no_api_version"));
    }

    [Test]
    public async Task SyncData_NoSavedSession_IsAnError()
    {
        AulaConnector connector = Connector(_ => throw new AssertionException("No request without a session."));

        Result<SyncReport> result = await connector.SyncDataAsync(CancellationToken.None);

        Assert.That(ErrorCode(result), Is.EqualTo("aula.no_session"));
    }

    [Test]
    public async Task Sync_SyncFails_StillProcessesWhatIsThere()
    {
        AulaConnector connector = Connector(_ => throw new AssertionException("No request without a session."));

        SyncReport report = Value(await connector.SyncAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(report.Errors.Select(error => error.Code), Is.EqualTo(new[] { "aula.no_session" }));
            Assert.That(report.Lines, Is.EqualTo(new[] { "threads: 0, messages: 0, weekly letters: 0, posts: 0, calendar events: 0, children: 0, guardians: 0" }));
        });
    }

    private string SessionPath => Path.Combine(_folder, ".aula-session.json");

    private void SaveSession() => new SessionStore(SessionPath).Save(new SavedSession(LoggedInAt, LoggedInAt, 21, []));

    [Test]
    public async Task People_AreTheChildrenAndTheGuardianOnceEachByProfileId()
    {
        using (AulaStore store = Value(AulaStore.Open(Path.Combine(_folder, "family.db"))))
        {
            _ = Value(store.SaveChildren( // read back below
            [
                new ProfileContextChild { Id = 1002, ProfileId = 2002, Name = "Test Barn", UserId = "testbarn01" },
                new ProfileContextChild { Id = 1005, ProfileId = 2002, Name = "Test Barn", UserId = "testbarn01" }, // at a second school
                new ProfileContextChild { Id = 1003, ProfileId = 2003, Name = "Anden Barn", UserId = "testbarn02" },
            ]));
            _ = Value(store.SaveGuardians([new Guardian(1001, 2001, "Test Forælder")])); // read back below
        }

        IReadOnlyList<AppPerson> people = Value(await Connector(_ => throw new AssertionException("No request.")).PeopleAsync(CancellationToken.None));

        Assert.That(people, Is.EqualTo(new[] { new AppPerson("2003", "Anden Barn"), new AppPerson("2002", "Test Barn"), new AppPerson("2001", "Test Forælder") }));
    }

    [Test]
    public async Task People_BeforeAnySync_AreNone() =>
        Assert.That(Value(await Connector(_ => throw new AssertionException("No request.")).PeopleAsync(CancellationToken.None)), Is.Empty);

    private AulaConnector Connector(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        new(_folder, saved => new AulaClient(new FakeHandler(answer), saved.ApiVersion, cookies: saved.Cookies));

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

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
