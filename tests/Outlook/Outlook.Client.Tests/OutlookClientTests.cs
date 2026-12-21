using System.Net;
using System.Text;
using Family.Core;

namespace Outlook.Client.Tests;

[TestFixture]
public class OutlookClientTests
{
    private static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    private readonly List<HttpRequestMessage> _requests = [];

    [TearDown]
    public void TearDown()
    {
        foreach (HttpRequestMessage request in _requests)
        {
            request.Dispose();
        }

        _requests.Clear();
    }

    [Test]
    public async Task ListCalendars_ReadsEveryCalendar_WithTheToken()
    {
        using OutlookClient client = Client(_ => Json(Sample("calendars.json")));

        List<Calendar> calendars = Unwrap(await client.ListCalendarsAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(calendars, Is.EqualTo(new List<Calendar>
            {
                new("calendar-1", "Calendar", IsDefaultCalendar: true, CanEdit: true),
                new("calendar-2", "Danish holidays", IsDefaultCalendar: false, CanEdit: false),
            }));
            Assert.That(_requests[0].RequestUri!.AbsolutePath, Is.EqualTo("/v1.0/me/calendars"));
            Assert.That(_requests[0].Headers.Authorization?.ToString(), Is.EqualTo("Bearer test-token"));
        });
    }

    [Test]
    public async Task ListCalendars_FollowsTheNextLink()
    {
        const string Next = "https://graph.microsoft.com/v1.0/me/calendars?$skip=1";
        using OutlookClient client = Client(request => request.RequestUri!.Query.Contains("skip")
            ? Json("""{ "value": [ { "id": "b", "name": "B", "isDefaultCalendar": false, "canEdit": true } ] }""")
            : Json($$"""{ "value": [ { "id": "a", "name": "A", "isDefaultCalendar": true, "canEdit": true } ], "@odata.nextLink": "{{Next}}" }"""));

        List<Calendar> calendars = Unwrap(await client.ListCalendarsAsync(CancellationToken.None));

        Assert.That(calendars.Select(calendar => calendar.Id), Is.EqualTo(new[] { "a", "b" }));
    }

    [Test]
    public async Task ListEvents_ReadsOccurrencesAndAllDayEvents()
    {
        using OutlookClient client = Client(_ => Json(Sample("calendarView.json")));

        List<CalendarEvent> events = Unwrap(await client.ListEventsAsync("calendar-1",
            new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.FromHours(1)), new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.FromHours(1)),
            CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Count.EqualTo(2));
            Assert.That(events[0].Type, Is.EqualTo("occurrence"));
            Assert.That(events[0].Start.DateTime, Is.EqualTo(new DateTime(2026, 12, 7, 16, 30, 0)));
            Assert.That(events[0].Location?.DisplayName, Is.EqualTo("Example Swimming Pool"));
            Assert.That((events[0].IsReminderOn, events[0].ReminderMinutesBeforeStart), Is.EqualTo((true, 15)));
            Assert.That(events[0].Body?.Content, Is.EqualTo("Bring a towel."));
            Assert.That(events[1].IsReminderOn, Is.False);
            Assert.That(events[1].IsAllDay, Is.True);
            Assert.That(events[1].Start.DateTime, Is.EqualTo(new DateTime(2026, 12, 12)));
            Assert.That(events[1].End.DateTime, Is.EqualTo(new DateTime(2026, 12, 13)));
        });
    }

    [Test]
    public async Task ListEvents_AsksForThePeriodInTheClientsTimeZone()
    {
        using OutlookClient client = Client(_ => Json("""{ "value": [] }"""));

        _ = Unwrap(await client.ListEventsAsync("calendar/1",
            new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.FromHours(1)), new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.FromHours(1)),
            CancellationToken.None));

        HttpRequestMessage request = _requests[0];
        Assert.Multiple(() =>
        {
            Assert.That(request.RequestUri!.AbsoluteUri, Does.StartWith("https://graph.microsoft.com/v1.0/me/calendars/calendar%2F1/calendarView?"));
            Assert.That(request.RequestUri.Query, Does.Contain("startDateTime=2026-12-07T00%3A00%3A00.0000000%2B01%3A00"));
            Assert.That(request.RequestUri.Query, Does.Contain("endDateTime=2026-12-14T00%3A00%3A00.0000000%2B01%3A00"));
            Assert.That(request.Headers.GetValues("Prefer"), Does.Contain("outlook.timezone=\"Romance Standard Time\""));
            Assert.That(request.Headers.GetValues("Prefer"), Does.Contain("outlook.body-content-type=\"text\""));
            Assert.That(Uri.UnescapeDataString(request.RequestUri.Query), Does.Contain(",body&"));
        });
    }

    [Test]
    public async Task ListCalendars_WithoutASignIn_ReturnsTheErrorAndSendsNothing()
    {
        using OutlookClient client = new(new FakeHandler(Record(_ => Json("{}"))),
            _ => Task.FromResult<Result<string>>(new Error("outlook.sign_in_required", "Not signed in.")), Copenhagen);

        Assert.Multiple(async () =>
        {
            Assert.That(ErrorCode(await client.ListCalendarsAsync(CancellationToken.None)), Is.EqualTo("outlook.sign_in_required"));
            Assert.That(_requests, Is.Empty);
        });
    }

    [TestCase(HttpStatusCode.Unauthorized, "outlook.unauthorized")]
    [TestCase(HttpStatusCode.Forbidden, "outlook.request_failed")]
    [TestCase(HttpStatusCode.NotFound, "outlook.not_found")]
    [TestCase(HttpStatusCode.InternalServerError, "outlook.request_failed")]
    public async Task ListCalendars_FailedRequest_ReturnsAnError(HttpStatusCode status, string code)
    {
        using OutlookClient client = Client(_ => new HttpResponseMessage(status));

        Assert.That(ErrorCode(await client.ListCalendarsAsync(CancellationToken.None)), Is.EqualTo(code));
    }

    [TestCase("""{ "value": [ { "id": "a", "isDefaultCalendar": true, "canEdit": true } ] }""")]
    [TestCase("""{ "value": [ { "id": null, "name": "A", "isDefaultCalendar": true, "canEdit": true } ] }""")]
    [TestCase("not json")]
    public async Task ListCalendars_UnexpectedResponse_ReturnsAnError(string body)
    {
        using OutlookClient client = Client(_ => Json(body));

        Assert.That(ErrorCode(await client.ListCalendarsAsync(CancellationToken.None)), Is.EqualTo("outlook.unexpected_response"));
    }

    private OutlookClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new FakeHandler(Record(respond)), _ => Task.FromResult<Result<string>>("test-token"), Copenhagen);

    private Func<HttpRequestMessage, HttpResponseMessage> Record(Func<HttpRequestMessage, HttpResponseMessage> respond) => request =>
    {
        _requests.Add(request);
        return respond(request);
    };

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Sample(string name) => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", name));

    private static T Unwrap<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"Expected a value, got {error.Code}: {error.Message}"),
    };

    private static string ErrorCode<T>(Result<T> result) where T : notnull => result switch
    {
        T value => throw new AssertionException($"Expected an error, got {value}"),
        Error error => error.Code,
    };
}
