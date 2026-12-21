using System.Net;
using System.Text.Json;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class DailyOverviewSyncTests
{
    private static readonly DateTimeOffset Today = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private string _path = "";
    private AulaStore _store = null!;
    private int _requests;

    // What Aula answers for the children; tests change it between runs.
    private string _response = "";

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-overview-{Guid.NewGuid():N}.db");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
        _requests = 0;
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
    public async Task FirstSync_SavesOneItemPerChildForToday()
    {
        _response = Response(Overview(1002, status: 0), Overview(1003, status: 0));

        Assert.That(await SyncAsync(Today), Is.EqualTo(new SyncCounts(Inserted: 2, Updated: 0, Unchanged: 0)));
        Assert.That(StoredIds(), Is.EqualTo(new[] { "1002:2026-12-01", "1003:2026-12-01" }));
    }

    [Test]
    public async Task SameDay_UpdatesTodaysItemOnlyWhenItChanged()
    {
        _response = Response(Overview(1002, status: 0));
        _ = await SyncAsync(Today); // first run stores the morning state

        Assert.That(await SyncAsync(Today.AddHours(1)), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 0, Unchanged: 1)));

        _response = Response(Overview(1002, status: 1));
        Assert.That(await SyncAsync(Today.AddHours(2)), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 1, Unchanged: 0)));
        Assert.That(StoredIds(), Is.EqualTo(new[] { "1002:2026-12-01" }));
    }

    [Test]
    public async Task NextDay_AddsANewItemAndKeepsYesterdays()
    {
        _response = Response(Overview(1002, status: 1));
        _ = await SyncAsync(Today); // first run stores today's state

        Assert.That(await SyncAsync(Today.AddDays(1)), Is.EqualTo(new SyncCounts(Inserted: 1, Updated: 0, Unchanged: 0)));
        Assert.That(StoredIds(), Is.EqualTo(new[] { "1002:2026-12-01", "1002:2026-12-02" }));
    }

    [Test]
    public async Task NoChildren_DoesNotCallAula()
    {
        using AulaClient client = new(new FakeHandler(Answer), apiVersion: 21);

        Result<SyncCounts> result = await new DailyOverviewSync(client, _store, [], new FixedTime(Today)).SyncAsync();

        Assert.That(Counts(result), Is.EqualTo(SyncCounts.None));
        Assert.That(_requests, Is.Zero);
    }

    [Test]
    public async Task AulaFails_ReturnsItsError()
    {
        using AulaClient client = new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)), apiVersion: 21);

        string? code = await new DailyOverviewSync(client, _store, [1002], new FixedTime(Today)).SyncAsync() switch
        {
            SyncCounts => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.http_error"));
    }

    private async Task<SyncCounts> SyncAsync(DateTimeOffset now)
    {
        using AulaClient client = new(new FakeHandler(Answer), apiVersion: 21);
        return Counts(await new DailyOverviewSync(client, _store, [1002, 1003], new FixedTime(now)).SyncAsync());
    }

    private static SyncCounts Counts(Result<SyncCounts> result) => result switch
    {
        SyncCounts counts => counts,
        Error error => throw new AssertionException(error.Message),
    };

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        _requests++;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_response) };
    }

    private List<string> StoredIds()
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT aula_id FROM aula_items WHERE kind = $kind ORDER BY aula_id";
        _ = command.Parameters.AddWithValue("$kind", DailyOverviewSync.Kind);
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> ids = [];
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static string Response(params object[] overviews) =>
        JsonSerializer.Serialize(new { status = new { code = 0 }, data = overviews });

    private static object Overview(int childId, int status) => new
    {
        id = 40000 + childId,
        institutionProfile = new { id = childId, name = $"Test child {childId}" },
        status,
    };

    // The local time zone is UTC so the day doesn't depend on the machine running the tests.
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
