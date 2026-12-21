using System.ComponentModel;
using Family.Core;
using KampKlar.Client;
using KampKlar.Sync;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace KampKlar.Tools;

/// <summary>
/// KampKlar's write tools: they reply on mit.dbu.dk with the saved login, then sync the child so family.db shows the
/// new status. Coaches see every reply, so the tools are marked destructive and open world and the host asks first.
/// When the login has ended they say how to log in; <c>kampklar_log_in</c> opens the browser for the user to do so.
/// </summary>
[McpServerToolType]
public sealed class KampKlarSignUpTools(string databasePath, SessionStore sessions,
    Func<IEnumerable<SessionCookie>, KampKlarClient>? newClient = null, TimeProvider? timeProvider = null,
    Func<Task<Result<List<SessionCookie>>>>? logIn = null)
{
    private const string LoginHint = "Log in to Mit DBU first: ask the user to log in with kampklar_log_in, or run dotnet run --project src/Family/Family.Runner -- sync.";
    private readonly Func<IEnumerable<SessionCookie>, KampKlarClient> _newClient = newClient ?? (cookies => new KampKlarClient(cookies));
    // Opens the browser for the user to log in; tests pass a fake.
    private readonly Func<Task<Result<List<SessionCookie>>>> _logIn = logIn ?? (() => BrowserLogin.LoginAsync(TimeSpan.FromMinutes(5)));
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    // "log in", not "sign in": kampklar_sign_up and kampklar_sign_off are replies to activities.
    [McpServerTool(Name = "kampklar_log_in", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Opens a browser window on the user's computer to log in to Mit DBU with their DBU username and " +
        "password, waits up to 5 minutes for them to finish, and saves the login so kampklar_sign_up and " +
        "kampklar_sign_off work again. Call it only when the user asks to log in, for example after a " +
        "kampklar.not_logged_in or kampklar.no_session error. It does not sync: the activities stay as the last sync left them.")]
    public async Task<CallToolResult> LogIn() =>
        await _logIn() switch
        {
            Error error => Failed(error),
            List<SessionCookie> cookies => sessions.Save(new KampKlarSession(_timeProvider.GetLocalNow(), cookies)) switch
            {
                Error error => Failed(error),
                KampKlarSession => new CallToolResult { Content = [new TextContentBlock { Text = "Logged in to Mit DBU. The login is saved." }] },
            },
        };

    [McpServerTool(Name = "kampklar_sign_up", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Signs a child up for a KampKlar activity on mit.dbu.dk: replies \"Tilmeld\", or \"Til rådighed\" " +
        "(available) where the coaches pick the players. The coaches see the reply. Check the activity with " +
        "kampklar_read_activity and ask the family first. Needs a Mit DBU login of under two days.")]
    public Task<CallToolResult> SignUp(
        [Description("The activity's id, from kampklar_list_activities.")] long activityId,
        [Description("Optional comment; only the coaches see it.")] string? comment = null,
        CancellationToken cancellationToken = default) =>
        ReplyAsync(activityId, ["Tilmeld", "Til rådighed"], comment, cancellationToken);

    [McpServerTool(Name = "kampklar_sign_off", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Signs a child off a KampKlar activity on mit.dbu.dk (\"Frameld\"), with an optional comment for the " +
        "coaches saying why. The coaches see the reply. Ask the family first, and whether to give a reason. Needs a " +
        "Mit DBU login of under two days.")]
    public Task<CallToolResult> SignOff(
        [Description("The activity's id, from kampklar_list_activities.")] long activityId,
        [Description("Optional: why the child can't come, such as \"Til fødselsdag\"; only the coaches see it.")] string? comment = null,
        CancellationToken cancellationToken = default) =>
        ReplyAsync(activityId, ["Frameld"], comment, cancellationToken);

    private async Task<CallToolResult> ReplyAsync(long activityId, string[] wanted, string? comment, CancellationToken cancellationToken)
    {
        if (!File.Exists(databasePath))
        {
            return Failed(new Error("kampklar.no_data", $"There is no KampKlar data at {databasePath}. Run KampKlar.Runner login and sync first."));
        }

        Result<string> answer = KampKlarStore.Open(databasePath, _timeProvider) switch
        {
            Error error => error,
            KampKlarStore store => await ReplyWithStoreAsync(store, activityId, wanted, comment, cancellationToken),
        };
        return answer switch
        {
            Error error => Failed(error),
            string text => new CallToolResult { Content = [new TextContentBlock { Text = text }] },
        };
    }

    private async Task<Result<string>> ReplyWithStoreAsync(KampKlarStore opened, long activityId, string[] wanted, string? comment,
        CancellationToken cancellationToken)
    {
        using KampKlarStore store = opened;
        return store.Activity(activityId) switch
        {
            Error error => error,
            List<StoredActivity> and [StoredActivity activity] => await ReplyAsChildAsync(store, activity, wanted, comment, cancellationToken),
            // shortcut: siblings on one team share activity ids; add a child parameter if that ever happens.
            List<StoredActivity> { Count: > 1 } => new Error("kampklar.ambiguous_activity",
                $"Activity {activityId} is listed for more than one child; reply in KampKlar itself."),
            List<StoredActivity> => new Error("kampklar.unknown_activity", $"No KampKlar activity has id {activityId}. Get ids from kampklar_list_activities."),
        };
    }

    // The reply is picked from what the last sync saw; the client checks it against the live page.
    private async Task<Result<string>> ReplyAsChildAsync(KampKlarStore store, StoredActivity activity, string[] wanted, string? comment,
        CancellationToken cancellationToken)
    {
        string[] offered = activity.Replies.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        if (wanted.FirstOrDefault(offered.Contains) is not string reply)
        {
            return new Error("kampklar.reply_not_offered", $"Activity {activity.Id} offered {(offered.Length == 0 ? "no replies (sign-up closed?)" :
                string.Join(", ", offered))} at the last sync, not {string.Join(" or ", wanted)}.");
        }

        return sessions.Load() switch
        {
            Error error => new Error(error.Code, $"{error.Message} {LoginHint}"),
            KampKlarSession session => await ReplyWithSessionAsync(store, session, activity, reply, comment, cancellationToken),
        };
    }

    private async Task<Result<string>> ReplyWithSessionAsync(KampKlarStore store, KampKlarSession session, StoredActivity activity, string reply,
        string? comment, CancellationToken cancellationToken)
    {
        using KampKlarClient client = _newClient(session.Cookies);
        Result<string> answer = await client.ListChildrenAsync(cancellationToken) switch
        {
            Error error => error,
            List<Child> children => children.FirstOrDefault(child => child.Name == activity.Child) is Child child
                ? await ReplyAndSyncAsync(client, store, child, activity, reply, comment, cancellationToken)
                : new Error("kampklar.unknown_child", $"KampKlar no longer lists {activity.Child}. Sync and try again."),
        };
        _ = sessions.Save(session with { Cookies = client.ExportCookies() }); // best effort: refreshed cookies keep the login alive
        return answer switch
        {
            Error { Code: "kampklar.not_logged_in" } error => new Error(error.Code, $"{error.Message} {LoginHint}"),
            Error error => error,
            string text => text,
        };
    }

    private async Task<Result<string>> ReplyAndSyncAsync(KampKlarClient client, KampKlarStore store, Child child, StoredActivity activity,
        string reply, string? comment, CancellationToken cancellationToken) =>
        await client.ReplyAsync(child, activity.Id, reply, comment, cancellationToken) switch
        {
            Error error => error,
            ActivityDetails details => $"Replied \"{reply}\" for {child.Name} on [{activity.Id}] {activity.Title}, {activity.Date}" +
                $"{(string.IsNullOrWhiteSpace(comment) ? "" : ", with a comment for the coaches")}. KampKlar now says: " +
                $"{details.StatusInfo ?? "(no status sentence)"}; replies now: {(details.Replies.Count == 0 ? "none" : string.Join(", ", details.Replies))}." +
                (await new KampKlarSync(client, store, _timeProvider).SyncChildAsync(child, cancellationToken) switch
                {
                    Error error => $" Updating family.db failed ({error.Code}: {error.Message}); the next sync will.",
                    SyncCounts => " family.db is updated.",
                }),
        };

    private static CallToolResult Failed(Error error) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = $"{error.Code}: {error.Message}" }] };
}
