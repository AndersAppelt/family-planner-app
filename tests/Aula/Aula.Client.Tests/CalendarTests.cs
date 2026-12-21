using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class CalendarTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "calendar.getEventsByProfileIdsAndResourceIds.json"));

    private static readonly SavedCookie CsrfCookie = new("Csrfp-Token", "csrf-test", ".aula.dk", "/", -1, Secure: true, HttpOnly: false);

    [Test]
    public async Task GetCalendarEventsAsync_SampleResponse_ReadsEvents()
    {
        using AulaClient client = ClientAnswering(_ => SampleBody);

        List<CalendarEvent> events = await client.GetCalendarEventsAsync([1001, 1002], new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)) switch
        {
            List<CalendarEvent> value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(events.Select(item => item.Type), Is.EqualTo(new[] { "lesson", "presence_holiday", "school_home_meeting" }));
        Assert.That(events[0].Id, Is.EqualTo(61001));
        Assert.That(events[0].Title, Is.EqualTo("Test fag"));
        Assert.That(events[0].StartDateTime, Is.EqualTo(new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.FromHours(1))));
        Assert.That(events[0].EndDateTime, Is.EqualTo(new DateTimeOffset(2026, 12, 7, 8, 45, 0, TimeSpan.FromHours(1))));
        Assert.That(events[0].PrimaryResourceText, Is.EqualTo("Test Lokale 1"));
        Assert.That(events[1].AllDay, Is.True);
        Assert.That(events[1].PrimaryResourceText, Is.Null);
        Assert.That(events[2].BelongsToProfiles, Is.EqualTo(new[] { 1001, 1002 }));
    }

    // Danish local times, winter (+01:00) and summer (+02:00), as the Aula web app sends them.
    [TestCase(2026, 12, 1, 2026, 12, 31, "2026-12-01 00:00:00.0000+01:00", "2026-12-31 23:59:59.9990+01:00")]
    [TestCase(2026, 6, 1, 2026, 6, 1, "2026-06-01 00:00:00.0000+02:00", "2026-06-01 23:59:59.9990+02:00")]
    public async Task GetCalendarEventsAsync_PostsTheWebAppsBody(int fromYear, int fromMonth, int fromDay, int toYear, int toMonth, int toDay,
        string start, string end)
    {
        (string? Url, string Body)? sent = null;
        using AulaClient client = ClientAnswering(request =>
        {
            sent = (request.RequestUri?.PathAndQuery, request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return SampleBody;
        });

        _ = await client.GetCalendarEventsJsonAsync([1001, 1002], new DateOnly(fromYear, fromMonth, fromDay), new DateOnly(toYear, toMonth, toDay)); // only the request matters here

        Assert.That(sent?.Url, Is.EqualTo("/api/v21/?method=calendar.getEventsByProfileIdsAndResourceIds"));
        // Compared as JSON: the serializer escapes "+" as \u002B, which Aula accepts.
        Assert.That(JsonNode.DeepEquals(JsonNode.Parse(sent?.Body ?? "null"),
            JsonNode.Parse($$"""{"instProfileIds":[1001,1002],"resourceIds":[],"start":"{{start}}","end":"{{end}}"}""")), Is.True, sent?.Body);
    }

    // 31 days is the most Aula answers; a longer range gets HTTP 403 from Aula.
    [TestCase(2026, 12, 1, 2027, 1, 1)]
    [TestCase(2026, 12, 2, 2026, 12, 1)]
    public async Task GetCalendarEventsAsync_RangeAulaRefuses_ReturnsErrorWithoutCallingAula(int fromYear, int fromMonth, int fromDay,
        int toYear, int toMonth, int toDay)
    {
        int calls = 0;
        using AulaClient client = ClientAnswering(_ =>
        {
            calls++;
            return SampleBody;
        });

        string? code = await client.GetCalendarEventsAsync([1001], new DateOnly(fromYear, fromMonth, fromDay), new DateOnly(toYear, toMonth, toDay)) switch
        {
            List<CalendarEvent> => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.calendar_range"));
        Assert.That(calls, Is.Zero);
    }

    [Test]
    public async Task GetCalendarEventsAsync_SampleResponse_PassesStrictOptions()
    {
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient client = ClientAnswering(_ => SampleBody, strict);

        string? errorMessage = await client.GetCalendarEventsAsync([1001], new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)) switch
        {
            List<CalendarEvent> => null,
            Error error => error.Message,
        };

        Assert.That(errorMessage, Is.Null);
    }

    private static AulaClient ClientAnswering(Func<HttpRequestMessage, string> respond, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(request => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request)) }),
            apiVersion: 21, serializerOptions, cookies: [CsrfCookie]);
}
