using Microsoft.Playwright;

namespace Aula.Client.Login.Tests;

[TestFixture]
public class BrowserLoginTests
{
    [TestCase("https://www.aula.dk/portal/#/overblik", true)]
    [TestCase("https://www.aula.dk/portal/", true)]
    [TestCase("https://www.aula.dk/portal/#/login", false)]
    [TestCase("https://login.aula.dk/simplesaml/module.php/core/loginuserpass", false)]
    [TestCase("https://mitid.dk/", false)]
    public void LooksLoggedIn_OnlyForThePortalOutsideTheLoginFlow(string url, bool expected) =>
        Assert.That(BrowserLogin.LooksLoggedIn(url), Is.EqualTo(expected));

    [Test]
    public void FromBrowser_CopiesEveryField()
    {
        BrowserContextCookiesResult browserCookie = new()
        {
            Name = "session",
            Value = "abc",
            Domain = ".aula.dk",
            Path = "/",
            Expires = 1_900_000_000,
            Secure = true,
            HttpOnly = true,
        };

        SavedCookie saved = BrowserLogin.FromBrowser(browserCookie);

        Assert.That(saved, Is.EqualTo(new SavedCookie("session", "abc", ".aula.dk", "/", 1_900_000_000, Secure: true, HttpOnly: true)));
    }
}
