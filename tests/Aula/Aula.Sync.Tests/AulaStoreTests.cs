using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class AulaStoreTests
{
    private string _path = "";
    private ManualTime _time = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-store-{Guid.NewGuid():N}.db");
        _time = new ManualTime(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools(); // pooled connections keep the file open
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(_path + suffix);
        }
    }

    [Test]
    public void NewItem_IsInserted()
    {
        using AulaStore store = OpenStore();

        Assert.That(Upsert(store, new AulaItem("thread", "1", """{"subject":"Tur"}""")), Is.EqualTo(UpsertOutcome.Inserted));
        Assert.That(ReadRow("thread", "1"), Is.EqualTo(("""{"subject":"Tur"}""", "2026-12-01T08:00:00.0000000+00:00")));
    }

    [Test]
    public void SameJson_IsUnchangedAndKeepsUpdatedAt()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("thread", "1", """{"subject":"Tur"}""")); // first sync
        _time.Now = _time.Now.AddHours(1);

        Assert.That(Upsert(store, new AulaItem("thread", "1", """{"subject":"Tur"}""")), Is.EqualTo(UpsertOutcome.Unchanged));
        Assert.That(ReadRow("thread", "1").UpdatedAt, Is.EqualTo("2026-12-01T08:00:00.0000000+00:00"));
    }

    [Test]
    public void ChangedJson_IsUpdatedWithNewTime()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("thread", "1", """{"subject":"Tur"}""")); // first sync
        _time.Now = _time.Now.AddHours(1);

        Assert.That(Upsert(store, new AulaItem("thread", "1", """{"subject":"Tur aflyst"}""")), Is.EqualTo(UpsertOutcome.Updated));
        Assert.That(ReadRow("thread", "1"), Is.EqualTo(("""{"subject":"Tur aflyst"}""", "2026-12-01T09:00:00.0000000+00:00")));
    }

    [Test]
    public void NewSignaturesOnly_AreUnchangedButTheFreshLinksAreKept()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("post", "1", Signed("plan.pdf", expires: "100", signature: "a~b"))); // first sync
        _time.Now = _time.Now.AddHours(1);
        string resigned = Signed("plan.pdf", expires: "200", signature: "c-d");

        Assert.That(Upsert(store, new AulaItem("post", "1", resigned)), Is.EqualTo(UpsertOutcome.Unchanged));
        Assert.That(ReadRow("post", "1"), Is.EqualTo((resigned, "2026-12-01T08:00:00.0000000+00:00")));
    }

    [Test]
    public void NewSignaturesAndARealChange_AreUpdated()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("post", "1", Signed("plan.pdf", expires: "100", signature: "a"))); // first sync
        _time.Now = _time.Now.AddHours(1);

        Assert.That(Upsert(store, new AulaItem("post", "1", Signed("plan-v2.pdf", expires: "200", signature: "b"))),
            Is.EqualTo(UpsertOutcome.Updated));
        Assert.That(ReadRow("post", "1").UpdatedAt, Is.EqualTo("2026-12-01T09:00:00.0000000+00:00"));
    }

    // A post with one signed link, as Aula sends it.
    private static string Signed(string fileName, string expires, string signature) =>
        $$$"""{"title":"Tur","file":{"url":"https://media-prod.aula.dk/{{{fileName}}}?response-content-disposition=inline&Expires={{{expires}}}&Signature={{{signature}}}&Key-Pair-Id=K1"}}""";

    [Test]
    public void MarkDeleted_MarksStoredItemsOnceWithTheTime()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("calendar_event", "1", """{"title":"Tur"}""")); // first sync
        _time.Now = _time.Now.AddHours(1);

        Assert.That(MarkDeleted(store, "calendar_event", ["1", "2"]), Is.EqualTo(1), "2 is not stored");
        Assert.That(ReadDeletedAt("calendar_event", "1"), Is.EqualTo("2026-12-01T09:00:00.0000000+00:00"));
        Assert.That(ReadRow("calendar_event", "1").UpdatedAt, Is.EqualTo("2026-12-01T09:00:00.0000000+00:00"));

        _time.Now = _time.Now.AddHours(1);
        Assert.That(MarkDeleted(store, "calendar_event", ["1"]), Is.Zero, "already marked");
        Assert.That(ReadDeletedAt("calendar_event", "1"), Is.EqualTo("2026-12-01T09:00:00.0000000+00:00"));
    }

    [Test]
    public void DeletedItemReturned_IsUpdatedAndNoLongerDeleted()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("calendar_event", "1", """{"title":"Tur"}""")); // first sync
        _ = MarkDeleted(store, "calendar_event", ["1"]); // Aula stopped returning it
        _time.Now = _time.Now.AddHours(1);

        Assert.That(Upsert(store, new AulaItem("calendar_event", "1", """{"title":"Tur"}""")), Is.EqualTo(UpsertOutcome.Updated));
        Assert.That(ReadDeletedAt("calendar_event", "1"), Is.Null);
        Assert.That(ReadRow("calendar_event", "1").UpdatedAt, Is.EqualTo("2026-12-01T09:00:00.0000000+00:00"));
    }

    [Test]
    public void SchemaVersion5File_GetsTheDeletedAtColumn()
    {
        using (SqliteConnection connection = new($"Data Source={_path}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE aula_items (kind TEXT NOT NULL, aula_id TEXT NOT NULL, json TEXT NOT NULL, updated_at TEXT NOT NULL,
                    PRIMARY KEY (kind, aula_id));
                INSERT INTO aula_items VALUES ('calendar_event', '1', '{}', '2026-11-30T08:00:00.0000000+00:00');
                CREATE TABLE aula_attachments (file_id INTEGER PRIMARY KEY, item_kind TEXT NOT NULL, item_id TEXT NOT NULL,
                    message_id TEXT, name TEXT NOT NULL, path TEXT NOT NULL, downloaded_at TEXT NOT NULL);
                PRAGMA user_version = 5;
                """;
            _ = command.ExecuteNonQuery(); // creates the old file
        }

        using AulaStore store = OpenStore();

        Assert.That(MarkDeleted(store, "calendar_event", ["1"]), Is.EqualTo(1));
    }

    [Test]
    public void UpsertAll_ReportsEachItemsOutcome()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("thread", "1", "{}")); // already stored
        _ = Upsert(store, new AulaItem("thread", "2", "{}")); // already stored

        List<UpsertOutcome> outcomes = store.UpsertAll(
        [
            new AulaItem("thread", "1", "{}"),
            new AulaItem("thread", "2", """{"read":true}"""),
            new AulaItem("thread", "3", "{}"),
        ]) switch
        {
            List<UpsertOutcome> value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(outcomes, Is.EqualTo(new[] { UpsertOutcome.Unchanged, UpsertOutcome.Updated, UpsertOutcome.Inserted }));
    }

    [Test]
    public void SameIdOfDifferentKinds_AreSeparateItems()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("thread", "1", "{}")); // first kind

        Assert.That(Upsert(store, new AulaItem("post", "1", "{}")), Is.EqualTo(UpsertOutcome.Inserted));
    }

    [Test]
    public void ReopenedFile_KeepsItems()
    {
        using (AulaStore store = OpenStore())
        {
            _ = Upsert(store, new AulaItem("thread", "1", "{}")); // saved before closing
        }

        using AulaStore reopened = OpenStore();
        Assert.That(Upsert(reopened, new AulaItem("thread", "1", "{}")), Is.EqualTo(UpsertOutcome.Unchanged));
    }

    [Test]
    public void NewerSchema_IsRejected()
    {
        using (SqliteConnection connection = new($"Data Source={_path}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99";
            _ = command.ExecuteNonQuery(); // pragma returns no rows
        }

        Error? error = AulaStore.Open(_path, _time) switch
        {
            AulaStore store => DisposeAndFail(store),
            Error failure => failure,
        };

        Assert.That(error?.Code, Is.EqualTo("store.newer_schema"));
    }

    [Test]
    public void Status_GivesTheNewestChange()
    {
        using AulaStore store = OpenStore();
        Assert.That(Status(store), Is.EqualTo(new AulaStatus(null, 0, 0, 0)), "an empty store");

        _ = Upsert(store, new AulaItem("thread", "1", """{"subject":"Tur"}""")); // changed at 08:00
        _time.Now = _time.Now.AddHours(1);
        _ = Upsert(store, new AulaItem("post", "7", """{"title":"Jul"}""")); // changed at 09:00
        _time.Now = _time.Now.AddHours(1);
        _ = Upsert(store, new AulaItem("thread", "1", """{"subject":"Tur"}""")); // unchanged at 10:00

        Assert.That(Status(store).LastChanged, Is.EqualTo(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)));
    }

    [Test]
    public void ItemsChangedSince_GivesOnlyItemsOfTheKindChangedFromThen()
    {
        using AulaStore store = OpenStore();
        _ = Upsert(store, new AulaItem("post", "1", "{}")); // changed at 08:00
        _time.Now = _time.Now.AddHours(1);
        _ = Upsert(store, new AulaItem("post", "2", "{}")); // changed at 09:00
        _ = Upsert(store, new AulaItem("thread", "3", "{}")); // another kind

        List<AulaItem> items = store.ItemsChangedSince("post", _time.Now) switch
        {
            List<AulaItem> value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(items.Select(item => item.AulaId), Is.EqualTo(new[] { "2" }));
    }

    [Test]
    public void SavedAttachment_IsAmongTheDownloadedFileIds()
    {
        using AulaStore store = OpenStore();
        StoredAttachment attachment = new(6002, "thread_messages", "12001", "msg-0000", "tur.pdf", "6002/tur.pdf");

        Assert.That(store.SaveAttachment(attachment) switch
        {
            StoredAttachment saved => saved,
            Error error => throw new AssertionException(error.Message),
        }, Is.EqualTo(attachment));
        Assert.That(store.SaveAttachment(attachment) switch
        {
            StoredAttachment => "saved",
            Error error => error.Code,
        }, Is.EqualTo("saved"), "saving the same file again replaces it");
        Assert.That(store.AttachmentFileIds() switch
        {
            HashSet<long> ids => ids,
            Error error => throw new AssertionException(error.Message),
        }, Is.EquivalentTo(new[] { 6002L }));
    }

    [Test]
    public void Attachments_GivesAnItemsAttachments()
    {
        using AulaStore store = OpenStore();
        Run(ThreadRows); // thread 3 is sensitive
        SaveAttachments(
            new StoredAttachment(6002, MessageSync.Kind, "1", "b", "tur.pdf", "6002/tur.pdf"),
            new StoredAttachment(6001, MessageSync.Kind, "1", "a", "plan.pdf", "6001/plan.pdf"),
            new StoredAttachment(6003, MessageSync.Kind, "3", "d", "hemmeligt.pdf", "6003/hemmeligt.pdf"),
            new StoredAttachment(6004, PostSync.Kind, "1", null, "opslag.pdf", "6004/opslag.pdf"));

        Assert.That(AttachmentIds(store.Attachments(MessageSync.Kind, "1")), Is.EqualTo(new[] { 6001L, 6002L }));
        Assert.That(AttachmentIds(store.Attachments(PostSync.Kind, "1")), Is.EqualTo(new[] { 6004L }), "a post with the same id");
        Assert.That(AttachmentIds(store.Attachments(MessageSync.Kind, "3")), Is.EqualTo(new[] { 6003L }), "a sensitive thread's too");
    }

    [TestCase(6001, ExpectedResult = "plan.pdf")]
    [TestCase(6003, ExpectedResult = "hemmeligt.pdf")]
    [TestCase(9999, ExpectedResult = "store.attachment_not_found")]
    public string Attachment_FindsOneByFileId(long fileId)
    {
        using AulaStore store = OpenStore();
        Run(ThreadRows); // thread 3 is sensitive
        SaveAttachments(
            new StoredAttachment(6001, MessageSync.Kind, "1", "a", "plan.pdf", "6001/plan.pdf"),
            new StoredAttachment(6003, MessageSync.Kind, "3", "d", "hemmeligt.pdf", "6003/hemmeligt.pdf"));

        return store.Attachment(fileId) switch
        {
            StoredAttachment attachment => attachment.Name,
            Error error => error.Code,
        };
    }

    private void SaveAttachments(params StoredAttachment[] attachments)
    {
        using AulaStore store = OpenStore();
        foreach (StoredAttachment attachment in attachments)
        {
            Assert.That(store.SaveAttachment(attachment) switch
            {
                StoredAttachment => null,
                Error error => error.Message,
            }, Is.Null);
        }
    }

    private static List<long> AttachmentIds(Result<List<StoredAttachment>> result) => result switch
    {
        List<StoredAttachment> attachments => [.. attachments.Select(attachment => attachment.FileId)],
        Error error => throw new AssertionException(error.Message),
    };

    [Test]
    public void RecentThreads_AreNewestFirstWithTheirLastMessage()
    {
        using AulaStore store = OpenStore();
        Run(ThreadRows);

        List<ThreadSummary> threads = store.RecentThreads(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)) switch
        {
            List<ThreadSummary> value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(threads.Select(thread => (thread.Id, thread.Subject, thread.Children, thread.Sensitive)),
            Is.EqualTo(new[] { (3, "Fortroligt", "", true), (2, "Juleklip", "", false), (1, "Tur", "Alma, Bo", false) }),
            "old threads are left out; sensitive ones are flagged");
        Assert.That(threads[2].LastMessage, Is.EqualTo(
            new StoredMessage("b", new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero), "Lærer", "<p>Husk regntøj</p>")));
    }

    [Test]
    public void Thread_GivesItsMessagesOldestFirst()
    {
        using AulaStore store = OpenStore();
        Run(ThreadRows);

        StoredThread thread = store.Thread(1) switch
        {
            StoredThread value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That((thread.Subject, thread.Children, thread.Sensitive), Is.EqualTo(("Tur", "Alma, Bo", false)));
        Assert.That(thread.Messages.Select(message => message.Html), Is.EqualTo(new[] { "<p>Tur</p>", "<p>Husk regntøj</p>" }));
    }

    [Test]
    public void Thread_Sensitive_IsFoundAndFlagged()
    {
        using AulaStore store = OpenStore();
        Run(ThreadRows);

        Assert.That(store.Thread(3) switch
        {
            StoredThread thread => (thread.Subject, thread.Sensitive, thread.Messages.Count),
            Error error => throw new AssertionException(error.Message),
        }, Is.EqualTo(("Fortroligt", true, 1)));
    }

    [Test]
    public void Thread_Missing_IsNotFound()
    {
        using AulaStore store = OpenStore();
        Run(ThreadRows);

        Assert.That(store.Thread(99) switch
        {
            StoredThread => "found",
            Error error => error.Code,
        }, Is.EqualTo("store.thread_not_found"));
    }

    [Test]
    public void WeeklyLetters_AreOnePerGroupNewestWeekFirst()
    {
        using AulaStore store = OpenStore();
        Run("""
            INSERT INTO aula_weekly_letters VALUES
                ('2026-W48', 'alma1', 'Alma', 1, 'Skolen', 5, '2.A', '<p>Uge 48</p>'),
                ('2026-W49', 'bo1', 'Bo', 1, 'Skolen', 5, '2.A', '<p>Uge 49</p>'),
                ('2026-W49', 'alma1', 'Alma', 1, 'Skolen', 5, '2.A', '<p>Uge 49</p>'),
                ('2026-W49', 'alma1', 'Alma', 1, 'Skolen', 6, 'Kor', '<p>Kor</p>'),
                ('2026-W50', 'alma1', 'Alma', 1, 'Skolen', 5, '2.A', '<p>Uge 50</p>');
            """);

        List<StoredWeeklyLetter> letters = store.WeeklyLetters("2026-W48", "2026-W49") switch
        {
            List<StoredWeeklyLetter> value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(letters, Is.EqualTo(new[]
        {
            new StoredWeeklyLetter("2026-W49", "Skolen", "2.A", "Alma, Bo", "<p>Uge 49</p>"),
            new StoredWeeklyLetter("2026-W49", "Skolen", "Kor", "Alma", "<p>Kor</p>"),
            new StoredWeeklyLetter("2026-W48", "Skolen", "2.A", "Alma", "<p>Uge 48</p>"),
        }));
    }

    [Test]
    public void RecentPosts_AreNewestFirstWithTheirChildren()
    {
        using AulaStore store = OpenStore();
        Run(PostRows);

        List<StoredPost> posts = store.RecentPosts(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)) switch
        {
            List<StoredPost> value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(posts, Is.EqualTo(new[]
        {
            new StoredPost(2, "Juleklip", new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.Zero), "Lærer", "",
                "<p>Saks</p>"),
            new StoredPost(1, "Tur", new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero), "Leder", "Alma, Bo",
                "<p>Skoven</p>"),
        }), "the old post is left out");
    }

    [TestCase(1, ExpectedResult = "Tur")]
    [TestCase(99, ExpectedResult = "store.post_not_found")]
    public string Post_FindsOneById(int id)
    {
        using AulaStore store = OpenStore();
        Run(PostRows);

        return store.Post(id) switch
        {
            StoredPost post => post.Title,
            Error error => error.Code,
        };
    }

    private const string PostRows = """
        INSERT INTO aula_posts VALUES
            (1, 'Tur', '2026-11-25T09:00:00.0000000+00:00', 'Leder', '<p>Skoven</p>'),
            (2, 'Juleklip', '2026-11-26T09:00:00.0000000+00:00', 'Lærer', '<p>Saks</p>'),
            (3, 'Gammel', '2026-10-01T09:00:00.0000000+00:00', 'Lærer', '<p>Gammelt</p>');
        INSERT INTO aula_post_children VALUES (1, 11, 'Bo'), (1, 10, 'Alma');
        """;

    // Thread 1 has two children and two messages, 2 has a newer message, 3 is sensitive and 4 is too old.
    private const string ThreadRows = """
        INSERT INTO aula_threads VALUES (1, 'Tur', 0), (2, 'Juleklip', 0), (3, 'Fortroligt', 1), (4, 'Gammel', 0);
        INSERT INTO aula_thread_children VALUES (1, 11, 'Bo'), (1, 10, 'Alma');
        INSERT INTO aula_messages VALUES
            (1, 'a', '2026-11-24T08:00:00.0000000+00:00', 'Lærer', '<p>Tur</p>'),
            (1, 'b', '2026-11-25T09:00:00.0000000+00:00', 'Lærer', '<p>Husk regntøj</p>'),
            (2, 'c', '2026-11-26T09:00:00.0000000+00:00', NULL, NULL),
            (3, 'd', '2026-11-27T09:00:00.0000000+00:00', 'Lærer', '<p>Hemmeligt</p>'),
            (4, 'e', '2026-10-01T09:00:00.0000000+00:00', 'Lærer', '<p>Gammelt</p>');
        """;

    private void Run(string sql)
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery(); // test rows inserted
    }

    private static AulaStatus Status(AulaStore store) => store.Status() switch
    {
        AulaStatus status => status,
        Error error => throw new AssertionException(error.Message),
    };

    private AulaStore OpenStore() => AulaStore.Open(_path, _time) switch
    {
        AulaStore store => store,
        Error error => throw new AssertionException(error.Message),
    };

    private static UpsertOutcome Upsert(AulaStore store, AulaItem item) => store.Upsert(item) switch
    {
        UpsertOutcome outcome => outcome,
        Error error => throw new AssertionException(error.Message),
    };

    private static int MarkDeleted(AulaStore store, string kind, IReadOnlyList<string> aulaIds) => store.MarkDeleted(kind, aulaIds) switch
    {
        int marked => marked,
        Error error => throw new AssertionException(error.Message),
    };

    private string? ReadDeletedAt(string kind, string aulaId)
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT deleted_at FROM aula_items WHERE kind = $kind AND aula_id = $id";
        _ = command.Parameters.AddWithValue("$kind", kind);
        _ = command.Parameters.AddWithValue("$id", aulaId);
        return command.ExecuteScalar() as string;
    }

    private (string Json, string UpdatedAt) ReadRow(string kind, string aulaId)
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT json, updated_at FROM aula_items WHERE kind = $kind AND aula_id = $id";
        _ = command.Parameters.AddWithValue("$kind", kind);
        _ = command.Parameters.AddWithValue("$id", aulaId);
        using SqliteDataReader reader = command.ExecuteReader();
        Assert.That(reader.Read(), Is.True, $"no row for {kind} {aulaId}");
        return (reader.GetString(0), reader.GetString(1));
    }

    private static Error? DisposeAndFail(AulaStore store)
    {
        store.Dispose();
        return null;
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
