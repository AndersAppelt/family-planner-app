using System.ComponentModel;
using System.Globalization;
using Family.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Outlook.Client;
using Calendar = Outlook.Client.Calendar;

namespace Outlook.Tools;

/// <summary>
/// Outlook's tools for the family MCP server. They read the family's calendars live through Microsoft Graph,
/// with the sign-in that the runner's login command or <c>outlook_sign_in</c> saved.
/// </summary>
/// <param name="client">The Graph client, or why there is none (for example no app configured yet).</param>
/// <param name="signIn">Opens a browser for the user to sign in and returns the account's user name.</param>
/// <param name="timeZone">The time zone event times are shown in; the client must ask Graph for the same one.</param>
/// <param name="timeProvider">Gives "today"; tests pass a fixed time.</param>
[McpServerToolType]
public sealed class OutlookTools(
    Result<OutlookClient> client, Func<CancellationToken, Task<Result<string>>> signIn, TimeZoneInfo timeZone, TimeProvider? timeProvider = null)
{
    private const int MaxDays = 62;

    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);

    private const string ReminderDescription = "Outlook alert, in minutes before the start: 30, or 1440 for a day before. " +
        "An all-day event starts at midnight, so 360 is 18:00 the evening before.";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    [McpServerTool(Name = "outlook_sign_in", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Opens a browser window on the user's computer to sign in to their Microsoft account, waits up to " +
        "5 minutes for them to finish, and saves the sign-in so the Outlook tools work again. Call it only when the " +
        "user asks to sign in, for example after an outlook.sign_in_required error.")]
    public async Task<CallToolResult> SignIn(CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SignInTimeout);
        return Answer(await signIn(timeout.Token) switch
        {
            Error error => error,
            string account => $"Signed in to Outlook as {account}.",
        });
    }

    [McpServerTool(Name = "outlook_list_calendars", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The family's Outlook calendars: name, id, and whether it is the default calendar or read-only.")]
    public async Task<CallToolResult> ListCalendars(CancellationToken cancellationToken) =>
        Answer(client switch
        {
            Error error => error,
            OutlookClient outlook => await outlook.ListCalendarsAsync(cancellationToken) switch
            {
                Error error => error,
                List<Calendar> calendars => calendars.Count == 0
                    ? "No Outlook calendars."
                    : "Outlook calendars:\n" + string.Join('\n', calendars.Select(calendar => $"- {Heading(calendar)} (id: {calendar.Id})")),
            },
        });

    [McpServerTool(Name = "outlook_list_events", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The events in the family's Outlook calendars for a period, oldest first: day, time, title, " +
        "calendar and place. Recurring events are listed once per day they happen. Reads every calendar unless one " +
        "is named. Events in the assistant's own calendar show their alert, if any, and the id outlook_change_event and " +
        "outlook_remove_event need. Ask for descriptions to see an event's notes, such as who takes part in a KampKlar activity.")]
    public async Task<CallToolResult> ListEvents(
        [Description("The first day, as yyyy-MM-dd. Default today.")] string? from = null,
        [Description("How many days from the first day, from 1 to 62. Default 7.")] int days = 7,
        [Description("Only this calendar's events: an id from outlook_list_calendars. Default every calendar.")] string? calendarId = null,
        [Description("True to show each event's description under it. Default false, since descriptions can be long.")] bool withDescriptions = false,
        CancellationToken cancellationToken = default) =>
        Answer(Period(from, days) switch
        {
            Error error => error,
            DateTime firstDay => client switch
            {
                Error error => error,
                OutlookClient outlook => await outlook.ListCalendarsAsync(cancellationToken) switch
                {
                    Error error => error,
                    List<Calendar> calendars => Chosen(calendars, calendarId) switch
                    {
                        Error error => error,
                        List<Calendar> chosen => await DescribeEventsAsync(outlook, chosen, firstDay, days, withDescriptions, cancellationToken),
                    },
                },
            },
        });

    [McpServerTool(Name = "outlook_add_event", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Adds an event to the assistant's own Outlook calendar, \"Familie (assistent)\", which is created " +
        "if missing. The assistant can't write to the family's other calendars. Returns the event with its id. " +
        "Give an alert for things the family must not miss.")]
    public Task<CallToolResult> AddEvent(
        [Description("The event's title.")] string title,
        [Description("Start in local time: yyyy-MM-ddTHH:mm, or yyyy-MM-dd for an all-day event.")] string start,
        [Description("End in local time: yyyy-MM-ddTHH:mm, or for an all-day event its last day as yyyy-MM-dd.")] string end,
        [Description("True for an all-day event. Default false.")] bool allDay = false,
        [Description("Where it happens. Optional.")] string? place = null,
        [Description(ReminderDescription + " Default no alert.")] int? reminderMinutes = null,
        [Description("Plain-text description. Optional.")] string? description = null,
        CancellationToken cancellationToken = default) =>
        WithClientAsync(ParseEvent(title, start, end, allDay, place, reminderMinutes, description),
            async (outlook, newEvent) => Written("Added", await outlook.AddEventAsync(newEvent, cancellationToken)));

    [McpServerTool(Name = "outlook_change_event", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Replaces the title, time, place, alert and description of an event in the assistant's own calendar. Events in the " +
        "family's other calendars are refused. Get the id from outlook_list_events or outlook_add_event.")]
    public Task<CallToolResult> ChangeEvent(
        [Description("The event's id in the assistant's calendar.")] string eventId,
        [Description("The event's title.")] string title,
        [Description("Start in local time: yyyy-MM-ddTHH:mm, or yyyy-MM-dd for an all-day event.")] string start,
        [Description("End in local time: yyyy-MM-ddTHH:mm, or for an all-day event its last day as yyyy-MM-dd.")] string end,
        [Description("True for an all-day event. Default false.")] bool allDay = false,
        [Description("Where it happens. Optional; leaving it out clears the place.")] string? place = null,
        [Description(ReminderDescription + " Optional; leaving it out removes the alert.")] int? reminderMinutes = null,
        [Description("Plain-text description. Optional; leaving it out clears the description.")] string? description = null,
        CancellationToken cancellationToken = default) =>
        WithClientAsync(ParseEvent(title, start, end, allDay, place, reminderMinutes, description),
            async (outlook, newEvent) => Written("Changed", await outlook.ChangeEventAsync(eventId, newEvent, cancellationToken)));

    [McpServerTool(Name = "outlook_remove_event", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Removes an event from the assistant's own calendar. Events in the family's other calendars are " +
        "refused. Get the id from outlook_list_events or outlook_add_event.")]
    public async Task<CallToolResult> RemoveEvent(
        [Description("The event's id in the assistant's calendar.")] string eventId,
        CancellationToken cancellationToken = default) =>
        Answer(client switch
        {
            Error error => error,
            OutlookClient outlook => await outlook.RemoveEventAsync(eventId, cancellationToken) switch
            {
                Error error => error,
                string => $"Removed the event from {OutlookClient.AssistantCalendarName}.",
            },
        });

    private Result<DateTime> Period(string? from, int days)
    {
        if (days is < 1 or > MaxDays)
        {
            return new Error("outlook.invalid_days", $"days must be from 1 to {MaxDays}, not {days}.");
        }

        if (from is null)
        {
            return TimeZoneInfo.ConvertTime(_timeProvider.GetUtcNow(), timeZone).Date;
        }

        return DateTime.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day)
            ? day
            : new Error("outlook.invalid_date", $"from must look like \"2026-12-07\", not \"{from}\".");
    }

    private static Result<List<Calendar>> Chosen(List<Calendar> calendars, string? calendarId)
    {
        if (calendarId is null)
        {
            return calendars;
        }

        List<Calendar> chosen = [.. calendars.Where(calendar => calendar.Id == calendarId)];
        return chosen.Count == 0
            ? new Error("outlook.unknown_calendar", $"No calendar has the id \"{calendarId}\"; see outlook_list_calendars.")
            : chosen;
    }

    // Reads the calendars at the same time. A calendar that fails is named in the answer rather than failing the rest.
    private async Task<Result<string>> DescribeEventsAsync(OutlookClient outlook, List<Calendar> calendars, DateTime firstDay, int days,
        bool withDescriptions, CancellationToken cancellationToken)
    {
        DateTimeOffset start = new(firstDay, timeZone.GetUtcOffset(firstDay));
        DateTimeOffset end = new(firstDay.AddDays(days), timeZone.GetUtcOffset(firstDay.AddDays(days)));
        CalendarRead[] reads = await Task.WhenAll(calendars.Select(async calendar =>
            new CalendarRead(calendar, await outlook.ListEventsAsync(calendar.Id, start, end, cancellationToken))));

        List<string> events = [.. reads.SelectMany(EventsOf).OrderBy(pair => pair.Event.Start.DateTime).Select(pair => Describe(pair.Calendar, pair.Event) + (withDescriptions ? Description(pair.Event) : ""))];
        List<string> failures = [.. reads.Select(FailureOf).OfType<string>()];
        string period = $"{firstDay:yyyy-MM-dd} to {firstDay.AddDays(days - 1):yyyy-MM-dd} (times in {timeZone.StandardName})";
        string text = events.Count == 0
            ? $"No events from {period}."
            : $"Events from {period}:\n" + string.Join('\n', events);
        return failures.Count == 0 ? text : text + "\n\n" + string.Join('\n', failures);
    }

    private static IEnumerable<(Calendar Calendar, CalendarEvent Event)> EventsOf(CalendarRead read) => read.Events switch
    {
        Error => [],
        List<CalendarEvent> events => events.Select(calendarEvent => (read.Calendar, calendarEvent)),
    };

    private static string? FailureOf(CalendarRead read) => read.Events switch
    {
        Error error => $"Could not read the calendar {read.Calendar.Name}: {error.Code}: {error.Message}",
        List<CalendarEvent> => null,
    };

    private static string Describe(Calendar calendar, CalendarEvent calendarEvent)
    {
        DateTime start = calendarEvent.Start.DateTime;
        DateTime end = calendarEvent.End.DateTime;
        string when = calendarEvent.IsAllDay
            ? (end.Date > start.Date.AddDays(1) ? $"{Day(start)} all day, until {Day(end.AddDays(-1))}" : $"{Day(start)} all day")
            : (end.Date == start.Date ? $"{Day(start)} {start:HH:mm}-{end:HH:mm}" : $"{Day(start)} {start:HH:mm} to {Day(end)} {end:HH:mm}");
        string place = calendarEvent.Location?.DisplayName is { Length: > 0 } name ? $", at {name}" : "";
        string cancelled = calendarEvent.IsCancelled ? " (cancelled)" : "";
        // Only the assistant's events can be changed, so only they show the (long) id the write tools need.
        bool assistants = calendar.Name == OutlookClient.AssistantCalendarName;
        string id = assistants ? $" (id: {calendarEvent.Id})" : "";
        // The family's own alerts are theirs; only the assistant's are shown, so it can see what it set.
        string alert = assistants && calendarEvent.IsReminderOn ? $", alert {calendarEvent.ReminderMinutesBeforeStart} min before" : "";
        return $"- {when}: {calendarEvent.Subject}{cancelled} [{calendar.Name}]{place}{alert}{id}";
    }

    // The description's non-empty lines, indented under the event.
    private static string Description(CalendarEvent calendarEvent) =>
        string.Concat((calendarEvent.Body?.Content ?? "").Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)
            .Select(line => $"\n    {line}"));

    // The tools take local times as text; an all-day event's end is its last day, as people say it.
    private static Result<NewEvent> ParseEvent(string title, string start, string end, bool allDay, string? place, int? reminderMinutes,
        string? description)
    {
        string[] formats = allDay ? ["yyyy-MM-dd"] : ["yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm"];
        string expected = allDay ? "\"2026-12-12\" for an all-day event" : "\"2026-12-07T16:30\"";
        if (!DateTime.TryParseExact(start, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime startTime))
        {
            return new Error("outlook.invalid_time", $"start must look like {expected}, not \"{start}\".");
        }

        if (!DateTime.TryParseExact(end, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime endTime))
        {
            return new Error("outlook.invalid_time", $"end must look like {expected}, not \"{end}\".");
        }

        return new NewEvent(title, startTime, allDay ? endTime.AddDays(1) : endTime, allDay, place, reminderMinutes, description);
    }

    private async Task<CallToolResult> WithClientAsync(Result<NewEvent> newEvent,
        Func<OutlookClient, NewEvent, Task<Result<string>>> write) =>
        Answer(newEvent switch
        {
            Error error => error,
            NewEvent valid => client switch
            {
                Error error => error,
                OutlookClient outlook => await write(outlook, valid),
            },
        });

    private static Result<string> Written(string what, Result<CalendarEvent> result) => result switch
    {
        Error error => error,
        CalendarEvent written => $"{what} in {OutlookClient.AssistantCalendarName}:\n"
            + Describe(new Calendar("", OutlookClient.AssistantCalendarName, IsDefaultCalendar: false, CanEdit: true), written),
    };

    private static string Day(DateTime day) => day.ToString("ddd yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Heading(Calendar calendar) =>
        calendar.Name + (calendar.IsDefaultCalendar ? ", default" : "") + (calendar.CanEdit ? "" : ", read-only");

    private static CallToolResult Answer(Result<string> result) => result switch
    {
        string text => new CallToolResult { Content = [new TextContentBlock { Text = text }] },
        Error error => new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = $"{error.Code}: {error.Message}" }] },
    };

    private sealed record CalendarRead(Calendar Calendar, Result<List<CalendarEvent>> Events);
}
