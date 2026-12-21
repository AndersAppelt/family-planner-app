// Runs the Aula sync by hand.
// Usage:  dotnet run --project src/Aula/Aula.Sync.Runner -- login [--data <folder>]
//         dotnet run --project src/Aula/Aula.Sync.Runner -- status [--data <folder>]
//         dotnet run --project src/Aula/Aula.Sync.Runner -- sync [--data <folder>]
//         dotnet run --project src/Aula/Aula.Sync.Runner -- process [--data <folder>]
//
// login  Opens a browser for you to log in to Aula with MitID, then saves the session to the data folder.
// status Checks that the saved session still works, and saves the cookies Aula refreshed.
//        Exit code 0: logged in; 2: run login (no session, or Aula rejected it); 1: anything else, such as no network.
// sync   Copies new Aula and MinUddannelse data into family.db in the data folder, using the saved session,
//        and downloads new documents attached to messages and posts into its attachments folder.
//        It never logs in: when the session has expired, run login again.
// process Turns the synced raw items in family.db into tables (threads, messages, weekly letters,
//         posts). Never contacts Aula.
//
// The data folder is ~/.family-planner-dev/ unless --data says otherwise. It holds the session, which logs anyone who
// has it in to your Aula, and the family's data, so it is created readable by you only.

using Aula.Sync;
using Family.Core;

const string Usage = "Usage: Aula.Sync.Runner login|status|sync|process [--data <folder>]";

// status's exit code when only a new MitID login helps; scripts that run this runner rely on it.
const int LoginRequired = 2;

return args switch
{
    ["login"] => await LoginAsync(DefaultDataFolder()),
    ["login", "--data", string folder] => await LoginAsync(folder),
    ["status"] => await StatusAsync(DefaultDataFolder()),
    ["status", "--data", string folder] => await StatusAsync(folder),
    ["sync"] => await SyncAsync(DefaultDataFolder()),
    ["sync", "--data", string folder] => await SyncAsync(folder),
    ["process"] => Process(DefaultDataFolder()),
    ["process", "--data", string folder] => Process(folder),
    _ => Fail(Usage),
};

static async Task<int> LoginAsync(string dataFolder) =>
    await new AulaConnector(dataFolder).LoginAsync(Console.WriteLine, CancellationToken.None) switch
    {
        string message => Done(message),
        Error error => Fail($"{error.Code}: {error.Message}"),
    };

static async Task<int> StatusAsync(string dataFolder) =>
    await new AulaConnector(dataFolder).StatusAsync(CancellationToken.None) switch
    {
        LoginStatus { LoginNeeded: false } status => Done(status.Message),
        LoginStatus status => FailWith(LoginRequired, $"{status.Message} Run login to log in again."),
        Error error => Fail($"{error.Code}: {error.Message}"),
    };

static async Task<int> SyncAsync(string dataFolder) =>
    await new AulaConnector(dataFolder).SyncDataAsync(CancellationToken.None) switch
    {
        SyncReport report => Report(report),
        Error error => Fail($"{error.Code}: {error.Message}"),
    };

static int Process(string dataFolder) =>
    new AulaConnector(dataFolder).Process() switch
    {
        string counts => Done(counts),
        Error error => Fail($"{error.Code}: {error.Message}"),
    };

// One line per kind; exit code 1 when any kind failed, or the refreshed session couldn't be saved.
static int Report(SyncReport report)
{
    foreach (string line in report.Lines)
    {
        Console.WriteLine(line);
    }

    foreach (Error error in report.Errors)
    {
        Console.Error.WriteLine($"{error.Code}: {error.Message}");
    }

    return report.Errors.Count == 0 ? 0 : 1;
}

static string DefaultDataFolder() =>
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".family-planner-dev");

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
