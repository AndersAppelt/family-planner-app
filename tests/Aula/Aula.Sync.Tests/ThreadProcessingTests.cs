using System.Text.Json;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class ThreadProcessingTests
{
    private string _path = "";
    private AulaStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-processing-{Guid.NewGuid():N}.db");
        _store = Open();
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
    public void ThreadWithMessages_FillsThreadsChildrenAndMessages()
    {
        StoreThread(1, "Test: Madpakke", (2002, "Test Barn"));
        StoreMessages(1, Message("m1", "Test Forælder"), SystemMessage("m2"));

        Assert.That(Process(), Is.EqualTo(new ProcessedCounts(Threads: 1, Messages: 2)));
        Assert.That(Rows("SELECT id, subject, sensitive FROM aula_threads"), Is.EqualTo(new[] { "1|Test: Madpakke|0" }));
        Assert.That(Rows("SELECT thread_id, child_profile_id, name FROM aula_thread_children"), Is.EqualTo(new[] { "1|2002|Test Barn" }));
        Assert.That(Rows("SELECT thread_id, id, sent_at, sender, html FROM aula_messages ORDER BY id"), Is.EqualTo(new[]
        {
            "1|m1|2026-11-30T07:30:00.0000000+00:00|Test Forælder|<p>Test m1</p>",
            "1|m2|2026-11-30T07:30:00.0000000+00:00||",
        }));
    }

    [Test]
    public void MessageThatDropsOffTheNewestPage_IsKept()
    {
        StoreThread(1, "Test: Madpakke");
        StoreMessages(1, Message("m1", "Test Forælder"));
        _ = Process(); // first run saves m1

        StoreMessages(1, Message("m2", "Test Lærer")); // the newest page no longer holds m1

        Assert.That(Process(), Is.EqualTo(new ProcessedCounts(Threads: 1, Messages: 1)));
        Assert.That(Rows("SELECT id FROM aula_messages ORDER BY id"), Is.EqualTo(new[] { "m1", "m2" }));
    }

    [Test]
    public void ChangedThread_IsUpdatedNotDuplicated()
    {
        StoreThread(1, "Test: Madpakke", (2002, "Test Barn"));
        _ = Process(); // first run

        StoreThread(1, "Test: Madpakke i morgen", (2002, "Test Barn"));
        _ = Process();

        Assert.That(Rows("SELECT id, subject FROM aula_threads"), Is.EqualTo(new[] { "1|Test: Madpakke i morgen" }));
        Assert.That(Rows("SELECT thread_id, child_profile_id FROM aula_thread_children"), Is.EqualTo(new[] { "1|2002" }));
    }

    [Test]
    public void UnreadableItem_ReturnsErrorAndSavesNothing()
    {
        StoreThread(1, "Test: Madpakke");
        _ = _store.Upsert(new AulaItem(ThreadSync.Kind, "2", """{"id":2}""")); // setup: a thread without required fields

        string? code = new ThreadProcessing(_store).Process() switch
        {
            ProcessedCounts => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("process.unreadable_item"));
        Assert.That(Rows("SELECT id FROM aula_threads"), Is.Empty);
    }

    [Test]
    public void StoreFromSchemaVersion1_GetsTheProcessedTables()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        using (SqliteConnection connection = new($"Data Source={_path}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE aula_items (kind TEXT NOT NULL, aula_id TEXT NOT NULL, json TEXT NOT NULL,
                    updated_at TEXT NOT NULL, PRIMARY KEY (kind, aula_id));
                PRAGMA user_version = 1;
                """;
            _ = command.ExecuteNonQuery(); // creates the version 1 schema
        }

        _store = Open();
        StoreThread(1, "Test: Madpakke");

        Assert.That(Process(), Is.EqualTo(new ProcessedCounts(Threads: 1, Messages: 0)));
        Assert.That(Rows("PRAGMA user_version"), Is.EqualTo(new[] { "10" }));
    }

    private AulaStore Open() => AulaStore.Open(_path) switch
    {
        AulaStore store => store,
        Error error => throw new AssertionException(error.Message),
    };

    private ProcessedCounts Process() => new ThreadProcessing(_store).Process() switch
    {
        ProcessedCounts counts => counts,
        Error error => throw new AssertionException(error.Message),
    };

    private void StoreThread(int id, string subject, params (int ProfileId, string Name)[] children) =>
        Store(ThreadSync.Kind, id, new
        {
            id,
            subject,
            read = false,
            sensitive = false,
            latestMessage = new { id = "latest", sendDateTime = "2026-11-30T08:30:00+01:00", text = new { html = "<p>Test</p>" } },
            regardingChildren = children.Select(child => new { profileId = child.ProfileId, displayName = child.Name }),
        });

    private void StoreMessages(int threadId, params object[] messages) =>
        Store(MessageSync.Kind, threadId, new { moreMessagesExist = false, messages });

    private static object Message(string id, string sender) => new
    {
        id,
        sendDateTime = "2026-11-30T08:30:00+01:00",
        text = new { html = $"<p>Test {id}</p>" },
        sender = new { fullName = sender },
    };

    // Such as "RecipientsAdded": Aula sends no sender and no text.
    private static object SystemMessage(string id) => new
    {
        id,
        sendDateTime = "2026-11-30T08:30:00+01:00",
        text = (object?)null,
        sender = (object?)null,
    };

    private void Store(string kind, int id, object item) =>
        _ = _store.Upsert(new AulaItem(kind, id.ToString(), JsonSerializer.Serialize(item))) switch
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
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? "" : reader.GetValue(index).ToString())));
        }

        return rows;
    }
}
