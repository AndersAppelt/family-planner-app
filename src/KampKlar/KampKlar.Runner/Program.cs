// Logs in to KampKlar (Mit DBU) by hand.
// Usage:  dotnet run --project src/KampKlar/KampKlar.Runner -- login
//         dotnet run --project src/KampKlar/KampKlar.Runner -- status
//         dotnet run --project src/KampKlar/KampKlar.Runner -- activities
//         dotnet run --project src/KampKlar/KampKlar.Runner -- activity <id>
//         dotnet run --project src/KampKlar/KampKlar.Runner -- sync
//         dotnet run --project src/KampKlar/KampKlar.Runner -- reply <id> <reply> [comment]
//
// login   Opens a browser for you to log in to Mit DBU with your DBU username and password, then saves the session
//         cookies to ~/.family-planner-dev/.kampklar-session.json. The password is never seen or saved.
// status  Checks that mit.dbu.dk still accepts the saved session, and saves the cookies it refreshed.
//         Exit code 0: logged in; 2: run login (no session, or it has ended); 1: anything else, such as no network.
// activities  Lists each child's activities on their team page, with the child's own status. A check by hand.
// activity    Shows one activity's details (an id from activities): the replies the child can give, and who has which
//             status. A check by hand.
// sync        Reads every child's activities with their details into ~/.family-planner-dev/family.db, logging what changed
//             since the last sync (see docs/features/kampklar-connector.md). It never logs in: if the session has
//             ended, it exits 2 like status.
// reply       Gives one of the replies `activity` lists ("Tilmeld", "Frameld", "Til rådighed") on that activity, with an
//             optional comment only the coaches see. This changes the child's real sign-up, and the coaches see it.
//
// The session file logs anyone who has it in to the children's football, so it is created readable by you only.

using Family.Core;
using KampKlar.Client;
using KampKlar.Sync;

const string Usage = "Usage: KampKlar.Runner login | status | activities | activity <id> | sync | reply <id> <reply> [comment]";

// status's exit code when only a new login helps; scripts that run this runner rely on it.
const int LoginRequired = 2;

string dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".family-planner-dev");
SessionStore store = new(Path.Combine(dataFolder, ".kampklar-session.json"));
KampKlarConnector connector = new(dataFolder);

return args switch
{
    ["login"] => await LoginAsync(),
    ["status"] => await StatusAsync(),
    ["activities"] => await ActivitiesAsync(),
    ["sync"] => await SyncAsync(),
    ["activity", string id] when long.TryParse(id, out long activityId) => await ActivityAsync(activityId),
    ["reply", string id, string reply] when long.TryParse(id, out long activityId) => await ReplyAsync(activityId, reply, null),
    ["reply", string id, string reply, string comment] when long.TryParse(id, out long activityId) => await ReplyAsync(activityId, reply, comment),
    _ => Fail(Usage),
};

async Task<int> LoginAsync() => await connector.LoginAsync(Console.WriteLine, CancellationToken.None) switch
{
    string message => Done(message),
    Error error => Fail($"{error.Code}: {error.Message}"),
};

async Task<int> StatusAsync() => await connector.StatusAsync(CancellationToken.None) switch
{
    LoginStatus { LoginNeeded: false } status => Done(status.Message),
    LoginStatus status => FailWith(LoginRequired, $"{status.Message} Run login to log in again."),
    Error error => Fail($"{error.Code}: {error.Message}"),
};

Task<int> ActivitiesAsync() => ReportAsync(DescribeChildrenAsync);

Task<int> ActivityAsync(long activityId) => ReportAsync(session => DescribeActivityAsync(session, activityId));

Task<int> ReplyAsync(long activityId, string reply, string? comment) => ReportAsync(session => ReplyAsChildAsync(session, activityId, reply, comment));

async Task<int> ReportAsync(Func<KampKlarSession, Task<Result<List<string>>>> describe)
{
    Result<List<string>> lines = store.Load() switch
    {
        Error error => error,
        KampKlarSession session => await describe(session),
    };
    return lines switch
    {
        List<string> text => Done(string.Join(Environment.NewLine, text)),
        Error { Code: "kampklar.not_logged_in" or "kampklar.no_session" } error => FailWith(LoginRequired, $"{error.Code}: {error.Message}"),
        Error error => Fail($"{error.Code}: {error.Message}"),
    };
}

static async Task<Result<List<string>>> DescribeChildrenAsync(KampKlarSession session)
{
    using KampKlarClient client = new(session.Cookies);
    return await client.ListChildrenAsync(CancellationToken.None) switch
    {
        Error error => error,
        List<Child> children => await DescribeEachAsync(client, children),
    };
}

