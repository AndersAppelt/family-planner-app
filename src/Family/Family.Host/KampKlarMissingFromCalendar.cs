using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Family.Core;
using KampKlar.Sync;
using Outlook.Client;

namespace Family.Host;

/// <summary>
/// The MVP's second workflow (docs/features/workflows-mvp.md): a proposal on Today for each KampKlar activity in the next
/// four weeks that a child is going to but that has no event for that child in the assistant's calendar, with one
/// action, Add to calendar. The event is the one the retired kampklar_calendar prompt wrote, so its events are this
/// workflow's too.
/// An event whose description no longer says what KampKlar says (another time, place or status) gets a Move in calendar
/// card that rewrites it; a parent's own edit to the title or time alone leaves the description, so it is left alone.
/// An event whose child no longer goes (signed off, or the activity dropped from KampKlar) gets a Remove from calendar
/// card. When it acts on its own (docs/features/workflow-calendar-act.md) it approves the soonest cards itself, as a parent
/// would, at most <see cref="Limit"/> adds and moves and <see cref="Limit"/> removals per run; the rest stay cards for
/// the next run or a parent.
/// </summary>
public static class KampKlarMissingFromCalendar
{
    public const string Workflow = "kampklar-missing-from-calendar";

    /// <summary>The most events one run adds or moves on its own, and the most it removes.</summary>
    public const int Limit = 5;

    private const string RemoveTool = "outlook_remove_event";

    // The statuses that put an activity in the calendar (docs/features/kampklar-calendar.md).
    private static readonly string[] Going = ["Tilmeldt", "Udtaget", "Til rådighed"];

    /// <summary>
    /// The cards for the activities and the assistant's events in the same period. <paramref name="done"/> are this
    /// workflow's keys already acted on: each removal it did lets the activity be added again, while an event a parent
    /// deleted by hand stays deleted.
    /// </summary>
    public static Block[] From(IEnumerable<ConnectorStatus> states, IReadOnlyList<StoredActivity> activities, IReadOnlyList<CalendarEvent> events,
        IReadOnlyCollection<string>? done = null) =>
        BothOn(states)
            ? [.. activities.Where(IsGoing).SelectMany(activity => ToBlocks(activity, events, done ?? [])), .. events.SelectMany(calendarEvent => Removals(calendarEvent, activities))]
            : [];

    private static IEnumerable<Block> ToBlocks(StoredActivity activity, IReadOnlyList<CalendarEvent> events, IReadOnlyCollection<string> done) =>
        EventFor(activity, events) switch
        {
            null => [ToBlock(activity, done.Count(key => key.StartsWith(RemoveKeyPrefix(activity), StringComparison.Ordinal)))],
            CalendarEvent calendarEvent when Lines(calendarEvent.Body?.Content) != Lines(Description(activity)) => [ToMoveBlock(activity, calendarEvent)],
            CalendarEvent => [],
        };

