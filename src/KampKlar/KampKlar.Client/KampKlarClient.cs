using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Family.Core;

namespace KampKlar.Client;

/// <summary>
/// Talks to KampKlar's pages on mit.dbu.dk with a saved login session. mit.dbu.dk has no API: it is an ASP.NET
/// WebForms site, so the client reads its pages and posts their forms back. The selected child lives in the
/// server's session, so calls must not run at the same time.
/// </summary>
public sealed class KampKlarClient : IDisposable
{
    internal const string MyTeamsUrl = "https://mit.dbu.dk/MyTeam/MyTeams.aspx";
    internal const string ActivityUrl = "https://mit.dbu.dk/MyTeam/PlayerActivity.aspx";
    internal const string ParticipantsUrl = "https://mit.dbu.dk/MyTeam/PlayerActivityParticipants.aspx";

    private readonly HttpClient _httpClient;
    private readonly CookieContainer _cookies;
    private readonly TimeProvider _timeProvider;

    public KampKlarClient(IEnumerable<SessionCookie> cookies)
        : this(new CookieContainer(), cookies, container => new SocketsHttpHandler { CookieContainer = container, AllowAutoRedirect = false })
    {
    }

    // Tests pass a fake handler, which doesn't use the cookie container, and a fixed time for "today".
    internal KampKlarClient(CookieContainer container, IEnumerable<SessionCookie> cookies, Func<CookieContainer, HttpMessageHandler> handler,
        TimeProvider? timeProvider = null)
    {
        _cookies = container;
        foreach (SessionCookie cookie in cookies)
        {
            _cookies.Add(cookie.ToNet());
        }

        _httpClient = new HttpClient(handler(container)) { Timeout = TimeSpan.FromSeconds(30) };
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Checks that mit.dbu.dk accepts the session: the team page answers instead of sending us to the login page.
    /// Returns the session's cookies, which mit.dbu.dk may have refreshed, to save.
    /// </summary>
    public async Task<Result<List<SessionCookie>>> CheckSessionAsync(CancellationToken cancellationToken) =>
        await GetAsync(MyTeamsUrl, cancellationToken) switch
        {
            Error error => error,
            string => ExportCookies(),
        };

    /// <summary>The children the logged-in parent is contact person for. Teams the user coaches are left out.</summary>
    public async Task<Result<List<Child>>> ListChildrenAsync(CancellationToken cancellationToken) =>
        await GetAsync(MyTeamsUrl, cancellationToken) switch
        {
            Error error => error,
            string html => Pages.Children(Pages.Parse(html)),
        };

    /// <summary>
    /// Opens <paramref name="child"/>'s team page and reads its activities, with the child's own status on each.
    /// </summary>
    public async Task<Result<TeamPage>> GetTeamPageAsync(Child child, CancellationToken cancellationToken) =>
        await SelectAsync(child, cancellationToken) switch
        {
            Error error => error,
            string html => Pages.Team(Pages.Parse(html), DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime)),
        };

    /// <summary>
    /// Reads activity <paramref name="activityId"/>'s own pages as <paramref name="child"/>: the replies the child can
    /// give now, and who has which status.
    /// </summary>
    public async Task<Result<ActivityDetails>> GetActivityDetailsAsync(Child child, long activityId, CancellationToken cancellationToken) =>
        await SelectAsync(child, cancellationToken) switch
        {
            Error error => error,
            string => await DetailsAsSelectedAsync(child, activityId, cancellationToken),
        };

    /// <summary>
    /// Reads <paramref name="child"/>'s team page and every listed activity's details, selecting the child once.
    /// Two requests per activity; the first error stops it.
    /// </summary>
    public async Task<Result<ChildActivities>> GetChildActivitiesAsync(Child child, CancellationToken cancellationToken) =>
        await GetTeamPageAsync(child, cancellationToken) switch
        {
            Error error => error,
            TeamPage team => await DetailsOfAsync(child, team.Activities, [], cancellationToken) switch
            {
                Error error => error,
                List<ActivityDetails> details => new ChildActivities(child, team, details),
            },
        };

    /// <summary>
    /// Gives <paramref name="reply"/> ("Tilmeld", "Frameld", "Til rådighed", as offered in
    /// <see cref="ActivityDetails.Replies"/>) on activity <paramref name="activityId"/> as <paramref name="child"/>, with an
    /// optional comment that only the coaches see. This changes the child's sign-up and the coaches see it.
    /// Reads the activity back and returns it; fails if the reply is still offered afterwards, as then it didn't take.
    /// </summary>
    public async Task<Result<ActivityDetails>> ReplyAsync(Child child, long activityId, string reply, string? comment,
        CancellationToken cancellationToken) =>
        await SelectAsync(child, cancellationToken) switch
        {
            Error error => error,
            string => await GetAsync($"{ActivityUrl}?activityid={activityId}", cancellationToken) switch
            {
                Error error => error,
                string html => await ReplyOnPageAsync(child, activityId, reply, comment, Pages.Parse(html), cancellationToken),
            },
        };

    public List<SessionCookie> ExportCookies() => [.. _cookies.GetAllCookies().Select(SessionCookie.FromNet)];

    public void Dispose() => _httpClient.Dispose();

