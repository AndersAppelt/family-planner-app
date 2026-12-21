using Aula.Client;
using Aula.Client.Login;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Aula as a connector: checks and refreshes the saved session, logs in with MitID in a browser, syncs Aula and
/// MinUddannelse into family.db (with attached documents in attachments/), and turns the raw items into tables.
/// The session is .aula-session.json in the data folder.
/// </summary>
public sealed class AulaConnector : ISyncingConnector, IPeopleConnector
{
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);

    private readonly string _dataFolder;
    private readonly SessionStore _sessions;
    private readonly Func<SavedSession, AulaClient> _createClient;

    public AulaConnector(string dataFolder)
        : this(dataFolder, saved => new AulaClient(saved.Cookies, saved.ApiVersion))
    {
    }

    // Tests pass a client that answers with sample responses.
    internal AulaConnector(string dataFolder, Func<SavedSession, AulaClient> createClient)
    {
        _dataFolder = dataFolder;
        _sessions = new SessionStore(SessionPath);
        _createClient = createClient;
    }

    public string Name => "Aula";

    private string SessionPath => Path.Combine(_dataFolder, ".aula-session.json");

    private string DatabasePath => Path.Combine(_dataFolder, "family.db");

    public async Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken)
    {
        SavedSession? saved = _sessions.Load();
        if (saved is null)
        {
            return new LoginStatus(LoginNeeded: true, $"aula.no_session: No saved session in {_dataFolder}. Run login first.");
        }

        using AulaClient aula = _createClient(saved);
        return await aula.ConnectAsync(cancellationToken) switch
        {
            Error { Code: "aula.not_logged_in" } error => new LoginStatus(LoginNeeded: true, $"{error.Code}: {error.Message}"),
            Error error => error,
            int => Save(saved with { SavedAt = DateTimeOffset.Now, ApiVersion = aula.ApiVersion, Cookies = aula.ExportCookies() }) switch
            {
                string => new LoginStatus(LoginNeeded: false, $"Logged in to Aula (MitID login on {saved.LoggedInAt:yyyy-MM-dd HH:mm})."),
                Error error => error,
            },
        };
    }

    // shortcut: the MitID login can't be cancelled, only timed out after five minutes; pass the token on if BrowserLogin learns to take one.
    public async Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken) =>
        await BrowserLogin.LoginAsync(LoginTimeout, progress) switch
        {
            Error error => error,
            LoginResult login => await SaveLoginAsync(login, cancellationToken),
        };

    // Checks that Aula's API accepts the new session before saving it, so a broken login isn't kept.
    private async Task<Result<string>> SaveLoginAsync(LoginResult login, CancellationToken cancellationToken)
    {
        using AulaClient client = new(login.Cookies, login.ApiVersion);
        return await client.ConnectAsync(cancellationToken) switch
        {
            Error error => error with { Message = $"Logged in, but Aula's API did not accept the session. {error.Message}" },
            int apiVersion => Save(new SavedSession(DateTimeOffset.Now, DateTimeOffset.Now, apiVersion, client.ExportCookies())) switch
            {
                Error error => error,
                string path => $"Logged in. The session is saved in {path}.",
            },
        };
    }

    /// <summary>Syncs, then turns what is in family.db into tables. Processing runs even if the sync failed.</summary>
    public async Task<Result<SyncReport>> SyncAsync(CancellationToken cancellationToken)
    {
        SyncReport synced = await SyncDataAsync(cancellationToken) switch
        {
            Error error => new SyncReport([], [error]),
            SyncReport report => report,
        };
        SyncReport processed = Process() switch
        {
            Error error => new SyncReport([], [error]),
            string line => new SyncReport([line], []),
        };
        return new SyncReport([.. synced.Lines, .. processed.Lines], [.. synced.Errors, .. processed.Errors]);
    }

    /// <summary>Copies new Aula and MinUddannelse data into family.db with the saved session. Never logs in.</summary>
    public async Task<Result<SyncReport>> SyncDataAsync(CancellationToken cancellationToken)
    {
        SavedSession? saved = _sessions.Load();
        if (saved is null)
        {
            return new Error("aula.no_session", $"No saved session in {_dataFolder}. Run login first.");
        }

        using AulaClient aula = _createClient(saved);
        return await aula.ConnectAsync(cancellationToken) switch
        {
            // Leaves the saved session as it is: a rejected session is no use, and login replaces it.
            Error error => error with { Message = $"{error.Message} Run login to log in again." },
            int => await RunAndSaveAsync(aula, saved),
        };
    }

    private async Task<Result<SyncReport>> RunAndSaveAsync(AulaClient aula, SavedSession saved)
    {
        Result<List<KindResult>> run = AulaStore.Open(DatabasePath) switch
        {
            Error error => error,
            AulaStore store => await RunWithStoreAsync(aula, store, Path.Combine(_dataFolder, "attachments")),
        };
        // Aula refreshes the session cookies as we use them; saving them keeps the session alive for the next run.
        Error[] saveErrors = Save(saved with { SavedAt = DateTimeOffset.Now, ApiVersion = aula.ApiVersion, Cookies = aula.ExportCookies() }) switch
        {
            string => [],
            Error error => [error],
        };
        return run switch
        {
            Error error => error,
            List<KindResult> results => new SyncReport([.. results.SelectMany(Line)], [.. results.SelectMany(Failure), .. saveErrors]),
        };
    }

    private static async Task<Result<List<KindResult>>> RunWithStoreAsync(AulaClient aula, AulaStore store, string attachmentsFolder)
    {
        using AulaStore owned = store;
        using MinUddannelseClient minUddannelse = new();
        return await new SyncRun(aula, minUddannelse, owned, attachmentsFolder).RunAsync();
    }

    private static IEnumerable<string> Line(KindResult result) => result.Result switch
    {
        SyncCounts counts => [$"{result.Kind}: {counts.Inserted} new, {counts.Updated} updated, {counts.Unchanged} unchanged"
                              + (counts.Deleted > 0 ? $", {counts.Deleted} deleted" : "")],
        Error => [],
    };

    private static IEnumerable<Error> Failure(KindResult result) => result.Result switch
    {
        SyncCounts => [],
        Error error => [error with { Message = $"{result.Kind}: {error.Message}" }],
    };

    /// <summary>Turns the synced raw items in family.db into tables. Never contacts Aula.</summary>
    /// <summary>The children and the guardian who logged in, from the processed tables in family.db.</summary>
    public Task<Result<IReadOnlyList<AppPerson>>> PeopleAsync(CancellationToken cancellationToken) =>
        Task.FromResult(AulaStore.Open(DatabasePath) switch
        {
            Error error => error,
            AulaStore store => PeopleOf(store),
        });

    private static Result<IReadOnlyList<AppPerson>> PeopleOf(AulaStore store)
    {
        using AulaStore owned = store;
        return owned.People() switch
        {
            Error error => error,
            List<AppPerson> people => people,
        };
    }

    public Result<string> Process() => AulaStore.Open(DatabasePath) switch
    {
        Error error => error,
        AulaStore store => ProcessWithStore(store),
    };

    private static Result<string> ProcessWithStore(AulaStore store)
    {
        using AulaStore owned = store;
        return new ThreadProcessing(owned).Process() switch
        {
            Error error => error,
            ProcessedCounts counts => new WeeklyLetterProcessing(owned).Process() switch
            {
                Error error => error,
                int letters => new PostProcessing(owned).Process() switch
                {
                    Error error => error,
                    int posts => new CalendarEventProcessing(owned).Process() switch
                    {
                        Error error => error,
                        int events => new ChildProcessing(owned).Process() switch
                        {
                            Error error => error,
                            int children => new GuardianProcessing(owned).Process() switch
                            {
                                Error error => error,
                                int guardians => $"threads: {counts.Threads}, messages: {counts.Messages}, weekly letters: {letters}, " +
                                    $"posts: {posts}, calendar events: {events}, children: {children}, guardians: {guardians}",
                            },
                        },
                    },
                },
            },
        };
    }

    private Result<string> Save(SavedSession session)
    {
        try
        {
            // Readable by the user only; Windows has no Unix modes, and a user's profile folder is private there already.
            _ = OperatingSystem.IsWindows()
                ? Directory.CreateDirectory(_dataFolder)
                : Directory.CreateDirectory(_dataFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _sessions.Save(session);
            return SessionPath;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("aula.save_failed", $"Could not save the session in {_dataFolder}: {exception.Message}");
        }
    }
}
