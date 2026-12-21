using System.Net;
using Family.Core;

namespace KampKlar.Client.Tests;

[TestFixture]
public class KampKlarClientTests
{
    private static readonly SessionCookie Cookie = new("ASP.NET_SessionId", "abc", "mit.dbu.dk", "/", -1, Secure: true, HttpOnly: true);

    [Test]
    public async Task CheckSession_TeamPageAnswers_ReturnsTheCookiesToSave()
    {
        List<HttpRequestMessage> requests = [];
        using KampKlarClient client = Client(request =>
        {
            requests.Add(request);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        Result<List<SessionCookie>> result = await client.CheckSessionAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(requests.Single().RequestUri!.AbsoluteUri, Is.EqualTo("https://mit.dbu.dk/MyTeam/MyTeams.aspx"));
            Assert.That(Cookies(result), Is.EqualTo(new[] { Cookie }));
        });
    }

    [TestCase("https://mit.dbu.dk/login.aspx?ReturnUrl=%2fMyTeam%2fMyTeams.aspx", "kampklar.not_logged_in")]
    [TestCase("/Login.aspx", "kampklar.not_logged_in")]
    [TestCase("https://mit.dbu.dk/maintenance.aspx", "kampklar.unexpected_response")]
    public async Task CheckSession_Redirected_SaysWhy(string location, string code)
    {
        using KampKlarClient client = Client(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
        });

