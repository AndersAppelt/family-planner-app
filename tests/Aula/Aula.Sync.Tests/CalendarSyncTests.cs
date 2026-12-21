using System.Net;
using System.Text.Json;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class CalendarSyncTests
{
    private static readonly DateTimeOffset Today = new(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
    private static readonly SavedCookie CsrfCookie = new("Csrfp-Token", "csrf-test", ".aula.dk", "/", -1, Secure: true, HttpOnly: false);

    private string _path = "";
    private AulaStore _store = null!;

    // The (start, end) of every request, and what Aula answers for the past and the coming half of the window.
    private readonly List<(string Start, string End)> _requests = [];
    private List<object> _past = [];
    private List<object> _coming = [];
    private bool _comingFails;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-calendar-{Guid.NewGuid():N}.db");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
        _requests.Clear();
        _past = [];
        _coming = [];
        _comingFails = false;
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
    public async Task FirstSync_FetchesTheWindowInTwoRequestsAndStoresEachEventOnce()
    {
        _past = [Event(1, Today.AddDays(-3)), Event(2, Today)];
        _coming = [Event(2, Today), Event(3, Today.AddDays(5))];

        Assert.That(await SyncAsync(Today), Is.EqualTo(new SyncCounts(Inserted: 3, Updated: 0, Unchanged: 0)));
        Assert.That(StoredIds(), Is.EqualTo(new[] { "1", "2", "3" }));
        // Each request covers at most the 31 days Aula answers.
        Assert.That(_requests.Select(request => (request.Start[..10], request.End[..10])), Is.EqualTo(new[]
        {
            ("2026-11-02", "2026-12-01"),
            ("2026-12-02", "2027-01-01"),
        }));
    }

    [Test]
    public async Task EventAulaNoLongerReturns_IsMarkedDeleted_AndCountsAsUpdatedWhenItIsBack()
    {
        _coming = [Event(1, Today.AddDays(1)), Event(2, Today.AddDays(2))];
        _ = await SyncAsync(Today); // first sync stores both

        _coming = [Event(2, Today.AddDays(2))];
        Assert.That(await SyncAsync(Today.AddHours(1)), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 0, Unchanged: 1, Deleted: 1)));
        Assert.That(DeletedIds(), Is.EqualTo(new[] { "1" }));

        _coming = [Event(1, Today.AddDays(1)), Event(2, Today.AddDays(2))];
        Assert.That(await SyncAsync(Today.AddHours(2)), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 1, Unchanged: 1)));
        Assert.That(DeletedIds(), Is.Empty);
    }

    [Test]
    public async Task EventThatStartsBeforeTheWindow_IsNotMarkedDeleted()
    {
        _past = [Event(1, Today.AddDays(-25))];
        _ = await SyncAsync(Today); // first sync stores it

        _past = [];
        // Ten days later it starts 35 days back, outside what the sync asked Aula for.
        Assert.That(await SyncAsync(Today.AddDays(10)), Is.EqualTo(SyncCounts.None));
        Assert.That(DeletedIds(), Is.Empty);
    }

    [Test]
    public async Task OneRequestFails_ReturnsItsErrorAndChangesNothing()
    {
        _coming = [Event(1, Today.AddDays(1))];
        _ = await SyncAsync(Today); // first sync stores it
        _comingFails = true;

        string? code = await SyncResultAsync(Today.AddHours(1), [1001]) switch
        {
            SyncCounts => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.http_error"));
        Assert.That(DeletedIds(), Is.Empty);
    }

    [Test]
    public async Task NoProfiles_DoesNotCallAula()
    {
        Assert.That(await SyncResultAsync(Today, []) switch
        {
            SyncCounts counts => counts,
            Error error => throw new AssertionException(error.Message),
        }, Is.EqualTo(SyncCounts.None));
        Assert.That(_requests, Is.Empty);
    }

    private async Task<SyncCounts> SyncAsync(DateTimeOffset now) => await SyncResultAsync(now, [1001, 1002]) switch
    {
        SyncCounts counts => counts,
        Error error => throw new AssertionException(error.Message),
    };

    private async Task<Result<SyncCounts>> SyncResultAsync(DateTimeOffset now, IReadOnlyList<int> profileIds)
    {
        using AulaClient client = new(new FakeHandler(Answer), apiVersion: 21, cookies: [CsrfCookie]);
        return await new CalendarSync(client, _store, profileIds, new FixedTime(now)).SyncAsync();
    }

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        using JsonDocument body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        string start = body.RootElement.GetProperty("start").GetString()!;
        _requests.Add((start, body.RootElement.GetProperty("end").GetString()!));
        // The first request is the past half, the second the coming half.
        bool coming = _requests.Count % 2 == 0;
        if (coming && _comingFails)
        {
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }

        string json = JsonSerializer.Serialize(new { status = new { code = 0 }, data = coming ? _coming : _past });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
    }

    private static object Event(int id, DateTimeOffset start) => new
    {
        id,
        title = "Test",
        type = "lesson",
        startDateTime = start,
        endDateTime = start.AddMinutes(45),
        allDay = false,
        belongsToProfiles = new[] { 1002 },
    };

    private List<string> StoredIds() => Ids("SELECT aula_id FROM aula_items WHERE kind = 'calendar_event' ORDER BY aula_id");

    private List<string> DeletedIds() =>
        Ids("SELECT aula_id FROM aula_items WHERE kind = 'calendar_event' AND deleted_at IS NOT NULL ORDER BY aula_id");

    private List<string> Ids(string sql)
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> ids = [];
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    // The local time zone is UTC so the window doesn't depend on the machine running the tests.
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
