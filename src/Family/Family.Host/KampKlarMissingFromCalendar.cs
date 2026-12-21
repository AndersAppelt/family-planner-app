using System.Text.Json.Nodes;
using Family.Core;
using KampKlar.Sync;
using Outlook.Client;

namespace Family.Host;

/// <summary>
/// The MVP's second workflow (docs/features/workflows-mvp.md): a proposal on Today for each KampKlar activity in the next
/// four weeks that a child is going to but that has no event for that child in the assistant's calendar, with one
/// action, Add to calendar. The event is the one the kampklar_calendar prompt writes, so the two never add it twice.
/// </summary>
public static class KampKlarMissingFromCalendar
{
    public const string Workflow = "kampklar-missing-from-calendar";

    // The statuses the kampklar_calendar prompt puts in the calendar.
    private static readonly string[] Going = ["Tilmeldt", "Udtaget", "Til rådighed"];

    public static Block[] From(IEnumerable<ConnectorStatus> states, IEnumerable<StoredActivity> activities, IReadOnlyList<CalendarEvent> events) =>
        BothOn(states) ? [.. activities.Where(activity => IsGoing(activity) && !InCalendar(activity, events)).Select(ToBlock)] : [];

    /// <summary>
    /// Reads the activities and the assistant's calendar from today on and saves the proposals. When the calendar can't
    /// be read it saves nothing, since every activity would look missing.
    /// </summary>
    public static async Task<Result<int>> WriteAsync(string databasePath, IReadOnlyList<ConnectorStatus> states,
        Func<DateTimeOffset, DateTimeOffset, CancellationToken, Task<Result<List<CalendarEvent>>>> readCalendar, TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!BothOn(states))
        {
            return BlockStore.Save(databasePath, Workflow, [], timeProvider);
        }

        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), KampKlarNeedsAnswer.DanishTime).DateTime);
        return await readCalendar(Midnight(today), Midnight(today.AddDays(KampKlarNeedsAnswer.Days)), cancellationToken) switch
        {
            Error error => error,
            List<CalendarEvent> events => KampKlarNeedsAnswer.Read(databasePath, today) switch
            {
                Error error => error,
                List<StoredActivity> activities => BlockStore.Save(databasePath, Workflow, From(states, activities, events), timeProvider),
            },
        };
    }

    private static DateTimeOffset Midnight(DateOnly day)
    {
        DateTime local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, KampKlarNeedsAnswer.DanishTime.GetUtcOffset(local));
    }

    private static bool BothOn(IEnumerable<ConnectorStatus> states) =>
        states.Count(status => status.Name is "KampKlar" or "Outlook" && status.State != ConnectorState.Off) == 2;

    private static bool IsGoing(StoredActivity activity) => Going.Contains(activity.MyStatus) && activity.RemovedAt is null;

    // Each child is matched separately: the event names the activity in its description and the child in its title.
    private static bool InCalendar(StoredActivity activity, IReadOnlyList<CalendarEvent> events) =>
        events.Any(calendarEvent =>
            (calendarEvent.Subject ?? "").Contains(FirstName(activity), StringComparison.OrdinalIgnoreCase)
            && (calendarEvent.Body?.Content ?? "").Split('\n').Any(line => line.Trim() == Marker(activity)));

    private static string Marker(StoredActivity activity) => $"KampKlar {activity.Id}";

    private static string FirstName(StoredActivity activity) => activity.Child.Split(' ')[0];

    private static Block ToBlock(StoredActivity activity) =>
        new(Workflow, $"kampklar-calendar:{activity.Id}:{activity.Child}", BlockType.Proposal, BlockState.Open, activity.Title,
            $"{activity.Child} is going ({activity.MyStatus}), but it isn't in {OutlookClient.AssistantCalendarName}.",
            KampKlarNeedsAnswer.At(activity), [new BlockAction("Add to calendar", "outlook_add_event", Arguments(activity))]);

    // The event as src/KampKlar/KampKlar.Tools/Workflows/kampklar-calendar.md describes it.
    private static string Arguments(StoredActivity activity)
    {
        string title = $"{activity.Title} – {FirstName(activity)}" + (activity.MyStatus == "Til rådighed" ? " (til rådighed)" : "");
        JsonObject arguments = (activity.MeetingTime ?? activity.Start, activity.End) switch
        {
            (string from, string end) => new() { ["title"] = title, ["start"] = $"{activity.Date}T{from}", ["end"] = $"{activity.Date}T{end}" },
            _ => new() { ["title"] = title, ["start"] = activity.Date, ["end"] = activity.Date, ["allDay"] = true },
        };
        if (activity.MeetingPlace is string place)
        {
            arguments["place"] = place;
        }

        string?[] lines =
        [
            Marker(activity),
            activity.Start is string start ? $"Start {start}" + (activity.End is string endTime ? $"-{endTime}" : "") : null,
            activity.MeetingPlace is string meetingPlace ? $"Mødested {meetingPlace}" : null,
            activity.Pool is string pool ? $"Pulje {pool}" : null,
            $"Status {activity.MyStatus}",
        ];
        arguments["description"] = string.Join("\n", lines.OfType<string>());
        return arguments.ToJsonString();
    }
}
