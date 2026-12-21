using Family.Core;

namespace Outlook.Client;

/// <summary>
/// Outlook as a connector: checks the saved Microsoft sign-in and signs in through a browser. Outlook is read live
/// through Microsoft Graph, so there is nothing to sync. The app's client ID (outlook.json) and MSAL's token cache are
/// kept in the data folder.
/// </summary>
public sealed class OutlookConnector : IPeopleConnector
{
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);

    private readonly OutlookDataFolder _folder;
    private readonly Func<OutlookSignIn, OutlookClient> _createClient;

    public OutlookConnector(string dataFolder)
        : this(dataFolder, signIn => new OutlookClient(signIn, TimeZoneInfo.Local))
    {
    }

    // Tests pass a client that answers with sample Graph responses.
    internal OutlookConnector(string dataFolder, Func<OutlookSignIn, OutlookClient> createClient)
    {
        _folder = new OutlookDataFolder(dataFolder);
        _createClient = createClient;
    }

    public string Name => "Outlook";

    public async Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken)
    {
        Result<string> token = _folder.ReadClientId() switch
        {
            Error error => error,
            string clientId => await new OutlookSignIn(clientId, _folder).GetAccessTokenAsync(cancellationToken),
        };
        return token switch
        {
            string => new LoginStatus(LoginNeeded: false, "Signed in: Outlook gave a token without the browser."),
            Error { Code: "outlook.sign_in_required" } error => new LoginStatus(LoginNeeded: true, $"{error.Code}: {error.Message}"),
            Error error => error,
        };
    }

    /// <summary>The account's calendars, read live; a calendar is what an Outlook event refers to.</summary>
    public async Task<Result<IReadOnlyList<AppPerson>>> PeopleAsync(CancellationToken cancellationToken) =>
        _folder.ReadClientId() switch
        {
            Error error => error,
            string clientId => await CalendarsAsync(clientId, cancellationToken),
        };

    private async Task<Result<IReadOnlyList<AppPerson>>> CalendarsAsync(string clientId, CancellationToken cancellationToken)
    {
        using OutlookClient client = _createClient(new OutlookSignIn(clientId, _folder));
        return await client.ListCalendarsAsync(cancellationToken) switch
        {
            Error error => error,
            List<Calendar> calendars => calendars.OrderBy(calendar => calendar.Name).Select(calendar => new AppPerson(calendar.Id, calendar.Name)).ToList(),
        };
    }

    /// <summary>
    /// The events in the assistant's own calendar from <paramref name="start"/> to <paramref name="end"/>, read live with
    /// the saved sign-in, descriptions included. None when the calendar doesn't exist yet; reading never creates it.
    /// </summary>
    public async Task<Result<List<CalendarEvent>>> AssistantEventsAsync(DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken) =>
        _folder.ReadClientId() switch
        {
            Error error => error,
            string clientId => await AssistantEventsAsync(clientId, start, end, cancellationToken),
        };

    private async Task<Result<List<CalendarEvent>>> AssistantEventsAsync(string clientId, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        using OutlookClient client = _createClient(new OutlookSignIn(clientId, _folder));
        return await client.ListCalendarsAsync(cancellationToken) switch
        {
            Error error => error,
            List<Calendar> calendars when calendars.Find(calendar => calendar.Name == OutlookClient.AssistantCalendarName) is Calendar assistant =>
                await client.ListEventsAsync(assistant.Id, start, end, cancellationToken),
            List<Calendar> => new List<CalendarEvent>(),
        };
    }

    /// <summary>Opens the system browser for the user to sign in, and gives up after five minutes.</summary>
    public async Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SignInTimeout);
        Result<string> signedIn = _folder.ReadClientId() switch
        {
            Error error => error,
            string clientId => await new OutlookSignIn(clientId, _folder).SignInAsync(timeout.Token),
        };
        return signedIn switch
        {
            Error error => error,
            string account => $"Signed in as {account}. The sign-in is saved in {_folder.TokenCachePath}.",
        };
    }
}
