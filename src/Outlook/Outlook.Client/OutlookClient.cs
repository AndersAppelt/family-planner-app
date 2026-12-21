using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Family.Core;

namespace Outlook.Client;

/// <summary>
/// Reads the signed-in account's calendars through Microsoft Graph, and writes to the assistant's own calendar only.
/// </summary>
public sealed class OutlookClient : IDisposable
{
    public const string AssistantCalendarName = "Familie (assistent)";

    private const string GraphRoot = "https://graph.microsoft.com/v1.0/";

    // Graph is documented, so its answers are read strictly: a missing or null required field is an error.
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerOptions.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly HttpClient _httpClient;
    private readonly Func<CancellationToken, Task<Result<string>>> _getAccessToken;
    private readonly string _timeZone;
    private readonly TimeZoneInfo _clientZone;

    /// <param name="signIn">Gives the access token for each request.</param>
    /// <param name="timeZone">The time zone event times are returned in, usually <see cref="TimeZoneInfo.Local"/>.</param>
    public OutlookClient(OutlookSignIn signIn, TimeZoneInfo timeZone)
        : this(new SocketsHttpHandler(), signIn.GetAccessTokenAsync, timeZone)
    {
    }

    // Tests pass a fake handler and token instead of talking to Graph.
    internal OutlookClient(HttpMessageHandler handler, Func<CancellationToken, Task<Result<string>>> getAccessToken, TimeZoneInfo timeZone)
    {
        _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        _getAccessToken = getAccessToken;
        _clientZone = timeZone;
        // Graph knows Windows time zone names everywhere; macOS and Linux give IANA names such as Europe/Copenhagen.
        _timeZone = TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZone.Id, out string? windowsId) ? windowsId : timeZone.Id;
    }

    /// <summary>Every calendar on the account.</summary>
    public Task<Result<List<Calendar>>> ListCalendarsAsync(CancellationToken cancellationToken) =>
        GetAllAsync<Calendar>($"{GraphRoot}me/calendars?$select=id,name,isDefaultCalendar,canEdit", [], cancellationToken);

    /// <summary>
    /// The events in one calendar that overlap <paramref name="start"/> to <paramref name="end"/>, oldest first.
    /// Recurring events come as one occurrence each. Descriptions come as plain text.
    /// </summary>
    public Task<Result<List<CalendarEvent>>> ListEventsAsync(string calendarId, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        string url = $"{GraphRoot}me/calendars/{Uri.EscapeDataString(calendarId)}/calendarView"
            + $"?startDateTime={Uri.EscapeDataString(start.ToString("o", CultureInfo.InvariantCulture))}"
            + $"&endDateTime={Uri.EscapeDataString(end.ToString("o", CultureInfo.InvariantCulture))}"
            + "&$select=id,subject,start,end,isAllDay,isCancelled,location,type,isReminderOn,reminderMinutesBeforeStart,body&$orderby=start/dateTime&$top=100";
        return GetAllAsync<CalendarEvent>(url, [], cancellationToken);
    }

    /// <summary>
    /// The assistant's own calendar, <see cref="AssistantCalendarName"/>, created when the account has none yet.
    /// It is the only calendar the client writes to.
    /// </summary>
    public async Task<Result<Calendar>> GetAssistantCalendarAsync(CancellationToken cancellationToken) =>
        await ListCalendarsAsync(cancellationToken) switch
        {
            Error error => error,
            List<Calendar> calendars => calendars.FirstOrDefault(calendar => calendar.Name == AssistantCalendarName) is Calendar found
                ? found
                : await SendAsync<Calendar>(HttpMethod.Post, $"{GraphRoot}me/calendars", new { name = AssistantCalendarName },
                    "creating the assistant's calendar", ReadJsonAsync<Calendar>, cancellationToken),
        };

    /// <summary>Adds an event to the assistant's calendar.</summary>
    public async Task<Result<CalendarEvent>> AddEventAsync(NewEvent newEvent, CancellationToken cancellationToken) =>
        Validate(newEvent) is Error invalid
            ? invalid
            : await GetAssistantCalendarAsync(cancellationToken) switch
            {
                Error error => error,
                Calendar calendar => await SendAsync<CalendarEvent>(HttpMethod.Post,
                    $"{GraphRoot}me/calendars/{Uri.EscapeDataString(calendar.Id)}/events", Body(newEvent), "adding an event",
                    ReadEventAsync, cancellationToken),
            };

    /// <summary>Replaces an event's title, time, place and alert. Refused unless the event is in the assistant's calendar.</summary>
    public async Task<Result<CalendarEvent>> ChangeEventAsync(string eventId, NewEvent newEvent, CancellationToken cancellationToken) =>
        Validate(newEvent) is Error invalid
            ? invalid
            : await CheckAssistantEventAsync(eventId, cancellationToken) switch
            {
                Error error => error,
                string id => await SendAsync<CalendarEvent>(HttpMethod.Patch, EventUrl(id), Body(newEvent), "changing an event",
                    ReadEventAsync, cancellationToken),
            };

    /// <summary>Removes an event; returns its id. Refused unless the event is in the assistant's calendar.</summary>
    public async Task<Result<string>> RemoveEventAsync(string eventId, CancellationToken cancellationToken) =>
        await CheckAssistantEventAsync(eventId, cancellationToken) switch
        {
            Error error => error,
            string id => await SendAsync<string>(HttpMethod.Delete, EventUrl(id), null, "removing an event",
                (_, _) => Task.FromResult<string?>(id), cancellationToken),
        };

    public void Dispose() => _httpClient.Dispose();

    // Returns the event id when the event lives in the assistant's calendar. The client never writes anywhere else.
    // Graph's me/events/{id}/calendar names the wrong calendar for personal accounts, and calendar-scoped event URLs
    // answer for any event, so the check lists the assistant's calendar, which only holds the assistant's events.
    private async Task<Result<string>> CheckAssistantEventAsync(string eventId, CancellationToken cancellationToken) =>
        await GetAssistantCalendarAsync(cancellationToken) switch
        {
            Error error => error,
            Calendar assistant => await GetAllAsync<EventId>(
                $"{GraphRoot}me/calendars/{Uri.EscapeDataString(assistant.Id)}/events?$select=id&$top=100", [], cancellationToken) switch
            {
                Error error => error,
                List<EventId> ids when ids.Any(id => id.Id == eventId) => eventId,
                List<EventId> => new Error("outlook.not_assistant_calendar",
                    $"The event is not in \"{AssistantCalendarName}\"; the assistant only changes events in its own calendar."),
            },
        };

    private static Error? Validate(NewEvent newEvent)
    {
        if (string.IsNullOrWhiteSpace(newEvent.Subject))
        {
            return new Error("outlook.invalid_event", "An event needs a title.");
        }

        if (newEvent.End <= newEvent.Start)
        {
            return new Error("outlook.invalid_event", "An event must end after it starts.");
        }

        if (newEvent.ReminderMinutes < 0)
        {
            return new Error("outlook.invalid_event", "An alert goes off before the start, so its minutes can't be negative.");
        }

        return newEvent.IsAllDay && (newEvent.Start.TimeOfDay != TimeSpan.Zero || newEvent.End.TimeOfDay != TimeSpan.Zero)
            ? new Error("outlook.invalid_event", "An all-day event starts and ends at midnight; the end is the day after the last day.")
            : null;
    }

    private object Body(NewEvent newEvent) => new
    {
        subject = newEvent.Subject,
        start = new EventTime(WallClock(newEvent.Start), _timeZone),
        end = new EventTime(WallClock(newEvent.End), _timeZone),
        isAllDay = newEvent.IsAllDay,
        location = new EventLocation(newEvent.Location ?? ""),
        // Without an explicit isReminderOn, Outlook adds its default alert; the assistant only alerts when asked to.
        isReminderOn = newEvent.ReminderMinutes is not null,
        reminderMinutesBeforeStart = newEvent.ReminderMinutes ?? 0,
        body = new { contentType = "text", content = newEvent.Description ?? "" },
    };

    // A local or UTC DateTime would be written with an offset, which Graph refuses for all-day events.
    private static DateTime WallClock(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Unspecified);

    private static string EventUrl(string eventId) => $"{GraphRoot}me/events/{Uri.EscapeDataString(eventId)}";

    // Graph answers writes in UTC whatever the Prefer header says, so timed events are moved to the client's time zone.
    // All-day events keep their dates.
    private async Task<CalendarEvent?> ReadEventAsync(HttpContent content, CancellationToken cancellationToken)
    {
        CalendarEvent? read = await ReadJsonAsync<CalendarEvent>(content, cancellationToken);
        return read is { IsAllDay: false } && read.Start.TimeZone != _timeZone
            && TimeZoneInfo.TryFindSystemTimeZoneById(read.Start.TimeZone, out TimeZoneInfo? from)
            ? read with { Start = InClientZone(read.Start, from), End = InClientZone(read.End, from) }
            : read;
    }

    private EventTime InClientZone(EventTime time, TimeZoneInfo from) =>
        new(TimeZoneInfo.ConvertTime(time.DateTime, from, _clientZone), _timeZone);

    private static async Task<T?> ReadJsonAsync<T>(HttpContent content, CancellationToken cancellationToken) =>
        await content.ReadFromJsonAsync<T>(SerializerOptions, cancellationToken);

    // Follows @odata.nextLink until the last page.
    private async Task<Result<List<T>>> GetAllAsync<T>(string url, List<T> items, CancellationToken cancellationToken) where T : notnull =>
        await GetAsync<Page<T>>(url, cancellationToken) switch
        {
            Error error => error,
            Page<T> page when page.NextLink is string next => await GetAllAsync(next, [.. items, .. page.Value], cancellationToken),
            Page<T> page => items.Concat(page.Value).ToList(),
        };

    private Task<Result<T>> GetAsync<T>(string url, CancellationToken cancellationToken) where T : notnull =>
        SendAsync(HttpMethod.Get, url, null, new Uri(url).AbsolutePath.Split('/')[^1], ReadJsonAsync<T>, cancellationToken);

    // what names the request in error messages; read turns the answer's body into the value.
    private async Task<Result<T>> SendAsync<T>(HttpMethod method, string url, object? body, string what,
        Func<HttpContent, CancellationToken, Task<T?>> read, CancellationToken cancellationToken) where T : notnull =>
        await _getAccessToken(cancellationToken) switch
        {
            Error error => error,
            string token => await SendWithTokenAsync(method, url, body, what, read, token, cancellationToken),
        };

    private async Task<Result<T>> SendWithTokenAsync<T>(HttpMethod method, string url, object? body, string what,
        Func<HttpContent, CancellationToken, Task<T?>> read, string token, CancellationToken cancellationToken) where T : notnull
    {
        using HttpRequestMessage request = new(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Prefer", $"outlook.timezone=\"{_timeZone}\"");
        request.Headers.Add("Prefer", "outlook.body-content-type=\"text\"");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: SerializerOptions);
        }

        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new Error("outlook.unauthorized", "Graph did not accept the sign-in. Run the runner's login command.");
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new Error("outlook.not_found", $"Graph found nothing for {what}.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new Error("outlook.request_failed", $"Graph answered {(int)response.StatusCode} for {what}.");
            }

            T? value = await read(response.Content, cancellationToken);
            return value is null ? new Error("outlook.unexpected_response", $"Graph answered {what} with null.") : value;
        }
        catch (JsonException exception)
        {
            return new Error("outlook.unexpected_response", $"Graph's answer for {what} was not as expected: {exception.Message}");
        }
        catch (HttpRequestException exception)
        {
            return new Error("outlook.network", $"Could not reach Graph: {exception.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Error("outlook.network", $"Graph did not answer {what} in time.");
        }
    }
}
