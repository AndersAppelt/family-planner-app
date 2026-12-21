namespace Aula.Client;

// Models for calendar.getEventsByProfileIdsAndResourceIds. Only the fields the app uses; Aula sends many more.
// The response data is a list of events.

/// <summary>An event in the children's calendars, such as a lesson, a holiday or a school-home meeting.</summary>
public sealed record CalendarEvent
{
    public required int Id { get; init; }
    public required string Title { get; init; }

    /// <summary>What kind of event it is, such as "lesson", "presence_holiday" or "school_home_meeting".</summary>
    public required string Type { get; init; }

    public required DateTimeOffset StartDateTime { get; init; }
    public required DateTimeOffset EndDateTime { get; init; }
    public required bool AllDay { get; init; }

    /// <summary>The room or place Aula shows for the event; null when it has none, as for holidays.</summary>
    public string? PrimaryResourceText { get; init; }

    /// <summary>The institution profile ids (the children's or the guardian's) whose calendar the event is in.</summary>
    public required List<int> BelongsToProfiles { get; init; }
}
