using System.Net;
using System.Text.Json;
using System.Web;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class PostSyncTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private string _path = "";
    private AulaStore _store = null!;
    private readonly List<int> _requestedIndexes = [];
    private readonly List<string?> _requestedProfiles = [];

    // Aula's post pages by index (posts skipped); tests change them between runs.
    private Dictionary<int, string> _pages = [];

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-posts-{Guid.NewGuid():N}.db");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
        _requestedIndexes.Clear();
        _requestedProfiles.Clear();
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
    public async Task FirstSync_SavesPostsFromEveryPage_ForAllProfiles()
    {
        _pages = new()
        {
            [0] = Page(more: true, Post(3, daysAgo: 1), Post(2, daysAgo: 2)),
            [2] = Page(more: false, Post(1, daysAgo: 3)),
        };

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 3, Updated: 0, Unchanged: 0)));
        Assert.That(_requestedIndexes, Is.EqualTo(new[] { 0, 2 }));
        Assert.That(_requestedProfiles, Is.All.EqualTo("1001,1002"));
    }

    [Test]
    public async Task NothingNew_StopsAfterTheFirstPage()
    {
        _pages = new()
        {
            [0] = Page(more: true, Post(3, daysAgo: 1), Post(2, daysAgo: 2)),
            [2] = Page(more: false, Post(1, daysAgo: 3)),
        };
        _ = await SyncAsync(); // first run stores everything
        _requestedIndexes.Clear();

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 0, Updated: 0, Unchanged: 2)));
        Assert.That(_requestedIndexes, Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task NewPost_IsInsertedAndPagingStopsAtTheUnchangedOne()
    {
        _pages = new() { [0] = Page(more: false, Post(2, daysAgo: 2)) };
        _ = await SyncAsync(); // first run stores post 2
        _pages = new() { [0] = Page(more: true, Post(3, daysAgo: 0), Post(2, daysAgo: 2)), [2] = Page(more: false) };
        _requestedIndexes.Clear();

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 1, Updated: 0, Unchanged: 1)));
        Assert.That(_requestedIndexes, Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task PostsOlderThanTheWindow_AreSkippedAndPagingStops()
    {
        _pages = new()
        {
            [0] = Page(more: true, Post(2, daysAgo: 29), Post(1, daysAgo: 31)),
            [2] = Page(more: false, Post(0, daysAgo: 40)),
        };

        Assert.That(await SyncAsync(), Is.EqualTo(new SyncCounts(Inserted: 1, Updated: 0, Unchanged: 0)));
        Assert.That(_requestedIndexes, Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task EmptyPageWithMorePosts_StopsPaging()
    {
        _pages = new() { [0] = Page(more: true) };

        Assert.That(await SyncAsync(), Is.EqualTo(SyncCounts.None));
        Assert.That(_requestedIndexes, Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task AulaFails_ReturnsItsError()
    {
        using AulaClient client = new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)), apiVersion: 21);

        string? code = await new PostSync(client, _store, [1001], new FixedTime(Now)).SyncAsync() switch
        {
            SyncCounts => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.http_error"));
    }

    private async Task<SyncCounts> SyncAsync()
    {
        using AulaClient client = new(new FakeHandler(Answer), apiVersion: 21);
        return await new PostSync(client, _store, [1001, 1002], new FixedTime(Now)).SyncAsync() switch
        {
            SyncCounts counts => counts,
            Error error => throw new AssertionException(error.Message),
        };
    }

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        int index = int.Parse(query["index"]!);
        _requestedIndexes.Add(index);
        _requestedProfiles.Add(query["institutionProfileIds[]"]);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_pages[index]) };
    }

    private static string Page(bool more, params object[] posts) =>
        JsonSerializer.Serialize(new { status = new { code = 0 }, data = new { hasMorePosts = more, posts } });

    private static object Post(int id, int daysAgo) => new
    {
        id,
        title = $"Test post {id}",
        content = new { html = "<p>Test</p>" },
        timestamp = Now.AddDays(-daysAgo),
        ownerProfile = new { profileId = 2003, fullName = "Test Lærer", role = "employee" },
        relatedProfiles = Array.Empty<object>(),
        attachments = Array.Empty<object>(),
    };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
