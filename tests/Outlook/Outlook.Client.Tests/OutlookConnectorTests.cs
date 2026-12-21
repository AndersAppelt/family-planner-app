using Family.Core;

namespace Outlook.Client.Tests;

[TestFixture]
public class OutlookConnectorTests
{
    private const string ClientId = "00000000-1111-2222-3333-444444444444";

    private string _folder = null!;

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("outlook-connector-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public async Task Status_NoOutlookApp_IsAnError()
    {
        Result<LoginStatus> result = await new OutlookConnector(_folder).StatusAsync(CancellationToken.None);

        Assert.That(ErrorCode(result), Is.EqualTo("outlook.not_configured"));
    }

    [Test]
    public async Task Status_NeverSignedIn_NeedsLogin()
    {
        _ = new OutlookDataFolder(_folder).WriteClientId(ClientId);

        Result<LoginStatus> result = await new OutlookConnector(_folder).StatusAsync(CancellationToken.None);

        LoginStatus status = result switch
        {
            LoginStatus value => value,
            Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
        };
        Assert.Multiple(() =>
        {
            Assert.That(status.LoginNeeded, Is.True);
            Assert.That(status.Message, Does.StartWith("outlook.sign_in_required:"));
        });
    }

    [Test]
    public async Task Login_NoOutlookApp_IsAnErrorWithoutABrowser()
    {
        Result<string> result = await new OutlookConnector(_folder).LoginAsync(_ => { }, CancellationToken.None);

        Assert.That(ErrorCode(result), Is.EqualTo("outlook.not_configured"));
    }

    [Test]
    public async Task People_AreTheCalendarsByName()
    {
        _ = new OutlookDataFolder(_folder).WriteClientId(ClientId);
        string sample = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "calendars.json"));
        OutlookConnector connector = new(_folder, _ => new OutlookClient(
            new FakeHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(sample, System.Text.Encoding.UTF8, "application/json") }),
            _ => Task.FromResult<Result<string>>("test-token"), TimeZoneInfo.Utc));

        Result<IReadOnlyList<AppPerson>> result = await connector.PeopleAsync(CancellationToken.None);

        Assert.That(result switch
        {
            IReadOnlyList<AppPerson> people => people,
            Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
        }, Is.EqualTo(new[] { new AppPerson("calendar-1", "Calendar"), new AppPerson("calendar-2", "Danish holidays") }));
    }

    [Test]
    public async Task People_NoOutlookApp_IsAnError() =>
        Assert.That(ErrorCode(await new OutlookConnector(_folder).PeopleAsync(CancellationToken.None)), Is.EqualTo("outlook.not_configured"));

    [Test]
    public async Task AssistantEvents_AreReadFromTheAssistantsCalendar()
    {
        List<string> urls = [];
        OutlookConnector connector = Connector(request =>
        {
            urls.Add(request.RequestUri!.AbsolutePath);
            return request.RequestUri.AbsolutePath.EndsWith("/calendarView", StringComparison.Ordinal)
                ? Json(Sample("calendarView.json"))
                : Json(WithAssistant);
        });

        Result<List<CalendarEvent>> result = await connector.AssistantEventsAsync(Start, Start.AddDays(28), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Unwrap(result).Select(calendarEvent => calendarEvent.Subject), Is.EqualTo(new[] { "Swimming", "Christmas party" }));
            Assert.That(urls, Is.EqualTo(new[] { "/v1.0/me/calendars", "/v1.0/me/calendars/assistant/calendarView" }));
        });
    }

    [Test]
    public async Task AssistantEvents_NoAssistantCalendar_AreNoneAndNothingIsCreated()
    {
        List<HttpMethod> methods = [];
        OutlookConnector connector = Connector(request =>
        {
            methods.Add(request.Method);
            return Json(Sample("calendars.json"));
        });

        Result<List<CalendarEvent>> result = await connector.AssistantEventsAsync(Start, Start.AddDays(28), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Unwrap(result), Is.Empty);
            Assert.That(methods, Is.EqualTo(new[] { HttpMethod.Get }));
        });
    }

    [Test]
    public async Task AssistantEvents_GraphBusy_IsAnError()
    {
        OutlookConnector connector = Connector(request => request.RequestUri!.AbsolutePath.EndsWith("/calendarView", StringComparison.Ordinal)
            ? new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)
            : Json(WithAssistant));

        Result<List<CalendarEvent>> result = await connector.AssistantEventsAsync(Start, Start.AddDays(28), CancellationToken.None);

        Assert.That(ErrorCode(result), Is.EqualTo("outlook.request_failed"));
    }

    [Test]
    public async Task AssistantEvents_NoOutlookApp_IsAnError() =>
        Assert.That(ErrorCode(await new OutlookConnector(_folder).AssistantEventsAsync(Start, Start.AddDays(28), CancellationToken.None)),
            Is.EqualTo("outlook.not_configured"));

    private const string WithAssistant = """
        { "value": [
          { "id": "family", "name": "Calendar", "isDefaultCalendar": true, "canEdit": true },
          { "id": "assistant", "name": "Familie (assistent)", "isDefaultCalendar": false, "canEdit": true }
        ] }
        """;

    private static readonly DateTimeOffset Start = new(2026, 12, 7, 0, 0, 0, TimeSpan.FromHours(1));

    private OutlookConnector Connector(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _ = new OutlookDataFolder(_folder).WriteClientId(ClientId);
        return new OutlookConnector(_folder, _ => new OutlookClient(new FakeHandler(respond),
            _ => Task.FromResult<Result<string>>("test-token"), TimeZoneInfo.Utc));
    }

    private static string Sample(string name) => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", name));

    private static HttpResponseMessage Json(string body) =>
        new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private static T Unwrap<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string ErrorCode<T>(Result<T> result) where T : notnull => result switch
    {
        T value => $"no error but {value}",
        Error error => error.Code,
    };
}
