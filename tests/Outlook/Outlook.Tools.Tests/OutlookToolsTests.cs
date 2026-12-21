using System.Net;
using System.Text;
using Family.Core;
using ModelContextProtocol.Protocol;
using Outlook.Client;

namespace Outlook.Tools.Tests;

[TestFixture]
public class OutlookToolsTests
{
    private const string Calendars = """
        { "value": [
          { "id": "family", "name": "Family", "isDefaultCalendar": true, "canEdit": true },
          { "id": "holidays", "name": "Holidays", "isDefaultCalendar": false, "canEdit": false }
        ] }
        """;

    private const string FamilyEvents = """
        { "value": [
          { "id": "1", "subject": "Swimming", "isAllDay": false, "isCancelled": false, "isReminderOn": true, "reminderMinutesBeforeStart": 15, "type": "occurrence",
            "start": { "dateTime": "2026-12-07T16:30:00.0000000", "timeZone": "Romance Standard Time" },
            "end": { "dateTime": "2026-12-07T17:30:00.0000000", "timeZone": "Romance Standard Time" },
            "location": { "displayName": "Pool" },
            "body": { "contentType": "text", "content": "Meeting place: Lobby\r\n\r\n  Participants:\r\nAlice Example\r\nBob Example\r\n" } },
          { "id": "2", "subject": "Dentist", "isAllDay": false, "isCancelled": true, "isReminderOn": true, "reminderMinutesBeforeStart": 15, "type": "singleInstance",
            "start": { "dateTime": "2026-12-09T08:00:00.0000000", "timeZone": "Romance Standard Time" },
            "end": { "dateTime": "2026-12-09T08:30:00.0000000", "timeZone": "Romance Standard Time" },
            "location": { "displayName": "" } }
        ] }
        """;

    private const string HolidayEvents = """
        { "value": [
          { "id": "3", "subject": "Winter break", "isAllDay": true, "isCancelled": false, "isReminderOn": true, "reminderMinutesBeforeStart": 15, "type": "singleInstance",
            "start": { "dateTime": "2026-12-08T00:00:00.0000000", "timeZone": "Romance Standard Time" },
            "end": { "dateTime": "2026-12-10T00:00:00.0000000", "timeZone": "Romance Standard Time" },
            "location": null }
        ] }
        """;

    private static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    private static readonly Func<CancellationToken, Task<Result<string>>> NoSignIn =
        _ => throw new AssertionException("No sign-in was expected.");

