using Family.Core;
using KampKlar.Client;

namespace KampKlar.Sync;

/// <summary>
/// KampKlar (Mit DBU) as a connector: checks and refreshes the saved session, logs in through a browser, and syncs
/// every child's activities into family.db. The session is .kampklar-session.json in the data folder.
/// </summary>
public sealed class KampKlarConnector : ISyncingConnector, IPeopleConnector
{
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);

    private readonly SessionStore _sessions;
    private readonly string _databasePath;
    private readonly Func<IEnumerable<SessionCookie>, KampKlarClient> _createClient;

    public KampKlarConnector(string dataFolder)
        : this(dataFolder, cookies => new KampKlarClient(cookies))
    {
    }

    // Tests pass a client that answers with sample pages.
    internal KampKlarConnector(string dataFolder, Func<IEnumerable<SessionCookie>, KampKlarClient> createClient)
    {
        _sessions = new SessionStore(Path.Combine(dataFolder, ".kampklar-session.json"));
        _databasePath = Path.Combine(dataFolder, "family.db");
        _createClient = createClient;
    }

    public string Name => "KampKlar";

    /// <summary>The children synced so far. KampKlar has no id for a child, so its name is the id.</summary>
    public Task<Result<IReadOnlyList<AppPerson>>> PeopleAsync(CancellationToken cancellationToken) =>
        Task.FromResult(KampKlarStore.Open(_databasePath) switch
        {
            Error error => error,
            KampKlarStore store => ChildrenOf(store),
        });

    private static Result<IReadOnlyList<AppPerson>> ChildrenOf(KampKlarStore store)
    {
        using KampKlarStore owned = store;
        return owned.Children() switch
        {
            Error error => error,
            List<StoredChild> children => children.Select(child => new AppPerson(child.Name, child.Name)).ToList(),
        };
    }

    public async Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken) => _sessions.Load() switch
    {
        Error error => new LoginStatus(LoginNeeded: true, $"{error.Code}: {error.Message}"),
        KampKlarSession session => await CheckAsync(session, cancellationToken),
    };

    // Saves the cookies mit.dbu.dk refreshed, so checking keeps the login alive.
    private async Task<Result<LoginStatus>> CheckAsync(KampKlarSession session, CancellationToken cancellationToken)
    {
        using KampKlarClient client = _createClient(session.Cookies);
        Result<KampKlarSession> checkedSession = await client.CheckSessionAsync(cancellationToken) switch
        {
            Error error => error,
            List<SessionCookie> cookies => _sessions.Save(session with { Cookies = cookies }),
        };
        return checkedSession switch
        {
            KampKlarSession => new LoginStatus(LoginNeeded: false, $"Logged in to Mit DBU (login on {session.LoggedInAt:yyyy-MM-dd HH:mm})."),
            Error { Code: "kampklar.not_logged_in" } error => new LoginStatus(LoginNeeded: true, $"{error.Code}: {error.Message}"),
            Error error => error,
        };
    }

    // shortcut: the browser login can't be cancelled, only timed out after five minutes; pass the token on if BrowserLogin learns to take one.
    public async Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(_sessions.Path)!);
        return await BrowserLogin.LoginAsync(LoginTimeout, progress) switch
        {
            Error error => error,
            List<SessionCookie> cookies => _sessions.Save(new KampKlarSession(DateTimeOffset.Now, cookies)) switch
            {
                Error error => error,
                KampKlarSession => $"Logged in to Mit DBU. The session is saved in {_sessions.Path}.",
            },
        };
    }

    public async Task<Result<SyncReport>> SyncAsync(CancellationToken cancellationToken) => _sessions.Load() switch
    {
        Error error => error,
        KampKlarSession session => await SyncWithSessionAsync(session, cancellationToken),
    };

    private async Task<Result<SyncReport>> SyncWithSessionAsync(KampKlarSession session, CancellationToken cancellationToken)
    {
        using KampKlarClient client = _createClient(session.Cookies);
        Result<List<ChildResult>> run = KampKlarStore.Open(_databasePath) switch
        {
            Error error => error,
            KampKlarStore opened => await RunWithStoreAsync(client, opened, cancellationToken),
        };
        // Keeps the cookies mit.dbu.dk refreshed, so regular syncs keep the login alive. Best effort: the sync's result
        // stands either way, and a failed save only means the old cookies are used next time.
        _ = _sessions.Save(session with { Cookies = client.ExportCookies() });
        return run switch
        {
            Error error => error,
            List<ChildResult> results => new SyncReport([.. results.SelectMany(Line)], [.. results.SelectMany(Failure)]),
        };
    }

    private static async Task<Result<List<ChildResult>>> RunWithStoreAsync(KampKlarClient client, KampKlarStore opened, CancellationToken cancellationToken)
    {
        using KampKlarStore store = opened;
        return await new KampKlarSync(client, store).RunAsync(cancellationToken);
    }

    private static IEnumerable<string> Line(ChildResult result) => result.Result switch
    {
        SyncCounts counts => [$"{result.Child}: {counts.Activities} activities; {counts.Added} added, {counts.Changed} changed, {counts.Removed} removed."],
        Error => [],
    };

    private static IEnumerable<Error> Failure(ChildResult result) => result.Result switch
    {
        SyncCounts => [],
        Error error => [error with { Message = $"{result.Child}: {error.Message}" }],
    };
}
