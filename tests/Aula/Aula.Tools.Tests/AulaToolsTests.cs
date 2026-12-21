using Aula.Sync;
using Family.Core;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Protocol;

namespace Aula.Tools.Tests;

[TestFixture]
public class AulaToolsTests
{
    // A data folder of its own, as the attachments folder sits next to the database.
    private string _folder = "";
    private string _path = "";

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), $"aula-tools-{Guid.NewGuid():N}");
        _ = Directory.CreateDirectory(_folder); // returns the folder
        _path = Path.Combine(_folder, "family.db");
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools(); // pooled connections keep the file open
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public void Status_TellsWhenAulaDataLastChangedInDanishTime()
    {
        using (AulaStore store = Open(new FixedTime(new DateTimeOffset(2026, 12, 3, 7, 30, 0, TimeSpan.Zero))))
        {
            _ = store.Upsert(new AulaItem("thread", "1", "{}")); // one change at 07:30 UTC
        }

        CallToolResult result = new AulaTools(_path).Status();

        Assert.That(result.IsError, Is.Not.True);
        Assert.That(Text(result), Does.StartWith("Aula data last changed: 2026-12-03 08:30 (Danish time)")
            .And.Contain("Threads: 0, weekly letters: 0, posts: 0."));
    }

    [Test]
    public void Status_WithoutData_IsAnErrorAndCreatesNoFile()
    {
        CallToolResult result = new AulaTools(_path).Status();

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("aula.no_data:"));
        Assert.That(File.Exists(_path), Is.False);
    }

    [Test]
    public void ListThreads_ShowsRecentThreadsWithTextPreviews()
    {
        WriteThreads();

        CallToolResult result = new AulaTools(_path, new FixedTime(Now)).ListThreads(weeks: 2);

        Assert.That(result.IsError, Is.Not.True);
        Assert.That(Text(result), Is.EqualTo("""
            Threads with a message in the last 2 weeks, newest first (times are Danish):
            - [2] Fortroligt (sensitive). Last message 2026-11-26 10:00 from Lærer: Hemmeligt
            - [1] Tur (about Alma). Last message 2026-11-25 10:00 from Lærer: Husk regntøj & madpakke Vi går kl. 9
            """));
    }

    [Test]
    public void ListThreads_WithNothingRecent_SaysSo()
    {
        WriteThreads();

        CallToolResult result = new AulaTools(_path, new FixedTime(Now.AddDays(60))).ListThreads();

        Assert.That(Text(result), Is.EqualTo("No threads with a message in the last 4 weeks."));
    }

    [TestCase(0)]
    [TestCase(53)]
    public void ListThreads_WithWeeksOutOfRange_IsAnError(int weeks)
    {
        CallToolResult result = new AulaTools(_path).ListThreads(weeks);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("aula.invalid_weeks:"));
    }

    [Test]
    public void ReadThread_GivesEachMessageAsText()
    {
        WriteThreads();

        CallToolResult result = new AulaTools(_path).ReadThread(1);

        Assert.That(Text(result), Is.EqualTo("""
            [1] Tur (about Alma) (times are Danish)

            2026-11-24 09:00:
            (no text)

            2026-11-25 10:00 from Lærer:
            Husk regntøj & madpakke
            Vi går kl. 9
            """));
    }

    [Test]
    public void ReadThread_Sensitive_SaysSo()
    {
        WriteThreads();

        CallToolResult result = new AulaTools(_path).ReadThread(2);

        Assert.That(result.IsError, Is.Not.True);
        Assert.That(Text(result), Does.StartWith("[2] Fortroligt (sensitive) (times are Danish)").And.Contain("Hemmeligt"));
    }

    [Test]
    public void ListWeeklyLetters_CountsThisWeekAndShowsComingOnes()
    {
        WriteLettersAndPosts();

        CallToolResult result = new AulaTools(_path, new FixedTime(Now)).ListWeeklyLetters(weeks: 2);

        Assert.That(Text(result), Is.EqualTo("""
            Weekly letters from 2026-W48 on, newest week first:
            - 2026-W50: Skolen, 2.A (about Alma)
            - 2026-W48: Skolen, 2.A (about Alma)
            """), "week 47 is more than 2 weeks back; Now is in week 49");
    }

    [Test]
    public void ReadWeeklyLetters_GivesTheWeeksLettersAsText()
    {
        WriteLettersAndPosts();

        CallToolResult result = new AulaTools(_path).ReadWeeklyLetters("2026-W50");

        Assert.That(Text(result), Is.EqualTo("2026-W50: Skolen, 2.A (about Alma)\nLektier: læs side 4"));
    }

    [TestCase("49")]
    [TestCase("2026-W49; DROP TABLE aula_posts")]
    public void ReadWeeklyLetters_WithABadWeek_IsAnError(string week)
    {
        CallToolResult result = new AulaTools(_path).ReadWeeklyLetters(week);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("aula.invalid_week:"));
    }

    [Test]
    public void ListPosts_ShowsRecentPostsWithTextPreviews()
    {
        WriteLettersAndPosts();

        CallToolResult result = new AulaTools(_path, new FixedTime(Now)).ListPosts(weeks: 2);

        Assert.That(Text(result), Is.EqualTo("""
            Posts in the last 2 weeks, newest first (times are Danish):
            - [1] Juleklip (about Alma). Posted 2026-11-26 10:00 by Lærer: Tag en saks med
            """));
    }

    [Test]
    public void ReadPost_GivesThePostAsText()
    {
        WriteLettersAndPosts();

        CallToolResult result = new AulaTools(_path).ReadPost(1);

        Assert.That(Text(result), Is.EqualTo("""
            [1] Juleklip (about Alma)
            Posted 2026-11-26 10:00 (Danish time) by Lærer

            Tag en saks med
            """));
    }

    [Test]
    public void ReadPost_Missing_IsAnError()
    {
        WriteLettersAndPosts();

        CallToolResult result = new AulaTools(_path).ReadPost(99);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("store.post_not_found:"));
    }

    [Test]
    public void ListEvents_ShowsComingEventsWithoutLessons()
    {
        WriteEvents();

        CallToolResult result = new AulaTools(_path, new FixedTime(Now)).ListEvents();

        Assert.That(result.IsError, Is.Not.True);
        Assert.That(Text(result), Is.EqualTo("""
            Aula calendar events in the next 7 days, today included, by start (times are Danish, lessons left out):
            - 2026-12-04 14:00–15:00: Samtale (school_home_meeting) (about Alma) at Lokale 1
            - 2026-12-05 09:00–10:00: Tur (excursion). Removed from Aula 2026-12-02 11:00, probably cancelled
            - 2026-12-08 to 2026-12-09 all day: Juleferie (presence_holiday) (about Alma, Bo)
            """));
    }

    [Test]
    public void ListEvents_WithLessons_ListsThemToo()
    {
        WriteEvents();

        string text = Text(new AulaTools(_path, new FixedTime(Now)).ListEvents(days: 1, includeLessons: true));

        Assert.That(text, Is.EqualTo("""
            Aula calendar events in the next 1 days, today included, by start (times are Danish):
            - 2026-12-03 10:00–10:45: Dansk (lesson) (about Alma)
            """));
    }

    [Test]
    public void ListEvents_NoneComing_SaysSo()
    {
        WriteEvents();

        string text = Text(new AulaTools(_path, new FixedTime(new DateTimeOffset(2027, 1, 20, 8, 0, 0, TimeSpan.Zero))).ListEvents());

        Assert.That(text, Is.EqualTo("No Aula calendar events in the next 7 days, lessons left out."));
    }

    [TestCase(0)]
    [TestCase(31)]
    public void ListEvents_InvalidDays_IsAnError(int days)
    {
        CallToolResult result = new AulaTools(_path).ListEvents(days);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("aula.invalid_days:"));
    }

    // Now is 2026-12-03 09:00 Danish time. Event 4 is an all-day event yesterday and event 6 starts after the 7 days;
    // neither is listed. Profile 1001 is the guardian's, which has no child name.
    private void WriteEvents() => Write("""
        INSERT INTO aula_children VALUES (1002, 10, 'Alma'), (1003, 11, 'Bo');
        INSERT INTO aula_calendar_events VALUES
            (1, 'Samtale', 'school_home_meeting', '2026-12-04T13:00:00.0000000+00:00', '2026-12-04T14:00:00.0000000+00:00', 0, 'Lokale 1', NULL),
            (2, 'Juleferie', 'presence_holiday', '2026-12-08T00:00:00.0000000+00:00', '2026-12-09T23:59:00.0000000+00:00', 1, NULL, NULL),
            (3, 'Dansk', 'lesson', '2026-12-03T09:00:00.0000000+00:00', '2026-12-03T09:45:00.0000000+00:00', 0, NULL, NULL),
            (4, 'Fridag', 'presence_holiday', '2026-12-02T00:00:00.0000000+00:00', '2026-12-02T23:59:00.0000000+00:00', 1, NULL, NULL),
            (5, 'Tur', 'excursion', '2026-12-05T08:00:00.0000000+00:00', '2026-12-05T09:00:00.0000000+00:00', 0, NULL, '2026-12-02T10:00:00.0000000+00:00'),
            (6, 'Senere', 'event', '2026-12-10T08:00:00.0000000+00:00', '2026-12-10T09:00:00.0000000+00:00', 0, NULL, NULL);
        INSERT INTO aula_calendar_event_profiles VALUES (1, 1002), (2, 1002), (2, 1003), (3, 1002), (5, 1001);
        """);

    private void WriteLettersAndPosts() => Write("""
        INSERT INTO aula_weekly_letters VALUES
            ('2026-W47', 'alma1', 'Alma', 1, 'Skolen', 5, '2.A', '<p>Gammel</p>'),
            ('2026-W48', 'alma1', 'Alma', 1, 'Skolen', 5, '2.A', '<p>Uge 48</p>'),
            ('2026-W50', 'alma1', 'Alma', 1, 'Skolen', 5, '2.A', '<p>Lektier: <strong>læs side 4</strong></p>');
        INSERT INTO aula_posts VALUES
            (1, 'Juleklip', '2026-11-26T09:00:00.0000000+00:00', 'Lærer', '<p>Tag en saks med</p>'),
            (2, 'Gammel', '2026-10-01T09:00:00.0000000+00:00', 'Lærer', '<p>Gammelt</p>');
        INSERT INTO aula_post_children VALUES (1, 10, 'Alma');
        """);

    [Test]
    public void ReadThread_ListsEachMessagesDocuments()
    {
        WriteThreads();
        WriteAttachment(6001, MessageSync.Kind, "1", "b", "plan.pdf", [1]);
        WriteAttachment(6002, MessageSync.Kind, "1", "b", "lektier.docx", [2]);

        string text = Text(new AulaTools(_path).ReadThread(1));

        Assert.That(text, Does.EndWith("Vi går kl. 9\nAttached documents: plan.pdf (id 6001), lektier.docx (id 6002)"));
        Assert.That(text, Does.Contain("(no text)\n\n"), "the first message has none");
    }

    [Test]
    public void ReadPost_ListsItsDocuments()
    {
        WriteLettersAndPosts();
        WriteAttachment(6003, PostSync.Kind, "1", null, "juleplan.pdf", [3]);

        Assert.That(Text(new AulaTools(_path).ReadPost(1)), Does.EndWith("Tag en saks med\nAttached documents: juleplan.pdf (id 6003)"));
    }

    [Test]
    public void GetAttachment_APdf_IsIncludedWithItsPath()
    {
        WriteThreads();
        WriteAttachment(6001, MessageSync.Kind, "1", "b", "plan.pdf", [1, 2, 3]);

        CallToolResult result = new AulaTools(_path).GetAttachment(6001);

        Assert.That(result.IsError, Is.Not.True);
        Assert.That(Text(result), Does.StartWith("plan.pdf (id 6001), attached to a message in thread 1. Saved at " +
            Path.Combine(_folder, "attachments", "6001", "plan.pdf")));
        BlobResourceContents file = (BlobResourceContents)result.Content.OfType<EmbeddedResourceBlock>().Single().Resource;
        Assert.That((file.MimeType, file.DecodedData.ToArray()), Is.EqualTo(("application/pdf", new byte[] { 1, 2, 3 })));
    }

    [Test]
    public void GetAttachment_APdfWithText_GivesTheTextInsteadOfTheFile()
    {
        WriteThreads();
        WriteAttachment(6001, MessageSync.Kind, "1", "b", "plan.pdf", [1, 2, 3], text: "Tur til skoven kl. 9");

        CallToolResult result = new AulaTools(_path).GetAttachment(6001);

        Assert.That(Text(result), Does.StartWith("plan.pdf (id 6001), attached to a message in thread 1.")
            .And.EndWith("Its text follows.\n\nTur til skoven kl. 9"));
        Assert.That(result.Content.OfType<EmbeddedResourceBlock>(), Is.Empty);
    }

    [Test]
    public void GetAttachment_APdfWithoutText_GivesTheFile()
    {
        WriteThreads();
        WriteAttachment(6001, MessageSync.Kind, "1", "b", "scan.pdf", [1, 2, 3], text: "");

        CallToolResult result = new AulaTools(_path).GetAttachment(6001);

        Assert.That(result.Content.OfType<EmbeddedResourceBlock>().Count(), Is.EqualTo(1));
    }

    [Test]
    public void GetAttachment_AWordFile_GivesOnlyItsPath()
    {
        WriteLettersAndPosts();
        WriteAttachment(6002, PostSync.Kind, "1", null, "lektier.docx", [2]);

        CallToolResult result = new AulaTools(_path).GetAttachment(6002);

        Assert.That(Text(result), Does.StartWith("lektier.docx (id 6002), attached to post 1.").And.Contain("not included"));
        Assert.That(result.Content.OfType<EmbeddedResourceBlock>(), Is.Empty);
    }

    [Test]
    public void GetAttachment_OfASensitiveThread_IsReturned()
    {
        WriteThreads(); // thread 2 is sensitive
        WriteAttachment(6004, MessageSync.Kind, "2", "c", "hemmeligt.pdf", [4]);

        CallToolResult result = new AulaTools(_path).GetAttachment(6004);

        Assert.That(result.IsError, Is.Not.True);
        Assert.That(Text(result), Does.StartWith("hemmeligt.pdf (id 6004)"));
        Assert.That(result.Content.OfType<EmbeddedResourceBlock>(), Has.Exactly(1).Items);
    }

    [Test]
    public void GetAttachment_WithoutItsFile_IsAnError()
    {
        WriteThreads();
        WriteAttachment(6001, MessageSync.Kind, "1", "b", "plan.pdf", [1]);
        File.Delete(Path.Combine(_folder, "attachments", "6001", "plan.pdf"));

        CallToolResult result = new AulaTools(_path).GetAttachment(6001);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("aula.attachment_file_missing:"));
    }

    // Records a downloaded attachment and writes its file, as the sync does.
    private void WriteAttachment(long fileId, string itemKind, string itemId, string? messageId, string name, byte[] content,
        string? text = null)
    {
        string relativePath = Path.Combine(fileId.ToString(System.Globalization.CultureInfo.InvariantCulture), name);
        string path = Path.Combine(_folder, "attachments", relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!); // returns the folder
        File.WriteAllBytes(path, content);
        using AulaStore store = Open(new FixedTime(Now));
        StoredAttachment attachment = store.SaveAttachment(new StoredAttachment(fileId, itemKind, itemId, messageId, name, relativePath)) switch
        {
            StoredAttachment saved => saved,
            Error error => throw new AssertionException(error.Message),
        };
        if (text is not null)
        {
            _ = store.SaveAttachmentText(attachment, text) switch
            {
                StoredAttachment saved => saved,
                Error error => throw new AssertionException(error.Message),
            };
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);

    // Thread 1 has a message without text and one in HTML; thread 2 is sensitive.
    private void WriteThreads() => Write("""
        INSERT INTO aula_threads VALUES (1, 'Tur', 0), (2, 'Fortroligt', 1);
        INSERT INTO aula_thread_children VALUES (1, 10, 'Alma');
        INSERT INTO aula_messages VALUES
            (1, 'a', '2026-11-24T08:00:00.0000000+00:00', NULL, NULL),
            (1, 'b', '2026-11-25T09:00:00.0000000+00:00', 'Lærer', '<p>Husk regntøj &amp; madpakke</p><p>Vi går kl. 9</p>'),
            (2, 'c', '2026-11-26T09:00:00.0000000+00:00', 'Lærer', '<p>Hemmeligt</p>');
        """);

    private void Write(string sql)
    {
        Open(new FixedTime(Now)).Dispose(); // creates the tables
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery(); // test rows inserted
    }

    private AulaStore Open(TimeProvider time) => AulaStore.Open(_path, time) switch
    {
        AulaStore store => store,
        Error error => throw new AssertionException(error.Message),
    };

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
