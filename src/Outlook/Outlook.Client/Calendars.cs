using System.Text.Json.Serialization;

namespace Outlook.Client;

// Microsoft Graph's response models, naming only the fields we use. Graph documents them, so a missing field
// is an unexpected response, not something to guess around.

/// <summary>One of the account's calendars (Graph's <c>calendar</c>).</summary>
public sealed record Calendar(string Id, string Name, bool IsDefaultCalendar, bool CanEdit);

/// <summary>
/// One event, or one occurrence of a recurring event (Graph's <c>event</c> from <c>calendarView</c>).
/// <see cref="Type"/> is <c>singleInstance</c>, <c>occurrence</c> or <c>exception</c>.
/// The alert goes off <see cref="ReminderMinutesBeforeStart"/> before the start, only when <see cref="IsReminderOn"/>.
/// <see cref="Body"/> is the description; only <c>calendarView</c> asks for it.
/// </summary>
public sealed record CalendarEvent(
    string Id, string? Subject, EventTime Start, EventTime End, bool IsAllDay, bool IsCancelled, EventLocation? Location, string Type,
    bool IsReminderOn, int ReminderMinutesBeforeStart, EventBody? Body = null);

/// <summary>A wall-clock time in <see cref="TimeZone"/>: the time zone the client asked Graph for.</summary>
public sealed record EventTime(DateTime DateTime, string TimeZone);

public sealed record EventLocation(string? DisplayName);

/// <summary>An event's description, as plain text because the client asks Graph for text.</summary>
public sealed record EventBody(string? Content);

/// <summary>
/// An event to add to the assistant's calendar, or an event's new title, time, place, alert and description. Times are wall-clock
/// times in the client's time zone; an all-day event runs from midnight to midnight, the end being the day after the
/// last day. <see cref="ReminderMinutes"/> is the alert in minutes before the start; null means no alert.
/// <see cref="Description"/> is plain text; null means none.
/// </summary>
public sealed record NewEvent(string Subject, DateTime Start, DateTime End, bool IsAllDay = false, string? Location = null,
    int? ReminderMinutes = null, string? Description = null);

/// <summary>Just an event's id.</summary>
internal sealed record EventId(string Id);

/// <summary>A page of a Graph collection; <see cref="NextLink"/> is the next page's full URL.</summary>
internal sealed record Page<T>(List<T> Value, [property: JsonPropertyName("@odata.nextLink")] string? NextLink = null);
