using System.Globalization;
using System.Text.Json.Nodes;
using Family.Core;
using KampKlar.Sync;

namespace Family.Host;

/// <summary>
/// The MVP's workflow (docs/features/workflows-mvp.md): a proposal on Today for each KampKlar activity in the next four
/// weeks that a child hasn't answered and still can, with Sign up and Sign off as KampKlar offers them. Its block
/// closes once the activity is answered, can no longer be answered, is past or KampKlar is turned off.
/// </summary>
public static class KampKlarNeedsAnswer
{
    public const string Workflow = "kampklar-needs-answer";

    /// <summary>How far ahead it looks, today included.</summary>
    public const int Days = 28;

    private const string NotAnswered = "Ikke svaret"; // the status KampKlar shows, as KampKlarTools filters on it

    internal static readonly TimeZoneInfo DanishTime = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    public static Block[] From(IEnumerable<ConnectorStatus> states, IEnumerable<StoredActivity> activities) =>
        states.Any(status => status.Name == "KampKlar" && status.State != ConnectorState.Off)
            ? [.. activities.Where(NeedsAnswer).Select(ToBlock)]
            : [];

    /// <summary>Reads the activities from today on and saves the items in the family's database file.</summary>
    public static Result<int> Write(string databasePath, IEnumerable<ConnectorStatus> states, TimeProvider timeProvider)
    {
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), DanishTime).DateTime);
        return Read(databasePath, today) switch
        {
            Error error => error,
            List<StoredActivity> activities => BlockStore.Save(databasePath, Workflow, From(states, activities), timeProvider),
        };
    }

    internal static Result<List<StoredActivity>> Read(string databasePath, DateOnly today) =>
        KampKlarStore.Open(databasePath) switch
        {
            Error error => error,
            KampKlarStore store => ReadFrom(store, today),
        };

    private static Result<List<StoredActivity>> ReadFrom(KampKlarStore store, DateOnly today)
    {
        using (store)
        {
            return store.Activities(today, today.AddDays(Days - 1));
        }
    }

    // No replies means the sign-up can't be changed now; a removed activity is usually cancelled.
    private static bool NeedsAnswer(StoredActivity activity) =>
        activity.MyStatus == NotAnswered && activity.Replies.Length > 0 && activity.RemovedAt is null;

    /// <summary>When an activity starts, Danish time; the start of its day when it has no time.</summary>
    internal static DateTimeOffset At(StoredActivity activity)
    {
        DateTime local = DateTime.ParseExact($"{activity.Date} {activity.Start ?? "00:00"}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return new DateTimeOffset(local, DanishTime.GetUtcOffset(local));
    }

    private static Block ToBlock(StoredActivity activity)
    {
        string meeting = (activity.MeetingTime, activity.MeetingPlace) switch
        {
            (string time, string place) => " " + BlockTexts.Get("MeetAtTimeAndPlace", time, place),
            (string time, null) => " " + BlockTexts.Get("MeetAtTime", time),
            (null, string place) => " " + BlockTexts.Get("MeetAtPlace", place),
            (null, null) => "",
        };
        return new Block(Workflow, $"kampklar:{activity.Id}:{activity.Child}", BlockType.Proposal, BlockState.Open,
            activity.Title, BlockTexts.Get("NotAnswered", activity.Child) + meeting,
            At(activity), Actions(activity));
    }

    // The replies kampklar_sign_up and kampklar_sign_off send, as the last sync saw them offered. Sign off sends an empty
    // comment, which KampKlar accepts.
    private static BlockAction[] Actions(StoredActivity activity)
    {
        string[] offered = activity.Replies.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        List<BlockAction> actions = [];
        if (offered.Contains("Tilmeld") || offered.Contains("Til rådighed"))
        {
            actions.Add(new BlockAction(BlockTexts.Get("SignUp"), "kampklar_sign_up", new JsonObject { ["activityId"] = activity.Id }.ToJsonString()));
        }

        if (offered.Contains("Frameld"))
        {
            actions.Add(new BlockAction(BlockTexts.Get("SignOff"), "kampklar_sign_off",
                new JsonObject { ["activityId"] = activity.Id, ["comment"] = "" }.ToJsonString()));
        }

        return [.. actions];
    }
}