        Assert.That(ErrorCode(await client.CheckSessionAsync(CancellationToken.None)), Is.EqualTo(code));
    }

    [Test]
    public async Task CheckSession_ServerError_ReturnsRequestFailed()
    {
        using KampKlarClient client = Client(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        Assert.That(ErrorCode(await client.CheckSessionAsync(CancellationToken.None)), Is.EqualTo("kampklar.request_failed"));
    }

    [Test]
    public async Task CheckSession_NoNetwork_ReturnsNetwork()
    {
        using KampKlarClient client = Client(_ => throw new HttpRequestException("offline"));

        Assert.That(ErrorCode(await client.CheckSessionAsync(CancellationToken.None)), Is.EqualTo("kampklar.network"));
    }

    [Test]
    public async Task ListChildren_ReadsTheChooser()
    {
        using KampKlarClient client = Client(_ => Html(PagesTests.Sample("MyTeams.html")));

        Result<List<Child>> result = await client.ListChildrenAsync(CancellationToken.None);

        Assert.That(result switch
        {
            List<Child> children => string.Join(", ", children.Select(child => child.Name)),
            Error error => error.Code,
        }, Is.EqualTo("Alma Eksempel, Bea Eksempel"));
    }

    [Test]
    public async Task GetTeamPage_PostsTheChildsLinkBackAndReadsTheTeamPage()
    {
        List<(HttpMethod Method, string Url, string Body)> requests = [];
        using KampKlarClient client = Client(request =>
        {
            string body = request.Content?.ReadAsStringAsync().Result ?? "";
            requests.Add((request.Method, request.RequestUri!.AbsoluteUri, body));
            return (request.Method.Method, request.RequestUri.AbsolutePath) switch
            {
                ("POST", "/MyTeam/MyTeams.aspx") => Redirect("/MyTeam/PlayerTeam.aspx"),
                ("GET", "/MyTeam/PlayerTeam.aspx") => Html(PagesTests.Sample("PlayerTeam.html")),
                ("GET", "/MyTeam/MyTeams.aspx") => Html(PagesTests.Sample("MyTeams.html")),
                (string method, string path) => throw new AssertionException($"Unexpected {method} {path}"),
            };
        });
        Child child = new("Bea Eksempel", "U10 Piger", "Eksempel IF", "ctl00$cphMain$rgPlayerContact$ctl00$ctl06$ctl00");

        Result<TeamPage> result = await client.GetTeamPageAsync(child, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result switch
            {
                TeamPage team => $"{team.Team}: {team.Activities.Count}",
                Error error => error.Code,
            }, Is.EqualTo("U10 Piger: 4"));
            Assert.That(requests.Select(request => $"{request.Method} {request.Url}"), Is.EqualTo(new[]
            {
                "GET https://mit.dbu.dk/MyTeam/MyTeams.aspx",
                "POST https://mit.dbu.dk/MyTeam/MyTeams.aspx",
                "GET https://mit.dbu.dk/MyTeam/PlayerTeam.aspx",
            }));
            Assert.That(Uri.UnescapeDataString(requests[1].Body.Replace('+', ' ')), Does.Contain("__EVENTTARGET=ctl00$cphMain$rgPlayerContact$ctl00$ctl06$ctl00"));
            Assert.That(requests[1].Body, Does.Contain("__VIEWSTATE=fake-view-state"));
        });
    }

    [Test]
    public async Task GetTeamPage_SessionEndsOnTheWay_ReturnsNotLoggedIn()
    {
        using KampKlarClient client = Client(request => request.Method == HttpMethod.Post
            ? Redirect("/login.aspx?ReturnUrl=%2fMyTeam%2fMyTeams.aspx")
            : Html(PagesTests.Sample("MyTeams.html")));

        Result<TeamPage> result = await client.GetTeamPageAsync(new Child("A", "B", "C", "target"), CancellationToken.None);

        Assert.That(result switch
        {
            Error error => error.Code,
            TeamPage => "a team page",
        }, Is.EqualTo("kampklar.not_logged_in"));
    }

    [Test]
    public async Task GetActivityDetails_SelectsTheChildThenReadsBothTabs()
    {
        List<string> requests = [];
        using KampKlarClient client = Client(request =>
        {
            requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            return (request.Method.Method, request.RequestUri.AbsolutePath) switch
            {
                ("POST", "/MyTeam/MyTeams.aspx") => Redirect("/MyTeam/PlayerTeam.aspx"),
                ("GET", "/MyTeam/MyTeams.aspx") => Html(PagesTests.Sample("MyTeams.html")),
                ("GET", "/MyTeam/PlayerTeam.aspx") => Html(PagesTests.Sample("PlayerTeam.html")),
                ("GET", "/MyTeam/PlayerActivity.aspx") => Html(PagesTests.Sample("PlayerActivity.html")),
                ("GET", "/MyTeam/PlayerActivityParticipants.aspx") => Html(PagesTests.Sample("PlayerActivityParticipants.html")),
                (string method, string path) => throw new AssertionException($"Unexpected {method} {path}"),
            };
        });
        Child child = new("Bea Eksempel", "U10 Piger", "Eksempel IF", "ctl00$cphMain$rgPlayerContact$ctl00$ctl06$ctl00");

        Result<ActivityDetails> result = await client.GetActivityDetailsAsync(child, 1000001, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result switch
            {
                ActivityDetails details => $"{string.Join("/", details.Replies)}, {details.Participants.Count} people",
                Error error => error.Code,
            }, Is.EqualTo("Frameld/Til rådighed, 5 people"));
            Assert.That(requests, Is.EqualTo(new[]
            {
                "GET /MyTeam/MyTeams.aspx",
                "POST /MyTeam/MyTeams.aspx",
                "GET /MyTeam/PlayerTeam.aspx",
                "GET /MyTeam/PlayerActivity.aspx?activityid=1000001",
                "GET /MyTeam/PlayerActivityParticipants.aspx?activityid=1000001",
            }));
        });
    }

    [Test]
    public async Task Reply_PostsTheButtonWithTheCommentThenReadsItBack()
    {
        Dictionary<string, string> posted = [];
        using KampKlarClient client = ReplyClient(form => posted = form, answered: true);

        Result<ActivityDetails> result = await client.ReplyAsync(Bea, 1000001, "Til rådighed", " Kommer lidt senere ", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result switch
            {
                ActivityDetails details => string.Join("/", details.Replies),
                Error error => error.Code,
            }, Is.EqualTo("Frameld"));
            Assert.That(posted["__EVENTTARGET"], Is.EqualTo("ctl00$cphMain$rptStatusButton$ctl01$btn"));
            Assert.That(posted["__VIEWSTATE"], Is.EqualTo("fake-view-state"));
            Assert.That(posted["ctl00$cphMain$rtbComment"], Is.EqualTo("Kommer lidt senere"));
            Assert.That(posted["ctl00_cphMain_rtbComment_ClientState"], Does.Contain("\"validationText\":\"Kommer lidt senere\""));
            Assert.That(posted["ctl00$cphMain$cbPrivateComment"], Is.EqualTo("on"));
        });
    }

    [Test]
    public async Task Reply_WithoutComment_SendsAnEmptyCommentNotThePlaceholder()
    {
        Dictionary<string, string> posted = [];
        using KampKlarClient client = ReplyClient(form => posted = form, answered: true);

        _ = await client.ReplyAsync(Bea, 1000001, "Til rådighed", null, CancellationToken.None); // the form is what is tested

        Assert.That(posted["ctl00$cphMain$rtbComment"], Is.Empty);
    }

    [Test]
    public async Task Reply_StillOfferedAfterwards_IsNotConfirmed()
    {
        using KampKlarClient client = ReplyClient(_ => { }, answered: false);

        Result<ActivityDetails> result = await client.ReplyAsync(Bea, 1000001, "Til rådighed", null, CancellationToken.None);

        Assert.That(result switch
        {
            Error error => error.Code,
            ActivityDetails => "confirmed",
        }, Is.EqualTo("kampklar.reply_not_confirmed"));
    }

    [Test]
    public async Task Reply_NotOffered_PostsNothing()
    {
        bool postedReply = false;
        using KampKlarClient client = ReplyClient(_ => postedReply = true, answered: false);

        Result<ActivityDetails> result = await client.ReplyAsync(Bea, 1000001, "Tilmeld", null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result switch
            {
                Error error => error.Code,
                ActivityDetails => "replied",
            }, Is.EqualTo("kampklar.reply_not_offered"));
            Assert.That(postedReply, Is.False);
        });
    }

    private static readonly Child Bea = new("Bea Eksempel", "U10 Piger", "Eksempel IF", "ctl00$cphMain$rgPlayerContact$ctl00$ctl06$ctl00");

    // mit.dbu.dk with the sample pages. A reply posted to the activity tab is handed to onReply; when answered, the activity
    // tab afterwards no longer offers "Til rådighed", as after a reply that took.
    private static KampKlarClient ReplyClient(Action<Dictionary<string, string>> onReply, bool answered)
    {
        bool replied = false;
        return Client(request =>
        {
            switch (request.Method.Method, request.RequestUri!.AbsolutePath)
            {
                case ("POST", "/MyTeam/MyTeams.aspx"):
                    return Redirect("/MyTeam/PlayerTeam.aspx");
                case ("POST", "/MyTeam/PlayerActivity.aspx"):
                    replied = true;
                    onReply(Form(request.Content!.ReadAsStringAsync().Result));
                    return Html(PagesTests.Sample("PlayerActivity.html"));
                case ("GET", "/MyTeam/PlayerActivity.aspx") when replied && answered:
                    return Html(System.Text.RegularExpressions.Regex.Replace(PagesTests.Sample("PlayerActivity.html"),
                        "<button[^>]*btn_1.*?</button>", ""));
                case ("GET", string path):
                    return Html(PagesTests.Sample(Path.GetFileNameWithoutExtension(path) + ".html"));
                default:
                    throw new AssertionException($"Unexpected {request.Method} {request.RequestUri.AbsolutePath}");
            }
        });
    }

    private static Dictionary<string, string> Form(string body) => body.Split('&').Select(pair => pair.Split('=', 2))
        .ToDictionary(pair => Uri.UnescapeDataString(pair[0].Replace('+', ' ')), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(location, UriKind.Relative) } };

    private static KampKlarClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new CookieContainer(), [Cookie], _ => new FakeHandler(respond));

    private static List<SessionCookie> Cookies(Result<List<SessionCookie>> result) => result switch
    {
        List<SessionCookie> cookies => cookies,
        Error error => throw new AssertionException($"Expected cookies, got {error.Code}: {error.Message}"),
    };

    private static string ErrorCode(Result<List<SessionCookie>> result) => result switch
    {
        Error error => error.Code,
        List<SessionCookie> => throw new AssertionException("Expected an error, got cookies."),
    };
}
