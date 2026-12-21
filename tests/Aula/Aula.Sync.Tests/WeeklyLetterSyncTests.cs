using System.Net;
using System.Text.Json;
using System.Web;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class WeeklyLetterSyncTests
{
    // A Wednesday in week 49; next week is 50.
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);

    private string _path = "";
    private AulaStore _store = null!;
    private int _tokenRequests;
    private readonly List<string?> _requestedWeeks = [];
    private readonly List<string?> _sentTokens = [];

    // MinUddannelse's letter text per week; tests change it between runs.
    private Dictionary<string, string> _letters = [];

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-letters-{Guid.NewGuid():N}.db");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
        _tokenRequests = 0;
        _requestedWeeks.Clear();
        _sentTokens.Clear();
        _letters = new() { ["2026-W49"] = "<p>Test: week 49</p>", ["2026-W50"] = "<p>Test: week 50</p>" };
    }

    [TearDown]
    public void TearDown()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools(); // pooled connections keep the file open
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(_path + suffix);
        }
    }

    [Test]
    public async Task FirstSync_SavesOneItemPerChildForThisWeekAndNext()
    {
        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 4, Updated: 0, Unchanged: 0)));
        Assert.That(StoredIds(), Is.EqualTo(new[] { "testbarn01:2026-W49", "testbarn01:2026-W50", "testbarn02:2026-W49", "testbarn02:2026-W50" }));
        Assert.That(_tokenRequests, Is.EqualTo(1));
        Assert.That(_requestedWeeks, Is.EqualTo(new[] { "2026-W49", "2026-W50" }));
        Assert.That(_sentTokens, Is.All.EqualTo("Bearer test-token"));
    }

    [Test]
    public async Task SecondSync_UpdatesOnlyTheWeekWhoseLetterChanged()
    {
        _ = await SyncAsync(); // first run stores both weeks

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 0, Unchanged: 4)));

        _letters["2026-W50"] = "<p>Test: week 50, now with a trip</p>";
        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 2, Unchanged: 2)));
    }

    [Test]
    public async Task NoChildren_CallsNeitherAulaNorMinUddannelse()
    {
        using AulaClient aula = new(new FakeHandler(AnswerAula), apiVersion: 21);
        using MinUddannelseClient minUddannelse = new(new FakeHandler(AnswerMinUddannelse));

        Result<SyncCounts> result = await new WeeklyLetterSync(aula, minUddannelse, _store, "testforaelder01", [], new FixedTime(Now)).SyncAsync();

        Assert.That(Counts(result), Is.EqualTo(SyncCounts.None));
        Assert.That((_tokenRequests, _requestedWeeks.Count), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task NoToken_ReturnsAulasErrorWithoutCallingMinUddannelse()
    {
        using AulaClient aula = new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)), apiVersion: 21);
        using MinUddannelseClient minUddannelse = new(new FakeHandler(AnswerMinUddannelse));

        string? code = await new WeeklyLetterSync(aula, minUddannelse, _store, "testforaelder01", ["testbarn01"], new FixedTime(Now)).SyncAsync() switch
        {
            SyncCounts => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.http_error"));
        Assert.That(_requestedWeeks, Is.Empty);
    }

    [Test]
    public async Task MinUddannelseFails_ReturnsItsError()
    {
        using AulaClient aula = new(new FakeHandler(AnswerAula), apiVersion: 21);
        using MinUddannelseClient minUddannelse = new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        string? code = await new WeeklyLetterSync(aula, minUddannelse, _store, "testforaelder01", ["testbarn01"], new FixedTime(Now)).SyncAsync() switch
        {
            SyncCounts => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("minuddannelse.http_error"));
    }

    private async Task<SyncCounts> SyncAsync()
    {
        using AulaClient aula = new(new FakeHandler(AnswerAula), apiVersion: 21);
        using MinUddannelseClient minUddannelse = new(new FakeHandler(AnswerMinUddannelse));
        return Counts(await new WeeklyLetterSync(aula, minUddannelse, _store, "testforaelder01", ["testbarn01", "testbarn02"], new FixedTime(Now)).SyncAsync());
    }

    private static SyncCounts Counts(Result<SyncCounts> result) => result switch
    {
        SyncCounts counts => counts,
        Error error => throw new AssertionException(error.Message),
    };

    private HttpResponseMessage AnswerAula(HttpRequestMessage request)
    {
        _tokenRequests++;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{ "status": { "code": 0 }, "data": "test-token" }""") };
    }

    private HttpResponseMessage AnswerMinUddannelse(HttpRequestMessage request)
    {
        string week = HttpUtility.ParseQueryString(request.RequestUri!.Query)["currentWeekNumber"]!;
        _requestedWeeks.Add(week);
        _sentTokens.Add(request.Headers.Authorization?.ToString());
        object body = new { personer = new[] { Child("testbarn01", _letters[week]), Child("testbarn02", _letters[week]) } };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };
    }

    private static object Child(string uniLogin, string letter) => new
    {
        id = 71000 + uniLogin.Length,
        navn = $"Test {uniLogin}",
        uniLogin,
        institutioner = new[]
        {
            new
            {
                kode = 100001,
                navn = "Testskolen",
                ugebreve = new[] { new { uge = 49, tilknytningId = 81001, tilknytningNavn = "3.A", indhold = letter } },
            },
        },
    };

    private List<string> StoredIds()
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT aula_id FROM aula_items WHERE kind = $kind ORDER BY aula_id";
        _ = command.Parameters.AddWithValue("$kind", WeeklyLetterSync.Kind);
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> ids = [];
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    // The local time zone is UTC so the week doesn't depend on the machine running the tests.
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
