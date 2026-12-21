using Family.Core;
using Microsoft.Playwright;

namespace Aula.Client.Login;

public sealed record LoginResult(List<SavedCookie> Cookies, int? ApiVersion);

/// <summary>
/// Opens Aula's real login page in a browser. The user logs in with MitID themselves;
/// the program never sees the MitID - it only takes the session cookies afterwards.
/// </summary>
public static class BrowserLogin
{
    private const string StartUrl = "https://www.aula.dk/portal/";

    /// <param name="timeout">How long to wait for the user to finish the MitID login.</param>
    /// <param name="progress">Receives status messages meant for the user, such as "a browser window has opened".</param>
    public static async Task<Result<LoginResult>> LoginAsync(TimeSpan timeout, Action<string>? progress = null)
    {
        try
        {
            return await WaitForLoginAsync(timeout, progress ?? (_ => { }));
        }
        catch (PlaywrightException exception)
        {
            return new Error("aula.login_browser_error", $"Lost contact with the browser: {exception.Message}");
        }
    }

    private static async Task<Result<LoginResult>> WaitForLoginAsync(TimeSpan timeout, Action<string> progress)
    {
        using IPlaywright playwright = await Playwright.CreateAsync();
        await using IBrowser browser = await LaunchAsync(playwright, progress);
        IBrowserContext context = await browser.NewContextAsync(new BrowserNewContextOptions { Locale = "da-DK" });
        IPage page = await context.NewPageAsync();
        _ = await page.GotoAsync(StartUrl);

        progress("A browser window has opened. Log in to Aula as a parent with MitID");
        progress("(enter your MitID username and approve in the MitID app).");
        progress($"Waiting up to {timeout.TotalMinutes:0} minutes...");

        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (page.IsClosed)
            {
                return new Error("aula.login_browser_closed", "The browser window was closed before the login finished.");
            }

            if (!LooksLoggedIn(page.Url))
            {
                continue;
            }

            List<SavedCookie> cookies = (await context.CookiesAsync()).Select(FromBrowser).ToList();
            if (await AcceptedApiVersionAsync(cookies) is int apiVersion)
            {
                progress("Login detected.");
                return new LoginResult(cookies, apiVersion);
            }
        }

        return new Error("aula.login_timeout", $"The Aula login did not finish within {timeout.TotalMinutes:0} minutes.");
    }

    // Kept out of the polling loop: inside a loop the compiler loses track that a Result is never default (false CS8655).
    private static async Task<int?> AcceptedApiVersionAsync(List<SavedCookie> cookies)
    {
        using AulaClient probe = new(cookies);
        return await probe.ConnectAsync() switch
        {
            int apiVersion => apiVersion,
            Error => null, // the login is not finished yet, so keep waiting
        };
    }

    internal static SavedCookie FromBrowser(BrowserContextCookiesResult cookie) =>
        new(cookie.Name, cookie.Value, cookie.Domain, cookie.Path, cookie.Expires, cookie.Secure, cookie.HttpOnly);

    // After login Aula lands on e.g. https://www.aula.dk/portal/#/overblik
    internal static bool LooksLoggedIn(string url) =>
        url.Contains("aula.dk/portal", StringComparison.OrdinalIgnoreCase)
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