    /// <summary>
    /// Reads the activities and the assistant's calendar from today on and saves the proposals. When the calendar can't
    /// be read it saves nothing, since every activity would look missing. With <paramref name="approve"/> it then
    /// approves the soonest open cards itself (see <see cref="ActAsync"/>); without it, it only proposes.
    /// </summary>
    public static async Task<Result<int>> WriteAsync(string databasePath, IReadOnlyList<ConnectorStatus> states,
        Func<DateTimeOffset, DateTimeOffset, CancellationToken, Task<Result<List<CalendarEvent>>>> readCalendar,
        Func<Block, BlockAction, CancellationToken, Task<Result<string>>>? approve, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        (await ProposeAsync(databasePath, states, readCalendar, timeProvider, cancellationToken), approve) switch
        {
            (Error error, _) => error,
            (int saved, null) => saved,
            (int, Func<Block, BlockAction, CancellationToken, Task<Result<string>>> run) => await ActAsync(databasePath, run, cancellationToken),
        };

    /// <summary>
    /// Approves this workflow's open cards, soonest first, at most <see cref="Limit"/>, through <paramref name="approve"/>
    /// (<see cref="BlockActions.ApproveAsync"/>, which claims each card, runs it and leaves a receipt, or opens the card
    /// again when the tool fails, so the next run tries again). A card a parent dismissed is not open, so it is never
    /// acted on. Returns how many were added.
    /// </summary>
    internal static async Task<Result<int>> ActAsync(string databasePath, Func<Block, BlockAction, CancellationToken, Task<Result<string>>> approve,
        CancellationToken cancellationToken) =>
        ReadOpen(databasePath) switch
        {
            Error error => error,
            Block[] open => await ApproveSoonestAsync(open, approve, cancellationToken),
        };

    private static async Task<Result<int>> ApproveSoonestAsync(Block[] open, Func<Block, BlockAction, CancellationToken, Task<Result<string>>> approve,
        CancellationToken cancellationToken)
    {
        int added = 0;
        Block[] acting = open.Where(block => block.Actions is [_, ..]).ToArray();
        foreach (Block block in acting.Where(block => block.Actions![0].Tool != RemoveTool).Take(Limit)
            .Concat(acting.Where(block => block.Actions![0].Tool == RemoveTool).Take(Limit)))
        {
            added += await ApproveAsync(approve, block, cancellationToken);
        }

        return added;
    }

    // A failed add counts as none: the card was opened again, and the next run tries it.
    private static async Task<int> ApproveAsync(Func<Block, BlockAction, CancellationToken, Task<Result<string>>> approve, Block block,
        CancellationToken cancellationToken) =>
        await approve(block, block.Actions![0], cancellationToken) switch
        {
            Error => 0,
            string => 1,
        };

    private static Result<string[]> ReadDone(string databasePath) =>
        BlockStore.Open(databasePath) switch
        {
            Error error => error,
            BlockStore store => DoneIn(store),
        };

    private static Result<string[]> DoneIn(BlockStore store)
    {
        using (store)
        {
            return store.DoneKeys(Workflow);
        }
    }

    private static Result<Block[]> ReadOpen(string databasePath) =>
        BlockStore.Open(databasePath) switch
        {
            Error error => error,
            BlockStore store => OpenIn(store),
        };

    private static Result<Block[]> OpenIn(BlockStore store)
    {
        using (store)
        {
            return store.OpenBlocks() switch
            {
                Error error => error,
                Block[] blocks => blocks.Where(block => block.Workflow == Workflow).ToArray(), // OpenBlocks sorts soonest first
            };
        }
    }

    private static async Task<Result<int>> ProposeAsync(string databasePath, IReadOnlyList<ConnectorStatus> states,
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
            List<CalendarEvent> events => (KampKlarNeedsAnswer.Read(databasePath, today), ReadDone(databasePath)) switch
            {
                (Error error, _) => error,
                (_, Error error) => error,
                (List<StoredActivity> activities, string[] done) => BlockStore.Save(databasePath, Workflow, From(states, activities, events, done), timeProvider),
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
    private static CalendarEvent? EventFor(StoredActivity activity, IReadOnlyList<CalendarEvent> events) =>
        events.FirstOrDefault(calendarEvent =>
            (calendarEvent.Subject ?? "").Contains(FirstName(activity), StringComparison.OrdinalIgnoreCase)
            && (calendarEvent.Body?.Content ?? "").Split('\n').Any(line => line.Trim() == Marker(activity)));

    private static string Marker(StoredActivity activity) => $"KampKlar {activity.Id}";

    private static string FirstName(StoredActivity activity) => activity.Child.Split(' ')[0];

    // An event of the workflow's whose child is listed for the activity but no longer goes. An event whose activity or
    // child isn't in this period's list is left alone, since there's nothing to tell whether it still holds.
    private static IEnumerable<Block> Removals(CalendarEvent calendarEvent, IReadOnlyList<StoredActivity> activities) =>
        activities.FirstOrDefault(activity => !IsGoing(activity) && EventFor(activity, [calendarEvent]) is not null) switch
        {
            StoredActivity activity when !activities.Any(other => IsGoing(other) && EventFor(other, [calendarEvent]) is not null) =>
                [ToRemoveBlock(activity, calendarEvent)],
            StoredActivity or null => [],
        };

    private static string RemoveKeyPrefix(StoredActivity activity) => $"kampklar-calendar-remove:{activity.Id}:{activity.Child}:";

    private static Block ToRemoveBlock(StoredActivity activity, CalendarEvent calendarEvent) =>
        new(Workflow, RemoveKeyPrefix(activity) + calendarEvent.Id, BlockType.Proposal, BlockState.Open, activity.Title,
            BlockTexts.Get("NoLongerGoes", activity.Child, activity.RemovedAt is null ? activity.MyStatus : BlockTexts.Get("RemovedFromKampKlar"),
                OutlookClient.AssistantCalendarName),
            KampKlarNeedsAnswer.At(activity),
            [new BlockAction(BlockTexts.Get("RemoveFromCalendar"), RemoveTool, new JsonObject { ["eventId"] = calendarEvent.Id }.ToJsonString())]);

    // After the workflow removed the event once or more (removals), the key names how often, so adding it again is a new
    // card rather than the one already done.
    private static Block ToBlock(StoredActivity activity, int removals) =>
        new(Workflow, $"kampklar-calendar:{activity.Id}:{activity.Child}" + (removals > 0 ? $":{removals}" : ""), BlockType.Proposal, BlockState.Open, activity.Title,
            BlockTexts.Get("NotInCalendar", activity.Child, activity.MyStatus, OutlookClient.AssistantCalendarName),
            KampKlarNeedsAnswer.At(activity), [new BlockAction(BlockTexts.Get("AddToCalendar"), "outlook_add_event", Arguments(activity).ToJsonString())]);

    // The key names the new description, so a later change to the same activity is a card of its own rather than one
    // already done. The event's alert is kept, since outlook_change_event removes one it isn't given.
    private static Block ToMoveBlock(StoredActivity activity, CalendarEvent calendarEvent)
    {
        JsonObject arguments = Arguments(activity);
        arguments["eventId"] = calendarEvent.Id;
        if (calendarEvent.IsReminderOn)
        {
            arguments["reminderMinutes"] = calendarEvent.ReminderMinutesBeforeStart;
        }

        string change = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Description(activity))))[..8];
        return new(Workflow, $"kampklar-calendar-move:{activity.Id}:{activity.Child}:{change}", BlockType.Proposal, BlockState.Open,
            activity.Title, BlockTexts.Get("ChangedInKampKlar", OutlookClient.AssistantCalendarName, string.Join(", ", Description(activity).Split('\n').Skip(1))),
            KampKlarNeedsAnswer.At(activity), [new BlockAction(BlockTexts.Get("MoveInCalendar"), "outlook_change_event", arguments.ToJsonString())]);
    }

    // The description's lines without blanks and line-end differences, as Graph may give them back.
    private static string Lines(string? text) =>
        string.Join("\n", (text ?? "").Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0));

    // The event as docs/features/kampklar-calendar.md decided it.
    private static JsonObject Arguments(StoredActivity activity)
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

        arguments["description"] = Description(activity);
        return arguments;
    }

    // What KampKlar says about the activity, with its KampKlar line first. The meeting time is a line of its own, since
    // it is the event's start, so a change to it alone shows in the description.
    private static string Description(StoredActivity activity)
    {
        string?[] lines =
        [
            Marker(activity),
            activity.Start is string start ? $"Start {start}" + (activity.End is string endTime ? $"-{endTime}" : "") : null,
            activity.MeetingTime is string meetingTime ? $"Mødetid {meetingTime}" : null,
            activity.MeetingPlace is string meetingPlace ? $"Mødested {meetingPlace}" : null,
            activity.Pool is string pool ? $"Pulje {pool}" : null,
            $"Status {activity.MyStatus}",
        ];
        return string.Join("\n", lines.OfType<string>());
    }
}
