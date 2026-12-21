using Family.Core;
using Microsoft.Playwright;

namespace KampKlar.Client.Tests;

[TestFixture]
public class SessionTests
{
    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("kampklar-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void Save_ThenLoad_GivesTheSameSessionInAFileOnlyTheUserCanRead()
    {
        SessionStore store = new(Path.Combine(_folder, ".kampklar-session.json"));
        KampKlarSession session = new(new DateTimeOffset(2026, 12, 4, 20, 0, 0, TimeSpan.FromHours(1)),
            [new SessionCookie("auth", "secret", ".dbu.dk", "/", 1_900_000_000, Secure: true, HttpOnly: true)]);

        _ = Value(store.Save(session));
        KampKlarSession loaded = Value(store.Load());

        Assert.Multiple(() =>
        {
            Assert.That(loaded.LoggedInAt, Is.EqualTo(session.LoggedInAt));
            Assert.That(loaded.Cookies, Is.EqualTo(session.Cookies));
            if (!OperatingSystem.IsWindows())
            {
                Assert.That(File.GetUnixFileMode(store.Path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            }
        });
    }

    [TestCase(null)]
    [TestCase("not json")]
    [TestCase("""{ "loggedInAt": "2026-12-04T20:00:00+01:00" }""")]
    public void Load_MissingOrBrokenFile_AsksForALogin(string? content)
    {
        string path = Path.Combine(_folder, ".kampklar-session.json");
        if (content is not null)
        {
            File.WriteAllText(path, content);
        }

        Assert.That(new SessionStore(path).Load() switch
        {
            Error error => error.Code,
            KampKlarSession => "a session",
        }, Is.EqualTo("kampklar.no_session"));
    }

    [TestCase("https://mit.dbu.dk/default.aspx", true)]
    [TestCase("https://mit.dbu.dk/MyTeam/MyTeams.aspx", true)]
    [TestCase("https://mit.dbu.dk/login.aspx?ReturnUrl=%2Fdefault.aspx", false)]
    [TestCase("https://www.dbu.dk/login", false)]
    [TestCase("about:blank", false)]
    public void LooksLoggedIn_OnlyOnMitDbuOutsideTheLoginPage(string url, bool expected) =>
        Assert.That(BrowserLogin.LooksLoggedIn(url), Is.EqualTo(expected));

    [Test]
    public void FromBrowser_CopiesEveryField()
    {
        BrowserContextCookiesResult browserCookie = new()
        {
            Name = "auth",
            Value = "abc",
            Domain = ".dbu.dk",
            Path = "/",
            Expires = 1_900_000_000,
            Secure = true,
            HttpOnly = true,
        };

        Assert.That(BrowserLogin.FromBrowser(browserCookie),
            Is.EqualTo(new SessionCookie("auth", "abc", ".dbu.dk", "/", 1_900_000_000, Secure: true, HttpOnly: true)));
    }

    private static KampKlarSession Value(Result<KampKlarSession> result) => result switch
    {
        KampKlarSession session => session,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };
}
