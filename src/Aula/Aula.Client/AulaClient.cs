using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Family.Core;

namespace Aula.Client;

/// <summary>
/// Calls the same internal JSON API the Aula web app uses, with the session cookies from a MitID login.
/// Unofficial: Aula has no public API for parent apps, and the API can change without notice.
/// </summary>
public sealed class AulaClient : IDisposable
{
    private const string ApiRoot = "https://www.aula.dk/api/";

    // Aula bumps its internal API version now and then; outdated versions answer 410 Gone.
    // We start low and walk upwards until a version answers.
    private const int FirstVersionToTry = 19;
    private const int VersionsToTry = 30;

    // Aula's CSRF protection: POST requests must echo this cookie's value in a "csrfp-token" header.
    private const string CsrfCookie = "Csrfp-Token";

    /// <summary>Default gap between requests: polite to Aula, and a full sync is only a few dozen calls.</summary>
    public static readonly TimeSpan DefaultRequestGap = TimeSpan.FromSeconds(1);

    private readonly CookieContainer _jar = new();
    private readonly HttpClient _httpClient;
    private readonly JsonSerializerOptions _serializerOptions;

    public int? ApiVersion { get; private set; }
    public int SkippedCookies { get; }

    /// <param name="cookies"></param>

    /// <param name="apiVersion"></param>    /// <param name="serializerOptions">How responses are read into models. Defaults to the lenient
    /// <see cref="JsonSerializerOptions.Web"/>; structure tests pass strict options.</param>
    /// <param name="requestGap">Minimum time between the starts of two requests. Defaults to <see cref="DefaultRequestGap"/>.</param>
    public AulaClient(IEnumerable<SavedCookie> cookies, int? apiVersion = null, JsonSerializerOptions? serializerOptions = null,
        TimeSpan? requestGap = null)
    {
        _serializerOptions = serializerOptions ?? JsonSerializerOptions.Web;
        SkippedCookies = AddCookies(cookies);

        // One long-lived HttpClient with its own CookieContainer (IHttpClientFactory would lose the cookies).
        _httpClient = CreateHttpClient(new SocketsHttpHandler
        {
            CookieContainer = _jar,
            UseCookies = true,
            AllowAutoRedirect = false, // a redirect to the login page means the session is gone
            AutomaticDecompression = DecompressionMethods.All,
        }, requestGap ?? DefaultRequestGap);
        ApiVersion = apiVersion;
    }

    // Tests pass a fake handler instead of talking to Aula, and no gap unless they test it.
    // Cookies only fill the jar the CSRF token is read from; the fake handler doesn't send them.
    internal AulaClient(HttpMessageHandler handler, int? apiVersion = null, JsonSerializerOptions? serializerOptions = null,
        TimeSpan requestGap = default, IEnumerable<SavedCookie>? cookies = null)
    {
        _serializerOptions = serializerOptions ?? JsonSerializerOptions.Web;
        SkippedCookies = AddCookies(cookies ?? []);
        _httpClient = CreateHttpClient(handler, requestGap);
        ApiVersion = apiVersion;
    }

