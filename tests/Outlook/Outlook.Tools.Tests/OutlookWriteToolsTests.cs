using System.Net;
using System.Text;
using System.Text.Json;
using Family.Core;
using ModelContextProtocol.Protocol;
using Outlook.Client;

namespace Outlook.Tools.Tests;

[TestFixture]
public class OutlookWriteToolsTests
{
    private const string Calendars = """
        { "value": [
          { "id": "family", "name": "Family", "isDefaultCalendar": true, "canEdit": true },
          { "id": "assistant", "name": "Familie (assistent)", "isDefaultCalendar": false, "canEdit": true }
        ] }
        """;

    private const string Swimming = """
        { "id": "event-1", "subject": "Swimming", "isAllDay": false, "isCancelled": false, "isReminderOn": true, "reminderMinutesBeforeStart": 15, "type": "singleInstance",
          "start": { "dateTime": "2026-12-07T16:30:00.0000000", "timeZone": "Romance Standard Time" },
          "end": { "dateTime": "2026-12-07T17:30:00.0000000", "timeZone": "Romance Standard Time" },
          "location": { "displayName": "Pool" } }
        """;

    private const string FamilyDinner = """
        { "id": "event-2", "subject": "Dinner", "isAllDay": false, "isCancelled": false, "isReminderOn": true, "reminderMinutesBeforeStart": 15, "type": "singleInstance",
          "start": { "dateTime": "2026-12-08T18:00:00.0000000", "timeZone": "Romance Standard Time" },
          "end": { "dateTime": "2026-12-08T19:00:00.0000000", "timeZone": "Romance Standard Time" },
          "location": { "displayName": "" } }
        """;

    private static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    private static readonly Func<CancellationToken, Task<Result<string>>> NoSignIn =
        _ => throw new AssertionException("No sign-in was expected.");

