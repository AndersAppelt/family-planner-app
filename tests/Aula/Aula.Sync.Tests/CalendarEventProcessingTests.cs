using System.Text.Json;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class CalendarEventProcessingTests
{
    private string _path = "";
    private AulaStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-calendar-{Guid.NewGuid():N}.db");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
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
    public void Events_FillEventsAndProfiles()
    {
        StoreEvent(61001, "Test fag", "Test Lokale 1", 1001);
        StoreEvent(61003, "Test skole-hjem-samtale", place: null, 1001, 1002);

        Assert.That(Process(), Is.EqualTo(2));
        Assert.That(Rows("SELECT id, title, type, starts_at, ends_at, all_day, place, deleted_at FROM aula_calendar_events ORDER BY id"), Is.EqualTo(new[]
        {
            "61001|Test fag|lesson|2026-12-07T07:00:00.0000000+00:00|2026-12-07T07:45:00.0000000+00:00|0|Test Lokale 1|",
            "61003|Test skole-hjem-samtale|lesson|2026-12-07T07:00:00.0000000+00:00|2026-12-07T07:45:00.0000000+00:00|0||",
        }));
        Assert.That(Rows("SELECT event_id, profile_id FROM aula_calendar_event_profiles ORDER BY event_id, profile_id"),
            Is.EqualTo(new[] { "61001|1001", "61003|1001", "61003|1002" }));
    }

    [Test]
    public void DroppedEvent_KeepsItsRowAndIsMarked_UntilAulaReturnsItAgain()
    {
        StoreEvent(61001, "Test fag", "Test Lokale 1", 1001);
        _ = Process(); // first run
        _ = _store.MarkDeleted(CalendarSync.Kind, ["61001"]); // one item marked

        _ = Process();
        Assert.That(Rows("SELECT id FROM aula_calendar_events WHERE deleted_at IS NOT NULL"), Is.EqualTo(new[] { "61001" }));

        StoreEvent(61001, "Test fag flyttet", "Test Lokale 1", 1001);
        _ = Process();
        Assert.That(Rows("SELECT id, title, deleted_at FROM aula_calendar_events"), Is.EqualTo(new[] { "61001|Test fag flyttet|" }));
    }

    private int Process() => new CalendarEventProcessing(_store).Process() switch
    {
        int count => count,
        Error error => throw new AssertionException(error.Message),
    };

    private void StoreEvent(int id, string title, string? place, params int[] belongsToProfiles) =>
        _ = _store.Upsert(new AulaItem(CalendarSync.Kind, id.ToString(), JsonSerializer.Serialize(new
        {
            id,
            title,
            type = "lesson",
            startDateTime = "2026-12-07T08:00:00+01:00",
            endDateTime = "2026-12-07T08:45:00+01:00",
            allDay = false,
            primaryResourceText = place,
            belongsToProfiles,
        }))) switch
        {
            UpsertOutcome outcome => outcome,
            Error error => throw new AssertionException(error.Message),
        };

    private List<string> Rows(string sql)
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(index => reader.GetValue(index).ToString())));
        }

        return rows;
    }
}
