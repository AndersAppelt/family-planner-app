using System.Net;
using System.Text;
using System.Text.Json;
using Family.Core;

namespace Outlook.Client.Tests;

[TestFixture]
public class AssistantCalendarTests
{
    private const string WithAssistant = """
        { "value": [
          { "id": "family", "name": "Calendar", "isDefaultCalendar": true, "canEdit": true },
          { "id": "assistant", "name": "Familie (assistent)", "isDefaultCalendar": false, "canEdit": true }
        ] }
        """;

    private const string WithoutAssistant = """
        { "value": [ { "id": "family", "name": "Calendar", "isDefaultCalendar": true, "canEdit": true } ] }
        """;

    private const string Event = """
        { "id": "event-1", "subject": "Swimming", "isAllDay": false, "isCancelled": false, "isReminderOn": true, "reminderMinutesBeforeStart": 15, "type": "singleInstance",
          "start": { "dateTime": "2026-12-07T16:30:00.0000000", "timeZone": "Romance Standard Time" },
          "end": { "dateTime": "2026-12-07T17:30:00.0000000", "timeZone": "Romance Standard Time" },
          "location": { "displayName": "Pool" } }
        """;

    private static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    private static readonly NewEvent Swimming = new("Swimming", new DateTime(2026, 12, 7, 16, 30, 0), new DateTime(2026, 12, 7, 17, 30, 0),
        Location: "Pool");

    private readonly List<(string Method, string Url, string? Body)> _requests = [];

    [SetUp]
    public void SetUp() => _requests.Clear(); // NUnit reuses the fixture between tests