    // One at a time, as the child is selected in mit.dbu.dk's session. Recursive rather than a loop, where the
    // compiler loses track that a Result is never default (false CS8655).
    private async Task<Result<List<ActivityDetails>>> DetailsOfAsync(Child child, List<Activity> activities, List<ActivityDetails> read,
        CancellationToken cancellationToken) =>
        activities switch
        {
            [] => read,
            [Activity first, .. List<Activity> rest] => await DetailsAsSelectedAsync(child, first.Id, cancellationToken) switch
            {
                Error error => error,
                ActivityDetails details => await DetailsOfAsync(child, rest, [.. read, details], cancellationToken),
            },
        };

    private async Task<Result<ActivityDetails>> DetailsAsSelectedAsync(Child child, long activityId, CancellationToken cancellationToken) =>
        await GetAsync($"{ActivityUrl}?activityid={activityId}", cancellationToken) switch
        {
            Error error => error,
            string activity => await GetAsync($"{ParticipantsUrl}?activityid={activityId}", cancellationToken) switch
            {
                Error error => error,
                string participants => Pages.Details(activityId, child, Pages.Parse(activity), Pages.Parse(participants)),
            },
        };

    private async Task<Result<ActivityDetails>> ReplyOnPageAsync(Child child, long activityId, string reply, string? comment, IDocument page,
        CancellationToken cancellationToken) =>
        Pages.ReplyTarget(activityId, child, page, reply) switch
        {
            Error error => error,
            string target => await PostBackAsync($"{ActivityUrl}?activityid={activityId}", page, target, cancellationToken, CommentFields(comment)) switch
            {
                Error error => error,
                string => await DetailsAsSelectedAsync(child, activityId, cancellationToken) switch
                {
                    Error error => error,
                    ActivityDetails details when details.Replies.Contains(reply) => new Error("kampklar.reply_not_confirmed",
                        $"mit.dbu.dk took the \"{reply}\" reply on activity {activityId}, but still offers it, so it didn't change. Check KampKlar."),
                    ActivityDetails details => details,
                },
            },
        };

    // The comment box is a Telerik text box: its text goes both in the textarea and in its JSON client state. Without a
    // comment both stay empty, or the box's placeholder "Evt. kommentar" could be sent. "Kun til trænerteam" stays ticked,
    // as the page has it.
    private static Dictionary<string, string> CommentFields(string? comment)
    {
        string text = comment?.Trim() ?? "";
        return new()
        {
            ["ctl00$cphMain$rtbComment"] = text,
            ["ctl00_cphMain_rtbComment_ClientState"] = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["enabled"] = true,
                ["emptyMessage"] = "Evt. kommentar",
                ["validationText"] = text,
                ["valueAsString"] = text,
                ["lastSetTextBoxValue"] = text,
            }),
            ["ctl00$cphMain$cbPrivateComment"] = "on",
        };
    }

    // Opens the child's team page; mit.dbu.dk then shows every page as that child until another is selected.
    private async Task<Result<string>> SelectAsync(Child child, CancellationToken cancellationToken) =>
        await GetAsync(MyTeamsUrl, cancellationToken) switch
        {
            Error error => error,
            string chooser => await PostBackAsync(MyTeamsUrl, Pages.Parse(chooser), child.SelectTarget, cancellationToken),
        };

    private Task<Result<string>> GetAsync(string url, CancellationToken cancellationToken) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, url), redirectsLeft: 2, cancellationToken);

    // Clicks a WebForms link: posts the page's form back with the link's target. The answer usually redirects.
    // Other fields of the form, such as a comment, go in extraFields.
    private Task<Result<string>> PostBackAsync(string url, IDocument page, string target, CancellationToken cancellationToken,
        Dictionary<string, string>? extraFields = null)
    {
        Dictionary<string, string> fields = Pages.HiddenFields(page);
        foreach ((string name, string value) in extraFields ?? [])
        {
            fields[name] = value;
        }

        fields["__EVENTTARGET"] = target;
        fields["__EVENTARGUMENT"] = "";
        return SendAsync(new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) }, redirectsLeft: 2,
            cancellationToken);
    }

    // Returns the page's HTML. Redirects are followed by hand (with GET), so a redirect to the login page is seen.
    private async Task<Result<string>> SendAsync(HttpRequestMessage request, int redirectsLeft, CancellationToken cancellationToken)
    {
        using HttpRequestMessage owned = request;
        string page = owned.RequestUri!.AbsolutePath;
        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(owned, cancellationToken);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }

            int status = (int)response.StatusCode;
            if (status is < 300 or >= 400)
            {
                return new Error("kampklar.request_failed", $"mit.dbu.dk answered {status} for {page}.");
            }

            Uri? location = response.Headers.Location;
            if (location?.OriginalString.Contains("login", StringComparison.OrdinalIgnoreCase) == true)
            {
                return new Error("kampklar.not_logged_in", "mit.dbu.dk sent us to its login page: the session has ended.");
            }

            return location is null || redirectsLeft == 0
                ? new Error("kampklar.unexpected_response", $"mit.dbu.dk redirected {page} to {location}.")
                : await SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(owned.RequestUri, location)), redirectsLeft - 1,
                    cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            return new Error("kampklar.network", $"Could not reach mit.dbu.dk: {exception.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Error("kampklar.network", $"mit.dbu.dk did not answer {page} in time.");
        }
    }
}