    /// <summary>Checks that the session works and finds the current API version, which it returns and remembers.</summary>
    public async Task<Result<int>> ConnectAsync(CancellationToken cancellationToken = default)
    {
        IEnumerable<int> candidates = ApiVersion is { } known
            ? Enumerable.Range(known, 6)
            : Enumerable.Range(FirstVersionToTry, VersionsToTry);

        try
        {
            foreach (int version in candidates)
            {
                using HttpResponseMessage response = await _httpClient.GetAsync($"{ApiRoot}v{version}/?method=profiles.getProfilesByLogin", cancellationToken);
                int status = (int)response.StatusCode;
                if (status is 410 or 404)
                {
                    continue; // wrong API version, try the next one
                }

                if (status != 200)
                {
                    // 401/403/302: Aula sends the browser to the login page
                    return new Error("aula.not_logged_in", $"Aula did not accept the session (HTTP {status}).");
                }

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                return ParseResponse(body) switch
                {
                    JsonElement => UseVersion(version),
                    Error error => new Error("aula.not_logged_in", $"Aula did not accept the session. {error.Message}"),
                };
            }
        }
        catch (HttpRequestException exception)
        {
            return new Error("aula.network", $"Could not reach Aula: {exception.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Error("aula.network", "Aula did not answer in time.");
        }

        return new Error("aula.no_api_version", $"No Aula API version between v{candidates.First()} and v{candidates.Last()} answered.");
    }

    public async Task<Result<JsonElement>> GetAsync(string method, params (string Key, string Value)[] query)
    {
        if (ApiVersion is null)
        {
            return new Error("aula.not_connected", "Call ConnectAsync before calling the API.");
        }

        string url = $"{ApiRoot}v{ApiVersion}/?method={Uri.EscapeDataString(method)}"
                  + string.Concat(query.Select(parameter => $"&{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}"));
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        return await SendAsync(request, method);
    }

    /// <summary>
    /// Calls an API method that Aula only accepts as POST, with <paramref name="body"/> as JSON. Aula wants the
    /// session's CSRF token in a header on every POST; it comes from the <c>Csrfp-Token</c> cookie.
    /// </summary>
    public async Task<Result<JsonElement>> PostAsync(string method, object body)
    {
        if (ApiVersion is null)
        {
            return new Error("aula.not_connected", "Call ConnectAsync before calling the API.");
        }

        if (_jar.GetCookies(new Uri(ApiRoot))[CsrfCookie] is not { } csrf)
        {
            return new Error("aula.no_csrf_token", $"{method}: the session has no {CsrfCookie} cookie, which Aula wants on POST requests.");
        }

        using HttpRequestMessage request = new(HttpMethod.Post, $"{ApiRoot}v{ApiVersion}/?method={Uri.EscapeDataString(method)}")
        {
            Content = new StringContent(JsonSerializer.Serialize(body, _serializerOptions), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("csrfp-token", csrf.Value);
        return await SendAsync(request, method);
    }

    // Sends a GET or POST and reads Aula's { status, data } envelope.
    private async Task<Result<JsonElement>> SendAsync(HttpRequestMessage request, string method)
    {
        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            if ((int)response.StatusCode != 200)
            {
                return new Error("aula.http_error", $"{method}: HTTP {(int)response.StatusCode}. {Shorten(body)}");
            }

            return ParseResponse(body) switch
            {
                JsonElement data => data,
                Error error => error with { Message = $"{method}: {error.Message}" },
            };
        }
        catch (HttpRequestException exception)
        {
            return new Error("aula.network", $"{method}: could not reach Aula: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            return new Error("aula.network", $"{method}: Aula did not answer in time.");
        }
    }

    /// <summary>Calls the API and reads the response's data into <typeparamref name="T"/>.</summary>
    public async Task<Result<T>> GetAsync<T>(string method, params (string Key, string Value)[] query) where T : notnull =>
        await GetAsync(method, query) switch
        {
            Error error => error,
            JsonElement data => Deserialize<T>(data, method),
        };

    /// <summary>The logged-in user's profiles, each with its children.</summary>
    public async Task<Result<List<Profile>>> GetProfilesAsync() =>
        await GetAsync<ProfilesByLogin>("profiles.getProfilesByLogin") switch
        {
            Error error => error,
            ProfilesByLogin data => data.Profiles,
        };

    /// <summary>Switches the session to the parent (guardian) role, as the Aula web app does, and returns that context.</summary>
    public Task<Result<ProfileContext>> GetGuardianContextAsync() =>
        GetAsync<ProfileContext>("profiles.getProfileContext", ("portalrole", "guardian"));

    /// <summary>One page of message threads, newest first. Page 0 is the newest.</summary>
    public async Task<Result<ThreadsPage>> GetThreadsAsync(int page = 0) =>
        await GetThreadsJsonAsync(page) switch
        {
            Error error => error,
            JsonElement data => Deserialize<ThreadsPage>(data, "messaging.getThreads"),
        };

    /// <summary>The raw JSON of <see cref="GetThreadsAsync"/>, for storing threads as Aula sent them.</summary>
    public Task<Result<JsonElement>> GetThreadsJsonAsync(int page = 0) =>
        GetAsync("messaging.getThreads",
            ("sortOn", "date"), ("orderDirection", "desc"), ("page", page.ToString(CultureInfo.InvariantCulture)));

    /// <summary>One page of the messages in a thread. Page 0 is the newest.</summary>
    public async Task<Result<MessagesPage>> GetMessagesForThreadAsync(int threadId, int page = 0) =>
        await GetMessagesForThreadJsonAsync(threadId, page) switch
        {
            Error error => error,
            JsonElement data => Deserialize<MessagesPage>(data, "messaging.getMessagesForThread"),
        };

    /// <summary>The raw JSON of <see cref="GetMessagesForThreadAsync"/>, for storing messages as Aula sent them.</summary>
    public Task<Result<JsonElement>> GetMessagesForThreadJsonAsync(int threadId, int page = 0) =>
        GetAsync("messaging.getMessagesForThread",
            ("threadId", threadId.ToString(CultureInfo.InvariantCulture)), ("page", page.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// One page of posts for the given institution profiles (the guardian's and the children's), newest first.
    /// <paramref name="index"/> is the number of posts to skip.
    /// </summary>
    public async Task<Result<PostsPage>> GetPostsAsync(IReadOnlyList<int> institutionProfileIds, int index = 0, int limit = 10) =>
        await GetPostsJsonAsync(institutionProfileIds, index, limit) switch
        {
            Error error => error,
            JsonElement data => Deserialize<PostsPage>(data, "posts.getAllPosts"),
        };

    /// <summary>The raw JSON of <see cref="GetPostsAsync"/>, for storing posts as Aula sent them.</summary>
    public Task<Result<JsonElement>> GetPostsJsonAsync(IReadOnlyList<int> institutionProfileIds, int index = 0, int limit = 10) =>
        GetAsync("posts.getAllPosts", PostsQuery(institutionProfileIds, index, limit));

    /// <summary>The query <see cref="GetPostsAsync"/> sends; structure tests fetch the raw response with it.</summary>
    internal static (string Key, string Value)[] PostsQuery(IReadOnlyList<int> institutionProfileIds, int index = 0, int limit = 10) =>
    [
        ("parent", "profile"),
        ("index", index.ToString(CultureInfo.InvariantCulture)),
        ("limit", limit.ToString(CultureInfo.InvariantCulture)),
        .. institutionProfileIds.Select(id => ("institutionProfileIds[]", id.ToString(CultureInfo.InvariantCulture))),
    ];

    /// <summary>
    /// A token Aula issues for a third-party widget, such as "0029" (MinUddannelse weekly letters). The widget's
    /// supplier takes it as a Bearer token. It grants access to the family's data, so never log it.
    /// </summary>
    public async Task<Result<string>> GetAulaTokenAsync(string widgetId) =>
        await GetAsync("aulaToken.getAulaToken", ("widgetId", widgetId)) switch
        {
            Error error => error,
            JsonElement { ValueKind: JsonValueKind.String } token => token.GetString()!,
            JsonElement => new Error("aula.unexpected_response", $"aulaToken.getAulaToken: widget {widgetId} got no token string."),
        };

    /// <summary>Today's presence overview for each of the given children (their institution profile ids).</summary>
    public async Task<Result<List<DailyOverview>>> GetDailyOverviewAsync(IReadOnlyList<int> childIds) =>
        await GetDailyOverviewJsonAsync(childIds) switch
        {
            Error error => error,
            JsonElement data => Deserialize<List<DailyOverview>>(data, "presence.getDailyOverview"),
        };

    /// <summary>The raw JSON of <see cref="GetDailyOverviewAsync"/>, for storing overviews as Aula sent them.</summary>
    public Task<Result<JsonElement>> GetDailyOverviewJsonAsync(IReadOnlyList<int> childIds) =>
        GetAsync("presence.getDailyOverview", DailyOverviewQuery(childIds));

    /// <summary>The query <see cref="GetDailyOverviewAsync"/> sends; structure tests fetch the raw response with it.</summary>
    internal static (string Key, string Value)[] DailyOverviewQuery(IReadOnlyList<int> childIds) =>
        [.. childIds.Select(id => ("childIds[]", id.ToString(CultureInfo.InvariantCulture)))];

    /// <summary>The longest range, in days, Aula answers in one calendar request; a longer one gets HTTP 403.</summary>
    public const int MaxCalendarDays = 31;

    private const string CalendarMethod = "calendar.getEventsByProfileIdsAndResourceIds";

    // Aula's calendar takes Danish local times, as its web app sends them.
    private static readonly TimeZoneInfo AulaTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    /// <summary>
    /// The calendar events from the start of <paramref name="from"/> to the end of <paramref name="to"/> for the given
    /// institution profiles (the guardian's and the children's). At most <see cref="MaxCalendarDays"/> days per call.
    /// </summary>
    public async Task<Result<List<CalendarEvent>>> GetCalendarEventsAsync(IReadOnlyList<int> institutionProfileIds, DateOnly from, DateOnly to) =>
        await GetCalendarEventsJsonAsync(institutionProfileIds, from, to) switch
        {
            Error error => error,
            JsonElement data => Deserialize<List<CalendarEvent>>(data, CalendarMethod),
        };

    /// <summary>The raw JSON of <see cref="GetCalendarEventsAsync"/>, for storing events as Aula sent them.</summary>
    public async Task<Result<JsonElement>> GetCalendarEventsJsonAsync(IReadOnlyList<int> institutionProfileIds, DateOnly from, DateOnly to)
    {
        int days = to.DayNumber - from.DayNumber + 1;
        if (days is < 1 or > MaxCalendarDays)
        {
            return new Error("aula.calendar_range", $"{CalendarMethod}: {from:yyyy-MM-dd} to {to:yyyy-MM-dd} is {days} days; Aula takes 1 to {MaxCalendarDays}.");
        }

        return await PostAsync(CalendarMethod, new
        {
            instProfileIds = institutionProfileIds,
            resourceIds = Array.Empty<int>(),
            start = CalendarTime(from, TimeOnly.MinValue),
            end = CalendarTime(to, new TimeOnly(23, 59, 59, 999)),
        });
    }

    // The web app's format: "2026-12-01 00:00:00.0000+01:00".
    private static string CalendarTime(DateOnly day, TimeOnly time)
    {
        DateTime local = day.ToDateTime(time);
        return new DateTimeOffset(local, AulaTimeZone.GetUtcOffset(local)).ToString("yyyy-MM-dd HH:mm:ss.ffffzzz", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Downloads an attachment's file from its signed link (<see cref="AttachmentFile.Url"/>). Only https links on
    /// aula.dk are fetched, since the link comes from Aula's response and the session's cookies go with the request.
    /// </summary>
    public async Task<Result<byte[]>> DownloadAsync(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps || !(url.Host == "aula.dk" || url.Host.EndsWith(".aula.dk", StringComparison.Ordinal)))
        {
            return new Error("aula.untrusted_download", $"Attachments are only downloaded from aula.dk, not {url.Host}.");
        }

        try
        {
            using HttpResponseMessage response = await _httpClient.GetAsync(url);
            // The link is signed, so it is left out of the message; the status tells an expired link (403) apart.
            return (int)response.StatusCode == 200
                ? await response.Content.ReadAsByteArrayAsync()
                : new Error("aula.download_failed", $"Downloading an attachment from {url.Host}: HTTP {(int)response.StatusCode}.");
        }
        catch (HttpRequestException exception)
        {
            return new Error("aula.network", $"Downloading an attachment: could not reach {url.Host}: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            return new Error("aula.network", $"Downloading an attachment: {url.Host} did not answer in time.");
        }
    }

    public List<SavedCookie> ExportCookies() =>
        _jar.GetAllCookies().Cast<Cookie>().Select(SavedCookie.FromNet).ToList();

    public void Dispose() => _httpClient.Dispose();

    // Aula answers { "status": { "code": 0, "message": "OK" }, "data": ... }
    internal static Result<JsonElement> ParseResponse(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new Error("aula.unexpected_response", $"Expected a JSON object. {Shorten(body)}");
            }

            if (root.TryGetProperty("status", out JsonElement status)
                && status.ValueKind == JsonValueKind.Object
                && status.TryGetProperty("code", out JsonElement code)
                && code.ValueKind == JsonValueKind.Number
                && code.GetInt32() != 0)
            {
                return new Error("aula.unexpected_response", $"Aula answered with status code {code.GetInt32()}. {Shorten(body)}");
            }

            return root.TryGetProperty("data", out JsonElement data) ? data.Clone() : root.Clone();
        }
        catch (JsonException)
        {
            return new Error("aula.unexpected_response", $"The response is not JSON. {Shorten(body)}");
        }
    }

    /// <summary>Reads response data into <typeparamref name="T"/> with this client's serializer options.</summary>
    // A missing required field, a changed type or (with strict options) an unexpected null means Aula changed its API.
    public Result<T> Deserialize<T>(JsonElement data, string method) where T : notnull
    {
        try
        {
            return data.Deserialize<T>(_serializerOptions) switch
            {
                T value => value,
                null => new Error("aula.unexpected_response", $"{method}: the response data is null."),
            };
        }
        catch (JsonException exception)
        {
            return new Error("aula.unexpected_response", $"{method}: the response does not match {typeof(T).Name}. {exception.Message}");
        }
    }

    private int AddCookies(IEnumerable<SavedCookie> cookies)
    {
        int skipped = 0;
        foreach (SavedCookie cookie in cookies)
        {
            try { _jar.Add(cookie.ToNetCookie()); }
            catch (CookieException) { skipped++; }
        }

        return skipped;
    }

    private int UseVersion(int version)
    {
        ApiVersion = version;
        return version;
    }

    private static HttpClient CreateHttpClient(HttpMessageHandler handler, TimeSpan requestGap)
    {
        HttpClient httpClient = new(new ThrottleHandler(requestGap, handler)) { Timeout = TimeSpan.FromSeconds(30) };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Macintosh) AulaPoc/0.1");
        httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return httpClient;
    }

    private static string Shorten(string text) => text.Length > 300 ? text[..300] + "..." : text;
}
