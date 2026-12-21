using System.Net;
using System.Text.Json;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class ThreadSyncTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private string _path = "";
    private AulaStore _store = null!;
    private readonly List<int> _requestedPages = [];

    // Aula's thread pages by page number; tests change them between runs.
    private Dictionary<int, string> _pages = [];

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-threads-{Guid.NewGuid():N}.db");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
        _requestedPages.Clear();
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
    public async Task FirstSync_SavesThreadsFromEveryPage()
    {
        _pages = new()
        {
            [0] = Page(more: true, Thread(1, daysAgo: 1), Thread(2, daysAgo: 2)),
            [1] = Page(more: false, Thread(3, daysAgo: 3)),
        };

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 3, Updated: 0, Unchanged: 0)));
        Assert.That(_requestedPages, Is.EqualTo(new[] { 0, 1 }));
    }

    [Test]
    public async Task NothingNew_StopsAfterTheFirstPage()
    {
        _pages = new()
        {
            [0] = Page(more: true, Thread(1, daysAgo: 1), Thread(2, daysAgo: 2)),
            [1] = Page(more: false, Thread(3, daysAgo: 3)),
        };
        _ = await SyncAsync(); // first run stores everything
        _requestedPages.Clear();

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 0, Unchanged: 2)));
        Assert.That(_requestedPages, Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task NewMessageInThread_UpdatesItAndStopsAtTheUnchangedOne()
    {
        _pages = new() { [0] = Page(more: true, Thread(1, daysAgo: 1), Thread(2, daysAgo: 2)), [1] = Page(more: false) };
        _ = await SyncAsync(); // first run stores both threads
        _pages[0] = Page(more: true, Thread(1, daysAgo: 0), Thread(2, daysAgo: 2));
        _requestedPages.Clear();

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 1, Unchanged: 1)));
        Assert.That(_requestedPages, Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task ThreadsOlderThanTheWindow_AreSkippedAndPagingStops()
    {
        _pages = new()
        {
            [0] = Page(more: true, Thread(1, daysAgo: 29), Thread(2, daysAgo: 31)),
            [1] = Page(more: false, Thread(3, daysAgo: 40)),
        };

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 1, Updated: 0, Unchanged: 0)));
        Assert.That(_requestedPages, Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task AulaFails_ReturnsItsError()
    {
        using AulaClient client = new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)), apiVersion: 21);

        string? code = await new ThreadSync(client, _store, new FixedTime(Now)).SyncAsync() switch
        {
            SyncCounts => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.http_error"));
    }

    private async Task<SyncCounts> SyncAsync()
    {
        using AulaClient client = new(new FakeHandler(Answer), apiVersion: 21);
        return await new ThreadSync(client, _store, new FixedTime(Now)).SyncAsync() switch
        {
            SyncCounts counts => counts,
            Error error => throw new AssertionException(error.Message),
        };
    }

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        string query = request.RequestUri!.Query;
        int page = int.Parse(query[(query.IndexOf("page=", StringComparison.Ordinal) + 5)..]);
        _requestedPages.Add(page);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_pages[page]) };
    }

    private static string Page(bool more, params object[] threads) =>
        JsonSerializer.Serialize(new { status = new { code = 0 }, data = new { page = 0, moreMessagesExist = more, threads } });

    private static object Thread(int id, int daysAgo) => new
    {
        id,
        subject = $"Test thread {id}",
        read = false,
        sensitive = false,
        latestMessage = new { id = $"m{id}-{daysAgo}", sendDateTime = Now.AddDays(-daysAgo), text = new { html = "<p>Test</p>" } },
        regardingChildren = Array.Empty<object>(),
    };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