    // Monday 7 December 2026, 06:00 in Copenhagen.
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 5, 0, 0, TimeSpan.Zero);

    private readonly List<(string Method, string Path, string? Body)> _requests = [];

    [SetUp]
    public void SetUp() => _requests.Clear(); // NUnit reuses the fixture between tests

    [Test]
    public async Task AddEvent_AddsToTheAssistantsCalendarAndShowsTheId()
    {
        OutlookTools tools = Tools();

        CallToolResult result = await tools.AddEvent("Swimming", "2026-12-07T16:30", "2026-12-07T17:30", place: "Pool");

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.Multiple(() =>
        {
            Assert.That(Text(result), Is.EqualTo("""
                Added in Familie (assistent):
                - Mon 2026-12-07 16:30-17:30: Swimming [Familie (assistent)], at Pool, alert 15 min before (id: event-1)
                """));
            Assert.That(_requests.Last().Path, Is.EqualTo("POST /v1.0/me/calendars/assistant/events"));
            Assert.That(sent.RootElement.GetProperty("start").GetProperty("dateTime").GetString(), Is.EqualTo("2026-12-07T16:30:00"));
        });
    }

    [Test]
    public async Task AddEvent_WithAnAlert_SendsIt()
    {
        OutlookTools tools = Tools();

        _ = await tools.AddEvent("Swimming", "2026-12-07T16:30", "2026-12-07T17:30", reminderMinutes: 30);

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.Multiple(() =>
        {
            Assert.That(sent.RootElement.GetProperty("isReminderOn").GetBoolean(), Is.True);
            Assert.That(sent.RootElement.GetProperty("reminderMinutesBeforeStart").GetInt32(), Is.EqualTo(30));
        });
    }

    [Test]
    public async Task AddEvent_WithADescription_SendsIt()
    {
        OutlookTools tools = Tools();

        _ = await tools.AddEvent("Swimming", "2026-12-07T16:30", "2026-12-07T17:30", description: "KampKlar 1000001");

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.That(sent.RootElement.GetProperty("body").GetProperty("content").GetString(), Is.EqualTo("KampKlar 1000001"));
    }

    [Test]
    public async Task ChangeEvent_WithoutADescription_ClearsIt()
    {
        OutlookTools tools = Tools();

        _ = await tools.ChangeEvent("event-1", "Swimming", "2026-12-07T16:30", "2026-12-07T17:30");

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.That(sent.RootElement.GetProperty("body").GetProperty("content").GetString(), Is.Empty);
    }

    [Test]
    public async Task ChangeEvent_WithoutAnAlert_RemovesIt()
    {
        OutlookTools tools = Tools();

        _ = await tools.ChangeEvent("event-1", "Swimming", "2026-12-07T16:30", "2026-12-07T17:30");

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.Multiple(() =>
        {
            Assert.That(_requests.Last().Path, Does.StartWith("PATCH "));
            Assert.That(sent.RootElement.GetProperty("isReminderOn").GetBoolean(), Is.False);
        });
    }

    [Test]
    public async Task AddEvent_AllDay_TakesTheLastDayAndSendsTheDayAfter()
    {
        OutlookTools tools = Tools();

        _ = await tools.AddEvent("Winter break", "2026-12-12", "2026-12-13", allDay: true);

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.Multiple(() =>
        {
            Assert.That(sent.RootElement.GetProperty("isAllDay").GetBoolean(), Is.True);
            Assert.That(sent.RootElement.GetProperty("start").GetProperty("dateTime").GetString(), Is.EqualTo("2026-12-12T00:00:00"));
            Assert.That(sent.RootElement.GetProperty("end").GetProperty("dateTime").GetString(), Is.EqualTo("2026-12-14T00:00:00"));
        });
    }

    [TestCase("tomorrow", "2026-12-07T17:30", false)]
    [TestCase("2026-12-07T16:30", "17:30", false)]
    [TestCase("2026-12-12T08:00", "2026-12-13", true)]
    public async Task AddEvent_UnreadableTime_IsRefusedWithoutAnyRequest(string start, string end, bool allDay)
    {
        OutlookTools tools = Tools();

        CallToolResult result = await tools.AddEvent("Swimming", start, end, allDay);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.StartWith("outlook.invalid_time:"));
            Assert.That(_requests, Is.Empty);
        });
    }

    [Test]
    public async Task ChangeEvent_InTheAssistantsCalendar_ShowsTheChangedEvent()
    {
        OutlookTools tools = Tools();

        CallToolResult result = await tools.ChangeEvent("event-1", "Swimming", "2026-12-07T16:30", "2026-12-07T17:30", place: "Pool");

        Assert.Multiple(() =>
        {
            Assert.That(Text(result), Does.StartWith("Changed in Familie (assistent):"));
            Assert.That(_requests.Last().Path, Is.EqualTo("PATCH /v1.0/me/events/event-1"));
        });
    }

    [Test]
    public async Task ChangeAndRemove_AnEventInAnotherCalendar_AreRefused()
    {
        OutlookTools tools = Tools();

        CallToolResult changed = await tools.ChangeEvent("event-2", "Dinner", "2026-12-08T18:00", "2026-12-08T20:00");
        CallToolResult removed = await tools.RemoveEvent("event-2");

        Assert.Multiple(() =>
        {
            Assert.That(Text(changed), Does.StartWith("outlook.not_assistant_calendar:"));
            Assert.That(Text(removed), Does.StartWith("outlook.not_assistant_calendar:"));
            Assert.That(_requests.Select(request => request.Method), Is.All.EqualTo("GET"));
        });
    }

    [Test]
    public async Task RemoveEvent_InTheAssistantsCalendar_SaysSo()
    {
        OutlookTools tools = Tools();

        CallToolResult result = await tools.RemoveEvent("event-1");

        Assert.Multiple(() =>
        {
            Assert.That(Text(result), Is.EqualTo("Removed the event from Familie (assistent)."));
            Assert.That(_requests.Last().Path, Is.EqualTo("DELETE /v1.0/me/events/event-1"));
        });
    }

    [Test]
    public async Task ListEvents_ShowsIdsOnlyForTheAssistantsEvents()
    {
        OutlookTools tools = Tools();

        CallToolResult result = await tools.ListEvents();

        Assert.That(Text(result), Is.EqualTo("""
            Events from 2026-12-07 to 2026-12-13 (times in Central European Standard Time):
            - Mon 2026-12-07 16:30-17:30: Swimming [Familie (assistent)], at Pool, alert 15 min before (id: event-1)
            - Tue 2026-12-08 18:00-19:00: Dinner [Family]
            """));
    }

    [Test]
    public async Task WriteTools_WithoutAClient_SayWhy()
    {
        OutlookTools tools = new(new Error("outlook.not_configured", "Run login."), NoSignIn, Copenhagen, new FixedTime(Now));

        CallToolResult added = await tools.AddEvent("Swimming", "2026-12-07T16:30", "2026-12-07T17:30");
        CallToolResult removed = await tools.RemoveEvent("event-1");

        Assert.Multiple(() =>
        {
            Assert.That(Text(added), Is.EqualTo("outlook.not_configured: Run login."));
            Assert.That(Text(removed), Is.EqualTo("outlook.not_configured: Run login."));
        });
    }

    // A small Graph: the family calendar holds the dinner, the assistant's calendar the swimming.
    private HttpResponseMessage Graph(HttpRequestMessage request)
    {
        string path = request.RequestUri!.AbsolutePath;
        _requests.Add((request.Method.Method, $"{request.Method.Method} {path}", request.Content?.ReadAsStringAsync().Result));
        return (request.Method.Method, path) switch
        {
            ("GET", "/v1.0/me/calendars") => Json(Calendars),
            ("GET", "/v1.0/me/calendars/assistant/events") => Json("""{ "value": [ { "id": "event-1" } ] }"""),
            ("GET", "/v1.0/me/calendars/assistant/calendarView") => Json($$"""{ "value": [ {{Swimming}} ] }"""),
            ("GET", "/v1.0/me/calendars/family/calendarView") => Json($$"""{ "value": [ {{FamilyDinner}} ] }"""),
            ("POST", "/v1.0/me/calendars/assistant/events") or ("PATCH", "/v1.0/me/events/event-1") => Json(Swimming),
            ("DELETE", "/v1.0/me/events/event-1") => new HttpResponseMessage(HttpStatusCode.NoContent),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private OutlookTools Tools() =>
        new(new OutlookClient(new FakeHandler(Graph), _ => Task.FromResult<Result<string>>("test-token"), Copenhagen),
            NoSignIn, Copenhagen, new FixedTime(Now));

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