    // Monday 7 December 2026, 06:00 in Copenhagen.
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 5, 0, 0, TimeSpan.Zero);

    private readonly List<string> _requested = [];

    [SetUp]
    public void SetUp() => _requested.Clear(); // NUnit reuses the fixture between tests

    [Test]
    public async Task ListCalendars_NamesEachWithItsId()
    {
        OutlookTools tools = Tools(Graph());

        CallToolResult result = await tools.ListCalendars(CancellationToken.None);

        Assert.That(Text(result), Is.EqualTo("""
            Outlook calendars:
            - Family, default (id: family)
            - Holidays, read-only (id: holidays)
            """));
    }

    [Test]
    public async Task ListEvents_MergesEveryCalendarInTimeOrder()
    {
        OutlookTools tools = Tools(Graph());

        CallToolResult result = await tools.ListEvents();

        Assert.That(Text(result), Is.EqualTo("""
            Events from 2026-12-07 to 2026-12-13 (times in Central European Standard Time):
            - Mon 2026-12-07 16:30-17:30: Swimming [Family], at Pool
            - Tue 2026-12-08 all day, until Wed 2026-12-09: Winter break [Holidays]
            - Wed 2026-12-09 08:00-08:30: Dentist (cancelled) [Family]
            """));
    }

    [Test]
    public async Task ListEvents_WithDescriptions_ShowsTheirLinesUnderEachEvent()
    {
        OutlookTools tools = Tools(Graph());

        CallToolResult result = await tools.ListEvents(calendarId: "family", withDescriptions: true);

        Assert.That(Text(result), Is.EqualTo("""
            Events from 2026-12-07 to 2026-12-13 (times in Central European Standard Time):
            - Mon 2026-12-07 16:30-17:30: Swimming [Family], at Pool
                Meeting place: Lobby
                Participants:
                Alice Example
                Bob Example
            - Wed 2026-12-09 08:00-08:30: Dentist (cancelled) [Family]
            """));
    }

    [Test]
    public async Task ListEvents_AsksGraphForThePeriodInLocalTime()
    {
        OutlookTools tools = Tools(Graph());

        _ = await tools.ListEvents(from: "2026-12-20", days: 14, calendarId: "family");

        Assert.Multiple(() =>
        {
            Assert.That(_requested.Count(url => url.Contains("calendarView")), Is.EqualTo(1));
            Assert.That(_requested.Last(), Does.Contain("startDateTime=2026-12-20T00%3A00%3A00.0000000%2B01%3A00"));
            Assert.That(_requested.Last(), Does.Contain("endDateTime=2027-01-03T00%3A00%3A00.0000000%2B01%3A00"));
        });
    }

    [Test]
    public async Task ListEvents_ACalendarThatFails_IsNamedAndTheRestAreListed()
    {
        OutlookTools tools = Tools(Graph(holidays: new HttpResponseMessage(HttpStatusCode.Forbidden)));

        CallToolResult result = await tools.ListEvents();

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.Not.True);
            Assert.That(Text(result), Does.Contain("Swimming [Family]"));
            Assert.That(Text(result), Does.EndWith("Could not read the calendar Holidays: outlook.request_failed: Graph answered 403 for calendarView."));
        });
    }

    [Test]
    public async Task ListEvents_NoEvents_SaysSo()
    {
        OutlookTools tools = Tools(Graph(family: Json("""{ "value": [] }"""), holidays: Json("""{ "value": [] }""")));

        CallToolResult result = await tools.ListEvents(from: "2026-12-24", days: 1);

        Assert.That(Text(result), Is.EqualTo("No events from 2026-12-24 to 2026-12-24 (times in Central European Standard Time)."));
    }

    [TestCase(null, 0, null, "outlook.invalid_days:")]
    [TestCase(null, 63, null, "outlook.invalid_days:")]
    [TestCase("7/12/2026", 7, null, "outlook.invalid_date:")]
    [TestCase(null, 7, "nope", "outlook.unknown_calendar:")]
    public async Task ListEvents_InvalidInput_ReturnsAnError(string? from, int days, string? calendarId, string expected)
    {
        OutlookTools tools = Tools(Graph());

        CallToolResult result = await tools.ListEvents(from, days, calendarId);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.StartWith(expected));
        });
    }

    [Test]
    public async Task Tools_WithoutAClient_SayWhy()
    {
        OutlookTools tools = new(new Error("outlook.not_configured", "Run login."), NoSignIn, Copenhagen, new FixedTime(Now));

        CallToolResult calendars = await tools.ListCalendars(CancellationToken.None);
        CallToolResult events = await tools.ListEvents();

        Assert.Multiple(() =>
        {
            Assert.That(calendars.IsError, Is.True);
            Assert.That(Text(calendars), Is.EqualTo("outlook.not_configured: Run login."));
            Assert.That(Text(events), Is.EqualTo("outlook.not_configured: Run login."));
        });
    }

    [Test]
    public async Task SignIn_Succeeds_NamesTheAccount()
    {
        bool canTimeOut = false;
        OutlookTools tools = new(new Error("outlook.sign_in_required", "Not signed in."), cancellationToken =>
        {
            canTimeOut = cancellationToken.CanBeCanceled;
            return Task.FromResult<Result<string>>("parent@example.com");
        }, Copenhagen, new FixedTime(Now));

        CallToolResult result = await tools.SignIn(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.Not.True);
            Assert.That(Text(result), Is.EqualTo("Signed in to Outlook as parent@example.com."));
            Assert.That(canTimeOut, Is.True, "the sign-in must not wait forever");
        });
    }

    [Test]
    public async Task SignIn_Fails_SaysWhy()
    {
        OutlookTools tools = new(new Error("outlook.sign_in_required", "Not signed in."),
            _ => Task.FromResult<Result<string>>(new Error("outlook.sign_in_timeout", "The sign-in was not finished in time.")),
            Copenhagen, new FixedTime(Now));

        CallToolResult result = await tools.SignIn(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Is.EqualTo("outlook.sign_in_timeout: The sign-in was not finished in time."));
        });
    }

    private Func<HttpRequestMessage, HttpResponseMessage> Graph(HttpResponseMessage? family = null, HttpResponseMessage? holidays = null) =>
        request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            _requested.Add(url);
            return url switch
            {
                _ when url.Contains("/calendars/family/") => family ?? Json(FamilyEvents),
                _ when url.Contains("/calendars/holidays/") => holidays ?? Json(HolidayEvents),
                _ => Json(Calendars),
            };
        };

    private static OutlookTools Tools(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new OutlookClient(new FakeHandler(respond), _ => Task.FromResult<Result<string>>("test-token"), Copenhagen),
            NoSignIn, Copenhagen, new FixedTime(Now));

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
