using System.Net;
using System.Text.Json;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class AttachmentSyncTests
{
    private static readonly DateTimeOffset RunStarted = new(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);

    private string _path = "";
    private string _folder = "";
    private AulaStore _store = null!;
    private ManualTime _time = null!;
    private readonly List<string> _downloaded = [];

    // Download paths that answer HTTP 403, as an expired link does.
    private readonly HashSet<string> _expired = [];

    // Aula's newest page of messages per thread, and the threads whose messages were fetched.
    private readonly Dictionary<int, object> _threadPages = [];
    private readonly List<string> _fetchedThreads = [];

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-attachments-{Guid.NewGuid():N}.db");
        _folder = Path.Combine(Path.GetTempPath(), $"aula-attachments-{Guid.NewGuid():N}");
        _time = new ManualTime(RunStarted);
        _store = AulaStore.Open(_path, _time) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
        _downloaded.Clear();
        _expired.Clear();
        _threadPages.Clear();
        _fetchedThreads.Clear();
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

        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Test]
    public async Task Documents_AreDownloadedAndRecorded_PhotosAndImagesAreNot()
    {
        StorePost(31001, Document(6001, "plan.pdf"), Photo(5009), Document(6003, "billede.JPG"));
        StoreMessages(12001, ("m1", [Document(6002, "lektier.docx")]), ("m2", []));

        Assert.That(Counts(await SyncAsync()), Is.EqualTo(new SyncCounts(2, 0, 0)));
        Assert.That(_downloaded, Is.EquivalentTo(new[] { "/6001/plan.pdf", "/6002/lektier.docx" }));
        Assert.That(File.ReadAllText(Path.Combine(_folder, "6001", "plan.pdf")), Is.EqualTo("/6001/plan.pdf"));
        Assert.That(File.Exists(Path.Combine(_folder, "6002", "lektier.docx")), Is.True);
        Assert.That(Rows("SELECT file_id, item_kind, item_id, coalesce(message_id, '-'), name, path FROM aula_attachments ORDER BY file_id"),
            Is.EqualTo(new[]
            {
                "6001|post|31001|-|plan.pdf|6001/plan.pdf",
                "6002|thread_messages|12001|m1|lektier.docx|6002/lektier.docx",
            }));
    }

    [Test]
    public async Task DownloadedFiles_AreNotFetchedAgain()
    {
        StorePost(31001, Document(6001, "plan.pdf"));
        _ = await SyncAsync(); // first run downloads it
        _downloaded.Clear();

        Assert.That(Counts(await SyncAsync()), Is.EqualTo(new SyncCounts(0, 0, 1)));
        Assert.That(_downloaded, Is.Empty);
    }

    [Test]
    public async Task OldPosts_AreNotFetchedAgain()
    {
        _time.Now = RunStarted.AddHours(-1);
        StorePost(31001, Document(6001, "plan.pdf")); // stored by an earlier run; its link has expired
        _time.Now = RunStarted;

        Assert.That(Counts(await SyncAsync()), Is.EqualTo(new SyncCounts(0, 0, 0)));
        Assert.That((_downloaded, _fetchedThreads), Is.EqualTo((new List<string>(), new List<string>())));
    }

    [Test]
    public async Task AnOldThreadWithAMissingDocument_IsFetchedAgainForAFreshLink()
    {
        _time.Now = RunStarted.AddHours(-1);
        StoreMessages(12001, ("m1", [Document(6001, "plan.pdf", link: "expired")])); // stored by an earlier run
        _ = _expired.Add("/expired/6001/plan.pdf");
        _time.Now = RunStarted;
        _threadPages[12001] = Messages(("m1", [Document(6001, "plan.pdf")]), ("m2", [Document(6002, "tur.pdf")]));

        Assert.That(Counts(await SyncAsync()), Is.EqualTo(new SyncCounts(2, 0, 0)));
        Assert.That(_fetchedThreads, Is.EqualTo(new[] { "12001" }));
        Assert.That(_downloaded, Is.EquivalentTo(new[] { "/6001/plan.pdf", "/6002/tur.pdf" }));
        Assert.That(Rows("SELECT json FROM aula_items WHERE kind = 'thread_messages'").Single(), Does.Not.Contain("expired"),
            "the fresh page is stored");
    }

    [Test]
    public async Task AnOldThreadWithEveryDocumentDownloaded_IsNotFetchedAgain()
    {
        StoreMessages(12001, ("m1", [Document(6001, "plan.pdf")]));
        _ = await SyncAsync(); // downloads it while the thread is new
        _time.Now = RunStarted.AddDays(1);
        _downloaded.Clear();

        using AulaClient client = new(new FakeHandler(Answer), apiVersion: 21);
        Assert.That(Counts(await new AttachmentSync(client, _store, _folder, _time.Now).SyncAsync()), Is.EqualTo(new SyncCounts(0, 0, 0)));
        Assert.That((_downloaded, _fetchedThreads), Is.EqualTo((new List<string>(), new List<string>())));
    }

    [Test]
    public async Task AFailedDownload_DoesNotStopTheOthers()
    {
        _ = _expired.Add("/6001/plan.pdf");
        StorePost(31001, Document(6001, "plan.pdf"));
        StorePost(31002, Document(6002, "tur.pdf"));

        Result<SyncCounts> result = await SyncAsync();

        Assert.That(result switch { SyncCounts => "", Error error => $"{error.Code}: {error.Message}" },
            Does.StartWith("aula.download_failed: 1 of 2 attachments could not be downloaded").And.Contain("HTTP 403"));
        Assert.That(Rows("SELECT file_id FROM aula_attachments"), Is.EqualTo(new[] { "6002" }));
    }

    [TestCase("../../evil.pdf", "evil.pdf")]
    [TestCase("a/b\\c:d.pdf", "abcd.pdf")]
    [TestCase("..", "attachment")]
    public async Task FileNames_CannotLeaveTheirFolder(string name, string savedAs)
    {
        StorePost(31001, Document(6001, name));

        _ = Counts(await SyncAsync());

        Assert.That(Directory.GetFiles(Path.Combine(_folder, "6001")).Select(Path.GetFileName), Is.EqualTo(new[] { savedAs }));
    }

    private async Task<Result<SyncCounts>> SyncAsync()
    {
        using AulaClient client = new(new FakeHandler(Answer), apiVersion: 21);
        return await new AttachmentSync(client, _store, _folder, RunStarted).SyncAsync();
    }

    // Answers a thread's messages from _threadPages, and a download with its own path as the file's content.
    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        if (request.RequestUri!.Host == "www.aula.dk")
        {
            string threadId = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["threadId"]!;
            _fetchedThreads.Add(threadId);
            string body = JsonSerializer.Serialize(new { status = new { code = 0 }, data = _threadPages[int.Parse(threadId, System.Globalization.CultureInfo.InvariantCulture)] });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }

        string path = request.RequestUri.AbsolutePath;
        if (_expired.Contains(path))
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        _downloaded.Add(path);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(path) };
    }

    // The link's path is the file id and name, below "link" when one is given.
    private static object Document(long id, string name, string? link = null) => new
    {
        id = id - 1000,
        name,
        file = new
        {
            id,
            name,
            url = $"https://media-prod.aula.dk/{(link is null ? "" : link + "/")}{id}/{Uri.EscapeDataString(name)}?Signature=test",
        },
    };

    private static object Photo(long id) => new { id, name = "foto.jpg", file = (object?)null, media = new { id } };

    private void StorePost(int id, params object[] attachments) => Store(PostSync.Kind, id, new
    {
        id,
        title = "Test",
        content = new { html = "<p>Test</p>" },
        timestamp = RunStarted,
        ownerProfile = new { profileId = 2003, fullName = "Test Lærer", role = "employee" },
        relatedProfiles = Array.Empty<object>(),
        attachments,
    });

    private void StoreMessages(int threadId, params (string Id, object[] Attachments)[] messages) =>
        Store(MessageSync.Kind, threadId, Messages(messages));

    private static object Messages(params (string Id, object[] Attachments)[] messages) => new
    {
        moreMessagesExist = false,
        messages = messages.Select(message => new
        {
            id = message.Id,
            sendDateTime = RunStarted,
            text = new { html = "<p>Test</p>" },
            attachments = message.Attachments,
        }),
    };

    private void Store(string kind, int id, object item) =>
        _ = _store.Upsert(new AulaItem(kind, id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            JsonSerializer.Serialize(item))) switch
        {
            UpsertOutcome outcome => outcome,
            Error error => throw new AssertionException(error.Message),
        };

    private static SyncCounts Counts(Result<SyncCounts> result) => result switch
    {
        SyncCounts counts => counts,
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
            rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue)));
        }

        return rows;
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