// One child at a time: the selected child lives in mit.dbu.dk's session, and the first error stops the list.
static async Task<Result<List<string>>> DescribeEachAsync(KampKlarClient client, List<Child> children) =>
    children switch
    {
        [] => new List<string>(),
        [Child first, .. List<Child> rest] => await client.GetTeamPageAsync(first, CancellationToken.None) switch
        {
            Error error => error,
            TeamPage team => await DescribeEachAsync(client, rest) switch
            {
                Error error => error,
                List<string> others => (List<string>)[$"{first.Name}: {team.Team}, {team.Club}", .. team.Activities.Select(Describe), .. others],
            },
        },
    };

async Task<int> SyncAsync() => await connector.SyncAsync(CancellationToken.None) switch
{
    SyncReport report => Report(report),
    Error { Code: "kampklar.not_logged_in" or "kampklar.no_session" } error => FailWith(LoginRequired, $"{error.Code}: {error.Message}"),
    Error error => Fail($"{error.Code}: {error.Message}"),
};

// One line per child; exit 1 if any child failed, 2 if the session ended on the way.
static int Report(SyncReport report)
{
    foreach (string line in report.Lines)
    {
        Console.WriteLine(line);
    }

    int exitCode = 0;
    foreach (Error error in report.Errors)
    {
        exitCode = Math.Max(exitCode, FailWith(error.Code == "kampklar.not_logged_in" ? LoginRequired : 1, $"{error.Code}: {error.Message}"));
    }

    return exitCode;
}

// Finds the child whose team page lists the activity, then reads the activity as that child.
static async Task<Result<List<string>>> DescribeActivityAsync(KampKlarSession session, long activityId)
{
    using KampKlarClient client = new(session.Cookies);
    return await client.ListChildrenAsync(CancellationToken.None) switch
    {
        Error error => error,
        List<Child> children => await FindChildAsync(client, children, activityId) switch
        {
            Error error => error,
            Child child => await client.GetActivityDetailsAsync(child, activityId, CancellationToken.None) switch
            {
                Error error => error,
                ActivityDetails details => (List<string>)[
                    $"{child.Name}: activity {details.Id}",
                    $"  Status: {details.StatusInfo ?? "(no sentence)"}",
                    $"  Replies now: {(details.Replies.Count == 0 ? "none (sign-up closed?)" : string.Join(", ", details.Replies))}",
                    .. details.Participants.GroupBy(person => person.Status).Select(group =>
                        $"  {group.Key}: {string.Join(", ", group.Select(person => person.Name + (person.IsCoach ? " (coach)" : "")))}"),
                ],
            },
        },
    };
}

static async Task<Result<List<string>>> ReplyAsChildAsync(KampKlarSession session, long activityId, string reply, string? comment)
{
    using KampKlarClient client = new(session.Cookies);
    return await client.ListChildrenAsync(CancellationToken.None) switch
    {
        Error error => error,
        List<Child> children => await FindChildAsync(client, children, activityId) switch
        {
            Error error => error,
            Child child => await client.ReplyAsync(child, activityId, reply, comment, CancellationToken.None) switch
            {
                Error error => error,
                ActivityDetails details => (List<string>)[
                    $"{child.Name}: replied \"{reply}\" on activity {details.Id}.",
                    $"  Status: {details.StatusInfo ?? "(no sentence)"}",
                    $"  Replies now: {(details.Replies.Count == 0 ? "none" : string.Join(", ", details.Replies))}",
                ],
            },
        },
    };
}

static async Task<Result<Child>> FindChildAsync(KampKlarClient client, List<Child> children, long activityId) =>
    children switch
    {
        [] => new Error("runner.unknown_activity", $"No child's team page lists activity {activityId}."),
        [Child first, .. List<Child> rest] => await client.GetTeamPageAsync(first, CancellationToken.None) switch
        {
            Error error => error,
            TeamPage team when team.Activities.Any(activity => activity.Id == activityId) => first,
            TeamPage => await FindChildAsync(client, rest, activityId),
        },
    };

static string Describe(Activity activity) =>
    $"  {activity.Id} {activity.Date:yyyy-MM-dd} {activity.Start:HH:mm}-{activity.End:HH:mm} {activity.Type}: {activity.Title} [{activity.MyStatus}]"
    + (activity.MeetingTime is TimeOnly meeting ? $" meet {meeting:HH:mm}" : "")
    + (activity.MeetingPlace is string place ? $" at {place}" : "")
    + (activity.Pool is string pool ? $", {pool}" : "")
    + (activity.Counts.Count > 0 ? $" ({string.Join(", ", activity.Counts.Select(count => $"{count.Status} {count.Count}"))})" : "");

static int Done(string message)
{
    Console.WriteLine(message);
    return 0;
}

static int Fail(string message) => FailWith(1, message);

static int FailWith(int exitCode, string message)
{
    Console.Error.WriteLine(message);
    return exitCode;
}
