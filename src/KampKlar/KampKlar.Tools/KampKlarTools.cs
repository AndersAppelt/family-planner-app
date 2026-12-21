using System.ComponentModel;
using System.Globalization;
using Family.Core;
using KampKlar.Sync;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace KampKlar.Tools;

/// <summary>
/// KampKlar's read tools for the family MCP server. They only read the family's SQLite file, which
/// <c>KampKlar.Runner sync</c> fills; nothing here contacts mit.dbu.dk.
/// </summary>
[McpServerToolType]
public sealed class KampKlarTools(string databasePath, TimeProvider? timeProvider = null)
{
    private const string NotAnswered = "Ikke svaret";
    private static readonly TimeZoneInfo DanishTime = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    [McpServerTool(Name = "kampklar_list_activities", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The children's coming football activities in KampKlar (DBU's team tool), by date: id, time, meeting " +
        "time and place, the child's sign-up status and the replies the child can give now. No replies means the " +
        "sign-up can't be changed now. Activities KampKlar no longer lists are kept and marked, as they are often " +
        "cancelled. Says when each child was last synced. Use kampklar_read_activity with an id for who is going.")]
    public CallToolResult ListActivities(
        [Description("How many days to show, today included, from 1 to 42. Default 14.")] int days = 14,
        [Description("Only activities the child hasn't answered yet (\"Ikke svaret\"). Default false.")] bool waitingForReply = false)
    {
        if (days is < 1 or > 42)
        {
            return Failed(new Error("kampklar.invalid_days", $"days must be from 1 to 42, not {days}."));
        }

        DateOnly today = Today();
        DateOnly last = today.AddDays(days - 1);
        string which = waitingForReply ? " waiting for a reply" : "";
        return WithStore((store, synced) => store.Activities(today, last) switch
        {
            Error error => error,
            List<StoredActivity> activities => Describe(
                [.. activities.Where(activity => !waitingForReply || activity.MyStatus == NotAnswered)],
                $"activities{which} from {Day(today)} to {Day(last)}", synced),
        });
    }

    [McpServerTool(Name = "kampklar_read_activity", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One KampKlar activity in full: time, meeting, pool, the child's status and possible replies, the " +
        "status counts, and the participant list by status, coaches last. Participants are other families' children.")]
    public CallToolResult ReadActivity([Description("The activity's id, from kampklar_list_activities.")] long activityId) =>
        WithStore((store, synced) => store.Activity(activityId) switch
        {
            Error error => error,
            List<StoredActivity> { Count: 0 } => new Error("kampklar.unknown_activity",
                $"No KampKlar activity has id {activityId}. Get ids from kampklar_list_activities."),
            List<StoredActivity> activities => DescribeEach(store, activities, synced),
        });

    [McpServerTool(Name = "kampklar_list_changes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What changed in the children's KampKlar activities between syncs, newest first: activities added, " +
        "removed before their date (often cancelled), or changed in time, place, meeting, status or possible replies.")]
    public CallToolResult ListChanges(
        [Description("How many days back to look, from 1 to 60. Default 7.")] int days = 7)
    {
        if (days is < 1 or > 60)
        {
            return Failed(new Error("kampklar.invalid_days", $"days must be from 1 to 60, not {days}."));
        }

        return WithStore((store, synced) => store.Changes(_timeProvider.GetUtcNow().AddDays(-days)) switch
        {
            Error error => error,
            List<StoredChange> { Count: 0 } => $"No KampKlar changes in the last {days} days. {synced}",
            List<StoredChange> changes => $"KampKlar changes in the last {days} days, newest first (times are Danish). {synced}\n" +
                string.Join('\n', changes.Select(change =>
                    $"- {Danish(change.ChangedAt)} [{change.ActivityId}] {change.Title}, {change.Child}: {change.Kind}: {change.What}")),
        });
    }

    private static string Describe(List<StoredActivity> activities, string heading, string synced) => activities.Count == 0
        ? $"No KampKlar {heading}. {synced}"
        : $"KampKlar {heading} (times are Danish). {synced}\n" + string.Join('\n', activities.Select(activity =>
            $"- [{activity.Id}] {activity.Date} {Time(activity)}: {activity.Title} ({activity.Type}), {activity.Child}.{Meeting(activity)} " +
            $"Status: {activity.MyStatus}; {Replies(activity)}{Removed(activity)}"));

    private static Result<string> DescribeEach(KampKlarStore store, List<StoredActivity> activities, string synced) =>
        activities.Count == 1
            ? DescribeOne(store, activities[0], synced)
            : DescribeOne(store, activities[0], synced) switch
            {
                Error error => error,
                string first => DescribeEach(store, activities[1..], synced) switch
                {
                    Error error => error,
                    string rest => $"{first}\n\n{rest}",
                },
            };

    private static Result<string> DescribeOne(KampKlarStore store, StoredActivity activity, string synced) =>
        store.Participants(activity.Child, activity.Id) switch
        {
            Error error => error,
            List<StoredParticipant> participants => $"""
                [{activity.Id}] {activity.Title} ({activity.Type}) for {activity.Child}
                {activity.Date} {Time(activity)} (Danish time).{Meeting(activity)}{(activity.Pool is null ? "" : $" Pool: {activity.Pool}.")}
                Status: {activity.MyStatus}{(activity.StatusInfo is null ? "" : $" ({activity.StatusInfo})")}; {Replies(activity)}{Removed(activity)}
                Counts: {activity.Counts}
                {Participants(participants)}
                {synced}
                """,
        };

    // Players grouped by status in KampKlar's order; coaches on one line with their own status.
    private static string Participants(List<StoredParticipant> participants)
    {
        List<string> lines = [.. participants.Where(participant => !participant.IsCoach)
            .GroupBy(participant => participant.Status)
            .Select(group => $"- {group.Key} ({group.Count()}): {string.Join(", ", group.Select(participant => participant.Name))}")];
        List<string> coaches = [.. participants.Where(participant => participant.IsCoach)
            .Select(participant => $"{participant.Name} ({participant.Status})")];
        return (lines.Count == 0 ? "Players: none listed" : "Players:\n" + string.Join('\n', lines)) +
            (coaches.Count == 0 ? "" : $"\nCoaches: {string.Join(", ", coaches)}");
    }

    private static string Time(StoredActivity activity) => activity.Start is null ? "(no time)" : $"{activity.Start}-{activity.End}";

    private static string Meeting(StoredActivity activity) => (activity.MeetingTime, activity.MeetingPlace) switch
    {
        (null, null) => "",
        (string time, null) => $" Meet {time}.",
        (null, string place) => $" Meet at {place}.",
        (string time, string place) => $" Meet {time} at {place}.",
    };

    private static string Replies(StoredActivity activity) =>
        activity.Replies.Length == 0 ? "no reply possible now." : $"can reply: {activity.Replies}.";

    private static string Removed(StoredActivity activity) => activity.RemovedAt is DateTimeOffset removedAt
        ? $" Removed from KampKlar {Danish(removedAt)}, probably cancelled."
        : "";

    // Opens the store for one call, so each answer sees what the latest sync wrote; also says when each child was synced.
    private CallToolResult WithStore(Func<KampKlarStore, string, Result<string>> read)
    {
        if (!File.Exists(databasePath))
        {
            return Failed(new Error("kampklar.no_data", $"There is no KampKlar data at {databasePath}. Run KampKlar.Runner login and sync first."));
        }

        return KampKlarStore.Open(databasePath, _timeProvider) switch
        {
            Error error => Failed(error),
            KampKlarStore store => ReadAndDispose(store, read),
        };
    }

    private static CallToolResult ReadAndDispose(KampKlarStore store, Func<KampKlarStore, string, Result<string>> read)
    {
        using KampKlarStore owned = store;
        Result<string> answer = owned.Children() switch
        {
            Error error => error,
            List<StoredChild> { Count: 0 } => new Error("kampklar.no_data", "KampKlar has not been synced yet. Run KampKlar.Runner sync first."),
            List<StoredChild> children => read(owned, "Last synced: " + string.Join("; ", children.Select(child =>
                $"{child.Name} ({child.Team}, {child.Club}) {Danish(child.SyncedAt)}")) + "."),
        };
        return answer switch
        {
            Error error => Failed(error),
            string text => new CallToolResult { Content = [new TextContentBlock { Text = text }] },
        };
    }

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_timeProvider.GetUtcNow(), DanishTime).DateTime);

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Danish(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, DanishTime).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static CallToolResult Failed(Error error) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = $"{error.Code}: {error.Message}" }] };
}
