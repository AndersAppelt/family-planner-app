using System.Net;
using System.Text.RegularExpressions;
using Family.Core;
using KampKlar.Client;
using KampKlar.Sync;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Protocol;

namespace KampKlar.Tools.Tests;

[TestFixture]
public class KampKlarSignUpToolsTests
{
    private static readonly Child Bea = new("Bea Eksempel", "U10 Piger", "Eksempel IF", "ctl00$cphMain$rgPlayerContact$ctl00$ctl06$ctl00");
    private static readonly SessionCookie Cookie = new("ASP.NET_SessionId", "abc", "mit.dbu.dk", "/", -1, Secure: true, HttpOnly: true);

    private string _folder = "";
    private string _path = "";
    private SessionStore _sessions = null!;

    // What the fake mit.dbu.dk got: the activity page form posts, and whether anything was asked at all.
    private readonly List<Dictionary<string, string>> _replies = [];
    private int _requests;
    private bool _loggedOut;
    private bool _noButtons;

    [SetUp]
    public void SetUp()
    {
        // NUnit runs every test on one fixture instance, so the fake starts over here.
        _replies.Clear();
        _requests = 0;
        _loggedOut = false;
        _noButtons = false;
        _folder = Directory.CreateTempSubdirectory("kampklar-sign-up-tests").FullName;
        _path = Path.Combine(_folder, "family.db");
        _sessions = new SessionStore(Path.Combine(_folder, ".kampklar-session.json"));
        _ = _sessions.Save(new KampKlarSession(DateTimeOffset.Now, [Cookie])); // returns the saved session
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task SignUp_RepliesTilRaadighedWhereOfferedAndUpdatesFamilyDb()
    {
        await SeedAsync();

        CallToolResult result = await Tools().SignUp(1000001);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.Not.True);
            Assert.That(Text(result), Does.StartWith("Replied \"Til rådighed\" for Bea Eksempel on [1000001]")
                .And.Contain("replies now: Frameld.").And.EndWith(" family.db is updated."));
            Assert.That(_replies.Single()["__EVENTTARGET"], Is.EqualTo("ctl00$cphMain$rptStatusButton$ctl01$btn"));
            Assert.That(Sql("SELECT what FROM kampklar_changes WHERE activity_id = 1000001"), Is.EqualTo(new[] { "replies Frameld, Til rådighed → Frameld" }));
        });
    }

    [Test]
    public async Task SignOff_SendsFrameldWithTheComment()
    {
        await SeedAsync();

        CallToolResult result = await Tools().SignOff(1000001, "Til fødselsdag");

        Assert.Multiple(() =>
        {
            Assert.That(Text(result), Does.StartWith("Replied \"Frameld\" for Bea Eksempel on [1000001]").And.Contain("with a comment for the coaches"));
            Assert.That(_replies.Single()["__EVENTTARGET"], Is.EqualTo("ctl00$cphMain$rptStatusButton$ctl00$btn"));
            Assert.That(_replies.Single()["ctl00$cphMain$rtbComment"], Is.EqualTo("Til fødselsdag"));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    public async Task SignOff_WithoutComment_SendsFrameldWithAnEmptyCommentBox(string? comment)
    {
        await SeedAsync();

        CallToolResult result = await Tools().SignOff(1000001, comment);

        Assert.Multiple(() =>
        {
            Assert.That(Text(result), Does.StartWith("Replied \"Frameld\" for Bea Eksempel on [1000001]").And.Not.Contain("with a comment"));
            Assert.That(_replies.Single()["__EVENTTARGET"], Is.EqualTo("ctl00$cphMain$rptStatusButton$ctl00$btn"));
            Assert.That(_replies.Single()["ctl00$cphMain$rtbComment"], Is.Empty);
        });
    }

    [Test]
    public async Task SignUp_NotOfferedAtTheLastSync_IsRefusedWithoutAsking()
    {
        _noButtons = true;
        await SeedAsync();
        _requests = 0;

        CallToolResult result = await Tools().SignUp(1000001);

        Assert.Multiple(() =>
        {
            Assert.That(Text(result), Is.EqualTo("kampklar.reply_not_offered: Activity 1000001 offered no replies (sign-up closed?) at the last sync, not Tilmeld or Til rådighed."));
            Assert.That(_requests, Is.Zero);
        });
    }

    [Test]
    public async Task SignUp_LoginEnded_SaysHowToLogIn()
    {
        await SeedAsync();
        _loggedOut = true;

        CallToolResult result = await Tools().SignUp(1000001);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.StartWith("kampklar.not_logged_in:").And.EndWith("log in with kampklar_log_in, or run dotnet run --project src/Family/Family.Runner -- sync."));
        });
    }

    [Test]
    public async Task SignUp_NoSavedLogin_SaysHowToLogIn()
    {
        await SeedAsync();
        File.Delete(_sessions.Path);

        CallToolResult result = await Tools().SignUp(1000001);

        Assert.That(Text(result), Does.StartWith("kampklar.no_session:").And.EndWith("log in with kampklar_log_in, or run dotnet run --project src/Family/Family.Runner -- sync."));
    }

    [Test]
    public async Task SignUp_UnknownActivity_IsAnError()
    {
        await SeedAsync();

        Assert.That(Text(await Tools().SignUp(99)), Does.StartWith("kampklar.unknown_activity:"));
    }

    [Test]
    public async Task LogIn_Succeeds_SavesTheSession()
    {
        SessionCookie fresh = Cookie with { Value = "fresh" };
        KampKlarSignUpTools tools = new(_path, _sessions, Client, new FixedTime(), () => Task.FromResult<Result<List<SessionCookie>>>(new List<SessionCookie> { fresh }));

        CallToolResult result = await tools.LogIn();

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.Not.True);
            Assert.That(Text(result), Is.EqualTo("Logged in to Mit DBU. The login is saved."));
            Assert.That(Value(_sessions.Load()).Cookies, Is.EqualTo(new List<SessionCookie> { fresh }));
        });
    }

    [Test]
    public async Task LogIn_Fails_SaysWhyAndKeepsTheOldSession()
    {
        string before = File.ReadAllText(_sessions.Path);
        KampKlarSignUpTools tools = new(_path, _sessions, Client, new FixedTime(),
            () => Task.FromResult<Result<List<SessionCookie>>>(new Error("kampklar.login_timeout", "The Mit DBU login did not finish within 5 minutes.")));

        CallToolResult result = await tools.LogIn();

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Is.EqualTo("kampklar.login_timeout: The Mit DBU login did not finish within 5 minutes."));
            Assert.That(File.ReadAllText(_sessions.Path), Is.EqualTo(before));
        });
    }

    private KampKlarSignUpTools Tools() => new(_path, _sessions, Client, new FixedTime());

    // Bea's four sample activities, each offering "Frameld" and "Til rådighed" (or nothing, with _noButtons).
    private async Task SeedAsync()
    {
        using KampKlarClient client = Client([Cookie]);
        using KampKlarStore store = Value(KampKlarStore.Open(_path, new FixedTime()));
        _ = Value(await new KampKlarSync(client, store, new FixedTime()).SyncChildAsync(Bea, CancellationToken.None)); // counts aren't tested here
    }

    private KampKlarClient Client(IEnumerable<SessionCookie> cookies) => new(new CookieContainer(), cookies, _ => new FakeHandler(Answer), new FixedTime());

    // The sample pages; a reply posted to the activity tab takes, so its button is gone from then on.
    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        _requests++;
        string path = request.RequestUri!.AbsolutePath;
        if (_loggedOut)
        {
            return Redirect("/login.aspx");
        }

        switch (request.Method.Method, path)
        {
            case ("POST", "/MyTeam/MyTeams.aspx"):
                return Redirect("/MyTeam/PlayerTeam.aspx");
            case ("POST", "/MyTeam/PlayerActivity.aspx"):
                _replies.Add(Form(request.Content!.ReadAsStringAsync().Result));
                return Html(ActivityPage());
            case ("GET", "/MyTeam/PlayerActivity.aspx"):
                return Html(ActivityPage());
            case ("GET", _):
                return Html(Sample(Path.GetFileNameWithoutExtension(path) + ".html"));
            default:
                throw new AssertionException($"Unexpected {request.Method} {path}");
        }
    }

    private string ActivityPage()
    {
        string page = Sample("PlayerActivity.html");
        if (_noButtons)
        {
            return Regex.Replace(page, "<button.*?</button>", "");
        }

        foreach (Dictionary<string, string> reply in _replies)
        {
            string index = Regex.Match(reply["__EVENTTARGET"], @"\$ctl0(\d)\$btn").Groups[1].Value;
            page = Regex.Replace(page, $"<button[^>]*btn_{index}\".*?</button>", "");
        }

        return page;
    }

    private static string Sample(string name) => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", name));

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(location, UriKind.Relative) } };

    private static Dictionary<string, string> Form(string body) => body.Split('&').Select(pair => pair.Split('=', 2))
        .ToDictionary(pair => Uri.UnescapeDataString(pair[0].Replace('+', ' ')), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));

    private List<string> Sql(string sql)
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static string Text(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    }
}
