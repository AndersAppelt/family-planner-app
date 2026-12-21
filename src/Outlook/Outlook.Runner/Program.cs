// Signs in to Outlook by hand.
// Usage:  dotnet run --project src/Outlook/Outlook.Runner -- login [--client-id <id>]
//         dotnet run --project src/Outlook/Outlook.Runner -- status
//
// login   Opens a browser for you to sign in to your Microsoft account, then saves the sign-in (MSAL's token cache)
//         to ~/.family-planner-dev/. The first time, pass the app's client ID (docs/guides/outlook-app-registration.md);
//         it is saved for later runs.
// status  Gets a token without the browser, to check that the saved sign-in still works.
//         Exit code 0: signed in; 2: run login (never signed in, or the sign-in expired); 1: anything else.
// calendars  Lists every calendar with its events for the coming 7 days, in this machine's time zone.
//
// The token cache signs anyone who has it in to the family's calendars, so it is created readable by you only.

using Family.Core;
using Outlook.Client;

const string Usage = "Usage: Outlook.Runner login [--client-id <id>] | status | calendars";

// status's exit code when only a new browser sign-in helps; scripts that run this runner rely on it.
const int LoginRequired = 2;

string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".family-planner-dev");
OutlookDataFolder dataFolder = new(folder);
OutlookConnector connector = new(folder);

return args switch
{
    ["login"] => await LoginAsync(),
    ["login", "--client-id", string clientId] => dataFolder.WriteClientId(clientId) switch
    {
        Error error => Fail($"{error.Code}: {error.Message}"),
        string => await LoginAsync(),
    },
    ["status"] => await StatusAsync(),
    ["calendars"] => await CalendarsAsync(),
    _ => Fail(Usage),
};

async Task<int> CalendarsAsync()
{
    Result<List<string>> lines = dataFolder.ReadClientId() switch
    {
        Error error => error,
        string id => await DescribeCalendarsAsync(new OutlookClient(new OutlookSignIn(id, dataFolder), TimeZoneInfo.Local)),
    };
    return lines switch
    {
        List<string> text => Done(string.Join(Environment.NewLine, text)),
        Error error => Fail($"{error.Code}: {error.Message}"),
    };
}

static async Task<Result<List<string>>> DescribeCalendarsAsync(OutlookClient client)
{
    using OutlookClient owned = client;
    return await owned.ListCalendarsAsync(CancellationToken.None) switch
    {
        Error error => error,
        List<Calendar> calendars => await DescribeEachAsync(owned, calendars, DateTimeOffset.Now.Date),
    };
}

// One calendar at a time, so the first error stops the list.
static async Task<Result<List<string>>> DescribeEachAsync(OutlookClient client, List<Calendar> calendars, DateTime today) =>
    calendars switch
    {
        [] => new List<string>(),
        [Calendar first, .. List<Calendar> rest] => await client.ListEventsAsync(first.Id, today, today.AddDays(7), CancellationToken.None) switch
        {
            Error error => error,
            List<CalendarEvent> events => await DescribeEachAsync(client, rest, today) switch
            {
                Error error => error,
                List<string> others => (List<string>)[Heading(first), .. events.Select(Describe), .. others],
            },
        },
    };

static string Heading(Calendar calendar) =>
    $"{calendar.Name}{(calendar.IsDefaultCalendar ? " (default)" : "")}{(calendar.CanEdit ? "" : " (read-only)")}";

static string Describe(CalendarEvent calendarEvent) =>
    $"  {calendarEvent.Start.DateTime:yyyy-MM-dd} "
    + (calendarEvent.IsAllDay ? "all day    " : $"{calendarEvent.Start.DateTime:HH:mm}-{calendarEvent.End.DateTime:HH:mm}")
    + $" {calendarEvent.Subject}{(calendarEvent.IsCancelled ? " (cancelled)" : "")}";

async Task<int> LoginAsync() => await connector.LoginAsync(Console.WriteLine, CancellationToken.None) switch
{
    string message => Done(message),
    Error error => Fail($"{error.Code}: {error.Message}"),
};

async Task<int> StatusAsync() => await connector.StatusAsync(CancellationToken.None) switch
{
    LoginStatus { LoginNeeded: false } status => Done(status.Message),
    LoginStatus status => FailWith(LoginRequired, status.Message),
    Error error => Fail($"{error.Code}: {error.Message}"),
};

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
