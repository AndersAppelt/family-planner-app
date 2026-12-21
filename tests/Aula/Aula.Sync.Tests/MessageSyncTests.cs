using System.Net;
using System.Text.Json;
using System.Web;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class MessageSyncTests
{
    private string _path = "";
    private AulaStore _store = null!;
    private readonly List<string> _requestedThreads = [];

    // Aula's newest message ids per thread; tests change them between runs.
    private Dictionary<string, string[]> _messages = [];

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-messages-{Guid.NewGuid():N}.db");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
        _requestedThreads.Clear();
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
    public async Task NewThread_FetchesAndStoresItsMessages()
    {
        StoreThread("1", latestMessageId: "m2");
        _messages = new() { ["1"] = ["m2", "m1"] };

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 1, Updated: 0, Unchanged: 0)));
        Assert.That(_requestedThreads, Is.EqualTo(new[] { "1" }));
    }

    [Test]
    public async Task LatestMessageAlreadyStored_IsNotFetchedAgain()
    {
        StoreThread("1", latestMessageId: "m2");
        _messages = new() { ["1"] = ["m2", "m1"] };
        _ = await SyncAsync(); // first run stores the messages
        _requestedThreads.Clear();

        Assert.That(await SyncAsync(), Is.EqualTo(SyncCounts.None));
        Assert.That(_requestedThreads, Is.Empty);
    }

    [Test]
    public async Task NewMessageInThread_FetchesAndUpdatesItsMessages()
    {
        StoreThread("1", latestMessageId: "m2");
        StoreThread("2", latestMessageId: "m9");
        _messages = new() { ["1"] = ["m2", "m1"], ["2"] = ["m9"] };
        _ = await SyncAsync(); // first run stores both threads' messages
        StoreThread("1", latestMessageId: "m3");
        _messages["1"] = ["m3", "m2", "m1"];
        _requestedThreads.Clear();

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 1, Unchanged: 0)));
        Assert.That(_requestedThreads, Is.EqualTo(new[] { "1" }));
    }

    [Test]
    public async Task SensitiveThread_IsFetchedLikeAnyOther()
    {
        StoreThread("1", latestMessageId: "m2", sensitive: true);
        _messages = new() { ["1"] = ["m2"] };

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 1, Updated: 0, Unchanged: 0)));
        Assert.That(_requestedThreads, Is.EqualTo(new[] { "1" }));
    }

    [Test]
    public async Task AulaFails_ReturnsItsErrorAndTheNextRunRetries()
    {
        StoreThread("1", latestMessageId: "m2");
        using (AulaClient failing = new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)), apiVersion: 21))
        {
            string? code = await new MessageSync(failing, _store).SyncAsync() switch
            {
                SyncCounts => null,
                Error error => error.Code,
            };
            Assert.That(code, Is.EqualTo("aula.http_error"));
        }

        _messages = new() { ["1"] = ["m2"] };
        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 1, Updated: 0, Unchanged: 0)));
    }

    private void StoreThread(string id, string latestMessageId, bool sensitive = false)
    {
        string json = JsonSerializer.Serialize(new { id = int.Parse(id), sensitive, latestMessage = new { id = latestMessageId } });
        _ = _store.Upsert(new AulaItem(ThreadSync.Kind, id, json)) switch
        {
            UpsertOutcome outcome => outcome,
            Error error => throw new AssertionException(error.Message),
        };
    }

    private async Task<SyncCounts> SyncAsync()
    {
        using AulaClient client = new(new FakeHandler(Answer), apiVersion: 21);
        return await new MessageSync(client, _store).SyncAsync() switch
        {
            SyncCounts counts => counts,
            Error error => throw new AssertionException(error.Message),
        };
    }

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        string threadId = HttpUtility.ParseQueryString(request.RequestUri!.Query)["threadId"]!;
        _requestedThreads.Add(threadId);
        var messages = _messages[threadId].Select(id => new
        {
            id,
            sendDateTime = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
            text = new { html = "<p>Test</p>" },
        });
        string body = JsonSerializer.Serialize(new { status = new { code = 0 }, data = new { moreMessagesExist = false, messages } });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
    }
}
