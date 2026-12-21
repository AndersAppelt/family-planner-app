using System.Net;
using System.Text.Json;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class MinUddannelseClientTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "minuddannelse.ugebrev.json"));

    private static readonly DateOnly Day = new(2026, 12, 2);

    [Test]
    public async Task GetWeeklyLettersAsync_SampleResponse_ReadsLettersPerChild()
    {
        using MinUddannelseClient client = ClientAnswering(SampleBody);

        WeeklyLetters letters = await client.GetWeeklyLettersAsync("test-token", "testforaelder01", ["testbarn01", "testbarn02"], Day) switch
        {
            WeeklyLetters value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(letters.Children.Select(child => child.UniLogin), Is.EqualTo(new[] { "testbarn01", "testbarn02" }));
        WeeklyLetterInstitution institution = letters.Children[0].Institutions.Single();
        Assert.That((institution.Code, institution.Name), Is.EqualTo((100001, "Testskolen")));
        WeeklyLetter letter = institution.Letters.Single();
        Assert.That((letter.Week, letter.GroupId, letter.GroupName), Is.EqualTo((49, 81001, "3.A")));
        Assert.That(letter.Html, Does.StartWith("<p>Test:"));
        Assert.That(letters.Children[1].Institutions.Single().Letters, Is.Empty);
    }

    [Test]
    public async Task GetWeeklyLettersAsync_SendsTheWeekTheUserIdsAndTheTokenAsBearer()
    {
        (string? Url, string? Authorization)? sent = null;
        using MinUddannelseClient client = new(new FakeHandler(request =>
        {
            sent = (request.RequestUri?.ToString(), request.Headers.Authorization?.ToString());
            return Reply(HttpStatusCode.OK, SampleBody);
        }));

        _ = await client.GetWeeklyLettersAsync("test-token", "testforaelder01", ["testbarn01", "testbarn02"], Day); // only the request matters here

        Assert.That(sent, Is.EqualTo((
            "https://api.minuddannelse.net/aula/ugebrev?assuranceLevel=2&childFilter=testbarn01%2Ctestbarn02"
            + "&currentWeekNumber=2026-W49&isMobileApp=false&placement=narrow&sessionUUID=testforaelder01&userProfile=guardian",
            "Bearer test-token")));
    }

    [TestCase("2026-12-02", "2026-W49")]
    [TestCase("2027-01-01", "2026-W53")] // the first days of a year can belong to the previous year's last week
    [TestCase("2025-12-29", "2026-W01")] // and the last days to the next year's first week
    public void WeekOf_UsesIsoWeeks(string day, string expected) =>
        Assert.That(MinUddannelseClient.WeekOf(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture)), Is.EqualTo(expected));

    [Test]
    public async Task GetWeeklyLettersAsync_SampleResponse_PassesStrictOptions()
    {
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using MinUddannelseClient client = ClientAnswering(SampleBody, strict);

        Assert.That(ErrorCode(await client.GetWeeklyLettersAsync("test-token", "testforaelder01", ["testbarn01"], Day)), Is.Null);
    }

    [TestCase(HttpStatusCode.Unauthorized, "", "minuddannelse.http_error")]
    [TestCase(HttpStatusCode.OK, "<html>login</html>", "minuddannelse.unexpected_response")]
    [TestCase(HttpStatusCode.OK, "[]", "minuddannelse.unexpected_response")]
    [TestCase(HttpStatusCode.OK, """{ "personer": [ { "id": 1 } ] }""", "minuddannelse.unexpected_response")]
    public async Task GetWeeklyLettersAsync_BadResponse_ReturnsError(HttpStatusCode status, string body, string expectedCode)
    {
        using MinUddannelseClient client = new(new FakeHandler(_ => Reply(status, body)));

        Assert.That(ErrorCode(await client.GetWeeklyLettersAsync("test-token", "testforaelder01", ["testbarn01"], Day)), Is.EqualTo(expectedCode));
    }

    [Test]
    public async Task GetWeeklyLettersAsync_NetworkDown_ReturnsNetworkError()
    {
        using MinUddannelseClient client = new(new FakeHandler(_ => throw new HttpRequestException("No route to host")));

        Assert.That(ErrorCode(await client.GetWeeklyLettersAsync("test-token", "testforaelder01", ["testbarn01"], Day)), Is.EqualTo("minuddannelse.network"));
    }

    private static string? ErrorCode(Result<WeeklyLetters> result) => result switch
    {
        Error error => error.Code,
        WeeklyLetters => null,
    };

    private static MinUddannelseClient ClientAnswering(string body, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(_ => Reply(HttpStatusCode.OK, body)), serializerOptions);

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };
}