    [Test]
    public async Task GetAssistantCalendar_FindsItByName()
    {
        using OutlookClient client = Client(_ => Json(WithAssistant));

        Calendar calendar = Unwrap(await client.GetAssistantCalendarAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(calendar.Id, Is.EqualTo("assistant"));
            Assert.That(_requests.Select(request => request.Method), Is.EqualTo(new[] { "GET" }));
        });
    }

    [Test]
    public async Task GetAssistantCalendar_CreatesItWhenMissing()
    {
        using OutlookClient client = Client(request => request.Method == HttpMethod.Post
            ? Json("""{ "id": "new", "name": "Familie (assistent)", "isDefaultCalendar": false, "canEdit": true }""")
            : Json(WithoutAssistant));

        Calendar calendar = Unwrap(await client.GetAssistantCalendarAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(calendar.Id, Is.EqualTo("new"));
            Assert.That(_requests[1].Method, Is.EqualTo("POST"));
            Assert.That(_requests[1].Url, Is.EqualTo("https://graph.microsoft.com/v1.0/me/calendars"));
            Assert.That(_requests[1].Body, Is.EqualTo("""{"name":"Familie (assistent)"}"""));
        });
    }

    [Test]
    public async Task AddEvent_PostsToTheAssistantsCalendarInTheClientsTimeZone()
    {
        using OutlookClient client = Client(request => request.Method == HttpMethod.Post ? Json(Event) : Json(WithAssistant));

        CalendarEvent added = Unwrap(await client.AddEventAsync(Swimming, CancellationToken.None));

        (string method, string url, string? body) = _requests.Last();
        using JsonDocument sent = JsonDocument.Parse(body!);
        Assert.Multiple(() =>
        {
            Assert.That(added.Id, Is.EqualTo("event-1"));
            Assert.That(method, Is.EqualTo("POST"));
            Assert.That(url, Is.EqualTo("https://graph.microsoft.com/v1.0/me/calendars/assistant/events"));
            Assert.That(sent.RootElement.GetProperty("subject").GetString(), Is.EqualTo("Swimming"));
            Assert.That(sent.RootElement.GetProperty("start").GetProperty("dateTime").GetString(), Is.EqualTo("2026-12-07T16:30:00"));
            Assert.That(sent.RootElement.GetProperty("start").GetProperty("timeZone").GetString(), Is.EqualTo("Romance Standard Time"));
            Assert.That(sent.RootElement.GetProperty("isAllDay").GetBoolean(), Is.False);
            Assert.That(sent.RootElement.GetProperty("location").GetProperty("displayName").GetString(), Is.EqualTo("Pool"));
        });
    }

    [Test]
    public async Task AddEvent_WithAnAlert_SendsItAndReadsItBack()
    {
        using OutlookClient client = Client(request => request.Method == HttpMethod.Post ? Json(Event) : Json(WithAssistant));

        CalendarEvent added = Unwrap(await client.AddEventAsync(Swimming with { ReminderMinutes = 15 }, CancellationToken.None));

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.Multiple(() =>
        {
            Assert.That(sent.RootElement.GetProperty("isReminderOn").GetBoolean(), Is.True);
            Assert.That(sent.RootElement.GetProperty("reminderMinutesBeforeStart").GetInt32(), Is.EqualTo(15));
            Assert.That((added.IsReminderOn, added.ReminderMinutesBeforeStart), Is.EqualTo((true, 15)));
        });
    }

    [Test]
    public async Task AddEvent_WithADescription_SendsItAsText()
    {
        using OutlookClient client = Client(request => request.Method == HttpMethod.Post ? Json(Event) : Json(WithAssistant));

        _ = Unwrap(await client.AddEventAsync(Swimming with { Description = "KampKlar 1000001\nMødetid 15:45" }, CancellationToken.None));

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        JsonElement body = sent.RootElement.GetProperty("body");
        Assert.That((body.GetProperty("contentType").GetString(), body.GetProperty("content").GetString()),
            Is.EqualTo(("text", "KampKlar 1000001\nMødetid 15:45")));
    }

    [Test]
    public async Task AddEvent_WithoutAnAlert_TurnsOutlooksDefaultAlertOff()
    {
        using OutlookClient client = Client(request => request.Method == HttpMethod.Post ? Json(Event) : Json(WithAssistant));

        _ = Unwrap(await client.AddEventAsync(Swimming, CancellationToken.None));

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.That(sent.RootElement.GetProperty("isReminderOn").GetBoolean(), Is.False);
    }

    [Test]
    public async Task AddEvent_NegativeAlert_IsRefusedWithoutAnyRequest()
    {
        using OutlookClient client = Client(_ => Json(WithAssistant));

        Result<CalendarEvent> added = await client.AddEventAsync(Swimming with { ReminderMinutes = -5 }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(added), Is.EqualTo("outlook.invalid_event"));
            Assert.That(_requests, Is.Empty);
        });
    }

    [Test]
    public async Task AddEvent_LocalTimes_AreSentWithoutAnOffset()
    {
        using OutlookClient client = Client(request => request.Method == HttpMethod.Post ? Json(Event) : Json(WithAssistant));
        DateTime day = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Local);

        _ = Unwrap(await client.AddEventAsync(new NewEvent("Holiday", day, day.AddDays(1), IsAllDay: true), CancellationToken.None));

        using JsonDocument sent = JsonDocument.Parse(_requests.Last().Body!);
        Assert.Multiple(() =>
        {
            Assert.That(sent.RootElement.GetProperty("start").GetProperty("dateTime").GetString(), Is.EqualTo("2026-12-07T00:00:00"));
            Assert.That(sent.RootElement.GetProperty("end").GetProperty("dateTime").GetString(), Is.EqualTo("2026-12-08T00:00:00"));
        });
    }

    [Test]
    public async Task ChangeEvent_InTheAssistantsCalendar_Patches()
    {
        using OutlookClient client = Client(request => IsAssistantEventList(request)
            ? Json("""{ "value": [ { "id": "other" }, { "id": "event-1" } ] }""")
            : request.Method == HttpMethod.Patch ? Json(Event) : Json(WithAssistant));

        _ = Unwrap(await client.ChangeEventAsync("event-1", Swimming, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(_requests.Last().Method, Is.EqualTo("PATCH"));
            Assert.That(_requests.Last().Url, Is.EqualTo("https://graph.microsoft.com/v1.0/me/events/event-1"));
        });
    }

    [Test]
    public async Task RemoveEvent_InTheAssistantsCalendar_Deletes()
    {
        using OutlookClient client = Client(request => IsAssistantEventList(request)
            ? Json("""{ "value": [ { "id": "other" }, { "id": "event-1" } ] }""")
            : request.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent) : Json(WithAssistant));

        string removed = Unwrap(await client.RemoveEventAsync("event-1", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(removed, Is.EqualTo("event-1"));
            Assert.That(_requests.Last().Method, Is.EqualTo("DELETE"));
            Assert.That(_requests.Last().Url, Is.EqualTo("https://graph.microsoft.com/v1.0/me/events/event-1"));
        });
    }

    [Test]
    public async Task ChangeAndRemove_AnEventInAnotherCalendar_AreRefusedWithoutWriting()
    {
        using OutlookClient client = Client(request => IsAssistantEventList(request)
            ? Json("""{ "value": [ { "id": "other" } ] }""")
            : Json(WithAssistant));

        Result<CalendarEvent> changed = await client.ChangeEventAsync("event-1", Swimming, CancellationToken.None);
        Result<string> removed = await client.RemoveEventAsync("event-1", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(changed), Is.EqualTo("outlook.not_assistant_calendar"));
            Assert.That(ErrorCode(removed), Is.EqualTo("outlook.not_assistant_calendar"));
            Assert.That(_requests.Select(request => request.Method), Is.All.EqualTo("GET"));
        });
    }

    [Test]
    public async Task ChangeEvent_AnswerInUtc_IsMovedToTheClientsTimeZone()
    {
        const string InUtc = """
            { "id": "event-1", "subject": "Swimming", "isAllDay": false, "isCancelled": false, "isReminderOn": true, "reminderMinutesBeforeStart": 15, "type": "singleInstance",
              "start": { "dateTime": "2026-12-07T15:30:00.0000000", "timeZone": "UTC" },
              "end": { "dateTime": "2026-12-07T16:30:00.0000000", "timeZone": "UTC" },
              "location": { "displayName": "Pool" } }
            """;
        using OutlookClient client = Client(request => IsAssistantEventList(request)
            ? Json("""{ "value": [ { "id": "event-1" } ] }""")
            : request.Method == HttpMethod.Patch ? Json(InUtc) : Json(WithAssistant));

        CalendarEvent changed = Unwrap(await client.ChangeEventAsync("event-1", Swimming, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(changed.Start, Is.EqualTo(new EventTime(new DateTime(2026, 12, 7, 16, 30, 0), "Romance Standard Time")));
            Assert.That(changed.End, Is.EqualTo(new EventTime(new DateTime(2026, 12, 7, 17, 30, 0), "Romance Standard Time")));
        });
    }

    [TestCase("", "2026-12-07T16:30", "2026-12-07T17:30", false)]
    [TestCase("Swimming", "2026-12-07T17:30", "2026-12-07T16:30", false)]
    [TestCase("Swimming", "2026-12-07T16:30", "2026-12-07T16:30", false)]
    [TestCase("Holiday", "2026-12-07T08:00", "2026-12-08T00:00", true)]
    public async Task AddEvent_InvalidEvent_IsRefusedWithoutAnyRequest(string subject, string start, string end, bool isAllDay)
    {
        using OutlookClient client = Client(_ => Json(WithAssistant));

        Result<CalendarEvent> added = await client.AddEventAsync(
            new NewEvent(subject, DateTime.Parse(start, System.Globalization.CultureInfo.InvariantCulture),
                DateTime.Parse(end, System.Globalization.CultureInfo.InvariantCulture), isAllDay), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(added), Is.EqualTo("outlook.invalid_event"));
            Assert.That(_requests, Is.Empty);
        });
    }

    private static bool IsAssistantEventList(HttpRequestMessage request) =>
        request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/v1.0/me/calendars/assistant/events";

    private OutlookClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new FakeHandler(request =>
        {
            _requests.Add((request.Method.Method, request.RequestUri!.AbsoluteUri, request.Content?.ReadAsStringAsync().Result));
            return respond(request);
        }), _ => Task.FromResult<Result<string>>("test-token"), Copenhagen);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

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
