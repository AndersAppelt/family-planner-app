using System.Net;
using Family.Core;
using KampKlar.Client;
using Microsoft.Data.Sqlite;

namespace KampKlar.Sync.Tests;

[TestFixture]
public class KampKlarSyncTests
{
    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("kampklar-sync-tests").FullName;

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    // The sample activity page shows Bea's status, so reading Alma's activities fails while Bea's are saved.
    [Test]
    public async Task Run_AChildThatFails_DoesNotStopTheOthers()
    {
        using KampKlarClient client = new(new CookieContainer(), [], _ => new FakeHandler(Answer), new FixedTime());
        using KampKlarStore store = Value(KampKlarStore.Open(Path.Combine(_folder, "family.db")));

        List<ChildResult> results = Value(await new KampKlarSync(client, store, new FixedTime()).RunAsync(CancellationToken.None));

        Assert.That(results.Select(result => $"{result.Child}: " + result.Result switch
        {
            SyncCounts counts => $"{counts.Activities} activities",
            Error error => error.Code,
        }), Is.EqualTo(new[] { "Alma Eksempel: kampklar.wrong_child", "Bea Eksempel: 4 activities" }));
    }

    [Test]
    public async Task Run_ChildrenCannotBeRead_FailsTheRun()
    {
        using KampKlarClient client = new(new CookieContainer(), [],
            _ => new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("/login.aspx", UriKind.Relative) } }));
        using KampKlarStore store = Value(KampKlarStore.Open(Path.Combine(_folder, "family.db")));

        Result<List<ChildResult>> result = await new KampKlarSync(client, store).RunAsync(CancellationToken.None);

        Assert.That(result switch
        {
            Error error => error.Code,
            List<ChildResult> => "ran",
        }, Is.EqualTo("kampklar.not_logged_in"));
    }

    internal static HttpResponseMessage Answer(HttpRequestMessage request) =>
        (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/MyTeam/MyTeams.aspx") => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("/MyTeam/PlayerTeam.aspx", UriKind.Relative) } },
            ("GET", string path) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sample(path)) },
            (string method, string path) => throw new AssertionException($"Unexpected {method} {path}"),
        };

    private static string Sample(string path) =>
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", Path.GetFileNameWithoutExtension(path) + ".html"));

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    internal sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    }
}
