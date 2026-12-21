using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using System.Web;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class SyncRunTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
    private static readonly SavedCookie CsrfCookie = new("Csrfp-Token", "csrf-test", ".aula.dk", "/", -1, Secure: true, HttpOnly: false);

    private string _path = "";
    private string _attachmentsFolder = "";
    private AulaStore _store = null!;

    // Every request in the order it was sent: the Aula method (or "ugebrev" for MinUddannelse) and its query.
    private readonly List<(string Method, NameValueCollection Query)> _requests = [];

    // The instProfileIds of the last calendar request.
    private int[] _calendarProfileIds = [];

    // Aula methods that answer HTTP 500 in a test.
    private readonly HashSet<string> _failing = [];

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-run-{Guid.NewGuid():N}.db");
        _attachmentsFolder = Path.Combine(Path.GetTempPath(), $"aula-run-{Guid.NewGuid():N}");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
        _requests.Clear();
        _failing.Clear();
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

        if (Directory.Exists(_attachmentsFolder))
        {
            Directory.Delete(_attachmentsFolder, recursive: true);
        }
    }

    [Test]
    public async Task Run_SyncsEveryKindInOrder()
    {
        List<KindResult> results = Results(await RunAsync());

        Assert.That(results.Select(result => (result.Kind, Counts(result.Result))), Is.EqualTo(new[]
        {
            (ChildSync.Kind, new SyncCounts(2, 0, 0)),
            (GuardianSync.Kind, new SyncCounts(1, 0, 0)),
            (ThreadSync.Kind, new SyncCounts(1, 0, 0)),
            (MessageSync.Kind, new SyncCounts(1, 0, 0)),
            (PostSync.Kind, new SyncCounts(1, 0, 0)),
            (AttachmentSync.Kind, new SyncCounts(1, 0, 0)),
            (AttachmentTextSync.Kind, new SyncCounts(1, 0, 0)),
            (DailyOverviewSync.Kind, new SyncCounts(2, 0, 0)),
            (CalendarSync.Kind, new SyncCounts(1, 0, 0)),
            (WeeklyLetterSync.Kind, new SyncCounts(4, 0, 0)),
        }));
    }

    [Test]
    public async Task Run_PassesTheIdsFromTheProfileContext()
    {
        _ = await RunAsync(); // only the requests matter here

        Assert.That(Query("posts.getAllPosts").GetValues("institutionProfileIds[]"), Is.EqualTo(new[] { "1001", "1002", "1003" }));
        Assert.That(Query("presence.getDailyOverview").GetValues("childIds[]"), Is.EqualTo(new[] { "1002", "1003" }));
        Assert.That(_calendarProfileIds, Is.EqualTo(new[] { 1001, 1002, 1003 }));
        NameValueCollection letters = Query("ugebrev");
        Assert.That((letters["childFilter"], letters["sessionUUID"]), Is.EqualTo(("testbarn01,testbarn02", "testforaelder01")));
    }

    [Test]
    public async Task OneKindFails_TheOthersStillRun()
    {
        _ = _failing.Add("posts.getAllPosts");

        List<KindResult> results = Results(await RunAsync());

        Assert.That(results.Select(result => (result.Kind, ErrorCode(result.Result))), Is.EqualTo(new[]
        {
            (ChildSync.Kind, (string?)null),
            (GuardianSync.Kind, null),
            (ThreadSync.Kind, null),
            (MessageSync.Kind, null),
            (PostSync.Kind, "aula.http_error"),
            (AttachmentSync.Kind, null),
            (AttachmentTextSync.Kind, null),
            (DailyOverviewSync.Kind, null),
            (CalendarSync.Kind, null),
            (WeeklyLetterSync.Kind, null),
        }));
    }

    [Test]
    public async Task ProfileContextFails_ReturnsItsErrorAndSyncsNothing()
    {
        _ = _failing.Add("profiles.getProfileContext");

        string? code = await RunAsync() switch
        {
            List<KindResult> => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.http_error"));
        Assert.That(_requests.Select(request => request.Method), Is.EqualTo(new[] { "profiles.getProfileContext" }));
    }

    private async Task<Result<List<KindResult>>> RunAsync()
    {
        using AulaClient aula = new(new FakeHandler(AnswerAula), apiVersion: 21, cookies: [CsrfCookie]);
        using MinUddannelseClient minUddannelse = new(new FakeHandler(AnswerMinUddannelse));
        return await new SyncRun(aula, minUddannelse, _store, _attachmentsFolder, new FixedTime(Now)).RunAsync();
    }

    private NameValueCollection Query(string method) => _requests.First(request => request.Method == method).Query;

    private static List<KindResult> Results(Result<List<KindResult>> result) => result switch
    {
        List<KindResult> results => results,
        Error error => throw new AssertionException(error.Message),
    };

    private static SyncCounts Counts(Result<SyncCounts> result) => result switch
    {
        SyncCounts counts => counts,
        Error error => throw new AssertionException(error.Message),
    };

    private static string? ErrorCode(Result<SyncCounts> result) => result switch
    {
        SyncCounts => null,
        Error error => error.Code,
    };

    private HttpResponseMessage AnswerAula(HttpRequestMessage request)
    {
        if (request.RequestUri!.Host == "media-prod.aula.dk")
        {
            _requests.Add(("download", HttpUtility.ParseQueryString("")));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Test") };
        }

        NameValueCollection query = HttpUtility.ParseQueryString(request.RequestUri.Query);
        string method = query["method"]!;
        _requests.Add((method, query));
        if (_failing.Contains(method))
        {
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }

        DateTimeOffset yesterday = Now.AddDays(-1);
        object message = new { id = "m1", sendDateTime = yesterday, text = new { html = "<p>Test</p>" } };
        object data = method switch
        {
            "profiles.getProfileContext" => new
            {
                id = 5001,
                portalRole = "guardian",
                userId = "testforaelder01",
                institutionProfile = new { profileId = 2001, fullName = "Test Forælder" },
                institutions = new[]
                {
                    new
                    {
                        institutionProfileId = 1001,
                        institutionCode = "100001",
                        name = "Testskolen",
                        children = new[]
                        {
                            new { id = 1002, profileId = 2002, name = "Test Barn", userId = "testbarn01" },
                            new { id = 1003, profileId = 2003, name = "Test Barn To", userId = "testbarn02" },
                        },
                    },
                },
            },
            "messaging.getThreads" => new
            {
                page = 0,
                moreMessagesExist = false,
                threads = new[] { new { id = 1, subject = "Test", read = true, sensitive = false, latestMessage = message, regardingChildren = Array.Empty<object>() } },
            },
            "messaging.getMessagesForThread" => new { moreMessagesExist = false, messages = new[] { message } },
            "posts.getAllPosts" => new
            {
                hasMorePosts = false,
                posts = new[]
                {
                    new
                    {
                        id = 31001,
                        title = "Test",
                        content = new { html = "<p>Test</p>" },
                        timestamp = yesterday,
                        ownerProfile = new { profileId = 2003, fullName = "Test Lærer", role = "employee" },
                        relatedProfiles = Array.Empty<object>(),
                        attachments = new[]
                        {
                            new { id = 5001, name = "plan.pdf", file = new { id = 6001, name = "plan.pdf", url = "https://media-prod.aula.dk/plan.pdf" } },
                        },
                    },
                },
            },
            "presence.getDailyOverview" => new[] { Overview(1002), Overview(1003) },
            "aulaToken.getAulaToken" => "test-token",
            // Both halves of the window return the same event, which is stored once.
            "calendar.getEventsByProfileIdsAndResourceIds" => CalendarEvents(request),
            _ => throw new AssertionException($"Unexpected Aula method {method}"),
        };
        string body = JsonSerializer.Serialize(new { status = new { code = 0 }, data });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private object[] CalendarEvents(HttpRequestMessage request)
    {
        using JsonDocument body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        _calendarProfileIds = [.. body.RootElement.GetProperty("instProfileIds").EnumerateArray().Select(id => id.GetInt32())];
        return [new { id = 61001, title = "Test", type = "lesson", startDateTime = Now, endDateTime = Now.AddMinutes(45), allDay = false, belongsToProfiles = new[] { 1002 } }];
    }

    private static object Overview(int childId) => new { institutionProfile = new { id = childId }, status = 0 };

    private HttpResponseMessage AnswerMinUddannelse(HttpRequestMessage request)
    {
        _requests.Add(("ugebrev", HttpUtility.ParseQueryString(request.RequestUri!.Query)));
        object body = new { personer = new[] { Child("testbarn01"), Child("testbarn02") } };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };
    }

    private static object Child(string uniLogin) => new
    {
        id = 71001,
        navn = "Test",
        uniLogin,
        institutioner = new[]
        {
            new { kode = 100001, navn = "Testskolen", ugebreve = new[] { new { uge = 49, tilknytningId = 81001, tilknytningNavn = "3.A", indhold = "<p>Test</p>" } } },
        },
    };

    // The local time zone is UTC so dates and weeks don't depend on the machine running the tests.
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
