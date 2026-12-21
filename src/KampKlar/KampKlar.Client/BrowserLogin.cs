using Family.Core;
using Microsoft.Playwright;

namespace KampKlar.Client;

/// <summary>
/// Opens Mit DBU's real login page in a browser. The user types the DBU username and password themselves; the
/// program never sees them and only takes the session cookies once mit.dbu.dk accepts them.
/// </summary>
public static class BrowserLogin
{
    private const string StartUrl = "https://mit.dbu.dk/";
    private const string RememberMe = "#cbRemberMe"; // sic: the page's own spelling

    /// <param name="timeout">How long to wait for the user to log in.</param>
    /// <param name="progress">Receives status messages meant for the user, such as "a browser window has opened".</param>
    public static async Task<Result<List<SessionCookie>>> LoginAsync(TimeSpan timeout, Action<string>? progress = null)
    {
        try
        {
            return await WaitForLoginAsync(timeout, progress ?? (_ => { }));
        }
        catch (PlaywrightException exception)
        {
            return new Error("kampklar.login_browser_error", $"Lost contact with the browser: {exception.Message}");
        }
    }

    private static async Task<Result<List<SessionCookie>>> WaitForLoginAsync(TimeSpan timeout, Action<string> progress)
    {
        using IPlaywright playwright = await Playwright.CreateAsync();
        await using IBrowser browser = await LaunchAsync(playwright, progress);
        IBrowserContext context = await browser.NewContextAsync(new BrowserNewContextOptions { Locale = "da-DK" });
        IPage page = await context.NewPageAsync();
        _ = await page.GotoAsync(StartUrl);

        // Without "Husk mig" the login ends within about an hour (seen on 2026-12-04); ticking it is all the program
        // does on the page. Best effort: a missing box only means a shorter login.
        bool remember = await page.Locator(RememberMe).CountAsync() == 1;
        if (remember)
        {
            await page.Locator(RememberMe).CheckAsync();
        }

        progress("A browser window has opened. Log in to Mit DBU with your DBU username and password.");
        progress(remember ? "\"Husk mig\" is ticked, so the login lasts; leave it on." : "Tick \"Husk mig\" if the page offers it, so the login lasts.");
        progress($"Waiting up to {timeout.TotalMinutes:0} minutes...");

        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (page.IsClosed)
            {
                return new Error("kampklar.login_browser_closed", "The browser window was closed before the login finished.");
            }

            // The login page lives on mit.dbu.dk too, so the cookies are only tried once the browser has left it.
            if (!LooksLoggedIn(page.Url))
            {
                continue;
            }

            List<SessionCookie> cookies = [.. (await context.CookiesAsync()).Select(FromBrowser)];
            if (await AcceptedAsync(cookies) is List<SessionCookie> accepted)
            {
                progress("Login detected.");
                return accepted;
            }
        }

        return new Error("kampklar.login_timeout", $"The Mit DBU login did not finish within {timeout.TotalMinutes:0} minutes.");
    }

    // Kept out of the polling loop: inside a loop the compiler loses track that a Result is never default (false CS8655).
    private static async Task<List<SessionCookie>?> AcceptedAsync(List<SessionCookie> cookies)
    {
        using KampKlarClient probe = new(cookies);
        return await probe.CheckSessionAsync(CancellationToken.None) switch
        {
            List<SessionCookie> accepted => accepted,
            Error => null, // not logged in yet, so keep waiting
        };
    }

    internal static SessionCookie FromBrowser(BrowserContextCookiesResult cookie) =>
        new(cookie.Name, cookie.Value, cookie.Domain, cookie.Path, cookie.Expires, cookie.Secure, cookie.HttpOnly);

    // Before login mit.dbu.dk shows https://mit.dbu.dk/login.aspx?ReturnUrl=%2Fdefault.aspx.
    internal static bool LooksLoggedIn(string url) =>
        url.StartsWith("https://mit.dbu.dk/", StringComparison.OrdinalIgnoreCase)
        && !url.Contains("login", StringComparison.OrdinalIgnoreCase);

    // Prefer the installed Google Chrome; otherwise download Playwright's own Chromium once.
    // If that install fails, the second launch throws and LoginAsync reports it as an Error.
    private static async Task<IBrowser> LaunchAsync(IPlaywright playwright, Action<string> progress)
    {
        try
        {
            return await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = false, Channel = "chrome" });
        }
        catch (PlaywrightException)
        {
            progress("Google Chrome was not found. Downloading Playwright's Chromium (one-time)...");
            int exitCode = Microsoft.Playwright.Program.Main(["install", "chromium"]);
            if (exitCode != 0)
            {
                progress($"Installing Chromium failed (exit code {exitCode}).");
            }

            return await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = false });
        }
    }
}
