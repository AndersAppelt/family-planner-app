using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class AulaClientTests
{
    private const string OkBody = """{ "status": { "code": 0 }, "data": { "id": 7 } }""";

    [Test]
    public async Task ConnectAsync_SkipsGoneVersions_AndRemembersTheFirstThatAnswers()
    {
        using AulaClient client = new(new FakeHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("/v21/") ? Reply(HttpStatusCode.OK, OkBody) : Reply(HttpStatusCode.Gone, "")));

        Result<int> result = await client.ConnectAsync();

        int? version = result switch
        {
            int value => value,
            Error => null,
        };
        Assert.That(version, Is.EqualTo(21));
        Assert.That(client.ApiVersion, Is.EqualTo(21));
    }

    [TestCase(HttpStatusCode.Unauthorized, "")]
    [TestCase(HttpStatusCode.OK, "<html>login page</html>")]
    public async Task ConnectAsync_RejectedSession_ReturnsNotLoggedIn(HttpStatusCode status, string body)
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(status, body)), apiVersion: 21);

        Assert.That(ErrorCode(await client.ConnectAsync()), Is.EqualTo("aula.not_logged_in"));
    }

    [Test]
    public async Task ConnectAsync_NoVersionAnswers_ReturnsNoApiVersion()
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(HttpStatusCode.Gone, "")));

        Assert.That(ErrorCode(await client.ConnectAsync()), Is.EqualTo("aula.no_api_version"));
    }

    [Test]
    public async Task ConnectAsync_NetworkDown_ReturnsNetworkError()
    {
        using AulaClient client = new(new FakeHandler(_ => throw new HttpRequestException("No route to host")));

        Assert.That(ErrorCode(await client.ConnectAsync()), Is.EqualTo("aula.network"));
    }

    [Test]
    public void ConnectAsync_CancelledByCaller_IsNotTurnedIntoAnError()
    {
        using AulaClient client = new(new FakeHandler(_ => throw new TaskCanceledException()));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Assert.That(async () => await client.ConnectAsync(cancellation.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public async Task GetAsync_OkResponse_ReturnsData()
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(HttpStatusCode.OK, OkBody)), apiVersion: 21);

        Result<JsonElement> result = await client.GetAsync("profiles.getProfilesByLogin");

        int? id = result switch
        {
            JsonElement data => data.GetProperty("id").GetInt32(),
            Error => null,
        };
        Assert.That(id, Is.EqualTo(7));
    }

    [Test]
    public async Task GetAsync_SendsMethodAndQueryEscaped()
    {
        Uri? sent = null;
        using AulaClient client = new(new FakeHandler(request =>
        {
            sent = request.RequestUri;
            return Reply(HttpStatusCode.OK, OkBody);
        }), apiVersion: 21);

        _ = await client.GetAsync("messaging.getThreads", ("sortOn", "date & time"));

        Assert.That(sent?.PathAndQuery, Is.EqualTo("/api/v21/?method=messaging.getThreads&sortOn=date%20%26%20time"));
    }

    [Test]
    public async Task GetAsync_BeforeConnect_ReturnsNotConnected()
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(HttpStatusCode.OK, OkBody)));

        Assert.That(ErrorCode(await client.GetAsync("profiles.getProfilesByLogin")), Is.EqualTo("aula.not_connected"));
    }

    [TestCase(HttpStatusCode.InternalServerError, "oops", "aula.http_error")]
    [TestCase(HttpStatusCode.OK, "<html>login page</html>", "aula.unexpected_response")]
    [TestCase(HttpStatusCode.OK, """{ "status": { "code": 448 } }""", "aula.unexpected_response")]
    public async Task GetAsync_BadResponse_ReturnsError(HttpStatusCode status, string body, string expectedCode)
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(status, body)), apiVersion: 21);

        Assert.That(ErrorCode(await client.GetAsync("messaging.getThreads")), Is.EqualTo(expectedCode));
    }

    [Test]
    public async Task GetAsync_NetworkDown_ReturnsNetworkError()
    {
        using AulaClient client = new(new FakeHandler(_ => throw new HttpRequestException("No route to host")), apiVersion: 21);

        Assert.That(ErrorCode(await client.GetAsync("messaging.getThreads")), Is.EqualTo("aula.network"));
    }

    [Test]
    public async Task GetAsyncTyped_MatchingResponse_ReturnsModel()
    {
        using AulaClient client = ClientAnswering("""{ "status": { "code": 0 }, "data": { "id": 7, "name": "Test", "extra": true } }""");

        Result<Sample> result = await client.GetAsync<Sample>("sample.get");

        Sample? sample = result switch
        {
            Sample value => value,
            Error => null,
        };
        Assert.That(sample, Is.EqualTo(new Sample { Id = 7, Name = "Test" }));
    }

    [TestCase("""{ "status": { "code": 0 }, "data": { "id": 7 } }""")]
    [TestCase("""{ "status": { "code": 0 }, "data": { "id": "seven", "name": "Test" } }""")]
    [TestCase("""{ "status": { "code": 0 }, "data": null }""")]
    public async Task GetAsyncTyped_MissingFieldWrongTypeOrNull_ReturnsUnexpectedResponse(string body)
    {
        using AulaClient client = ClientAnswering(body);

        Assert.That(ErrorCode(await client.GetAsync<Sample>("sample.get")), Is.EqualTo("aula.unexpected_response"));
    }

    [Test]
    public async Task GetAsyncTyped_NullInNonNullableField_PassesLenientButFailsStrict()
    {
        const string body = """{ "status": { "code": 0 }, "data": { "id": 7, "name": null } }""";
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient lenient = ClientAnswering(body);
        using AulaClient strictClient = ClientAnswering(body, strict);

        Assert.That(ErrorCode(await lenient.GetAsync<Sample>("sample.get")), Is.Null);
        Assert.That(ErrorCode(await strictClient.GetAsync<Sample>("sample.get")), Is.EqualTo("aula.unexpected_response"));
    }

    [Test]
    public async Task GetAsyncTyped_RequestFails_PassesTheErrorOn()
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(HttpStatusCode.InternalServerError, "oops")), apiVersion: 21);

        Assert.That(ErrorCode(await client.GetAsync<Sample>("sample.get")), Is.EqualTo("aula.http_error"));
    }

    [Test]
    public async Task Requests_StartAtLeastTheGapApart_ButTheFirstIsNotDelayed()
    {
        TimeSpan gap = TimeSpan.FromMilliseconds(200);
        List<long> starts = [];
        long testStart = Stopwatch.GetTimestamp();
        using AulaClient client = new(new FakeHandler(_ =>
        {
            starts.Add(Stopwatch.GetTimestamp());
            return Reply(HttpStatusCode.OK, OkBody);
        }), apiVersion: 21, requestGap: gap);

        for (int call = 0; call < 3; call++)
        {
            _ = await client.GetAsync("sample.get"); // only the timing matters here
        }

        // Timers can fire a few milliseconds early compared with Stopwatch.
        TimeSpan tolerance = TimeSpan.FromMilliseconds(15);
        Assert.That(Stopwatch.GetElapsedTime(testStart, starts[0]), Is.LessThan(gap));
        Assert.That(Stopwatch.GetElapsedTime(starts[0], starts[1]), Is.GreaterThanOrEqualTo(gap - tolerance));
        Assert.That(Stopwatch.GetElapsedTime(starts[1], starts[2]), Is.GreaterThanOrEqualTo(gap - tolerance));
    }

    [Test]
    public async Task PostAsync_SendsJsonBodyAndTheCsrfTokenFromTheCookie()
    {
        (string Method, string? Url, string? Token, string? ContentType, string Body)? sent = null;
        using AulaClient client = new(new FakeHandler(request =>
        {
            sent = (request.Method.Method, request.RequestUri?.PathAndQuery,
                request.Headers.TryGetValues("csrfp-token", out IEnumerable<string>? values) ? values.Single() : null,
                request.Content?.Headers.ContentType?.MediaType,
                request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return Reply(HttpStatusCode.OK, OkBody);
        }), apiVersion: 21, cookies: [CsrfCookie]);

        Assert.That(ErrorCode(await client.PostAsync("sample.post", new { instProfileIds = new[] { 1001 } })), Is.Null);
        Assert.That(sent, Is.EqualTo(("POST", "/api/v21/?method=sample.post", "csrf-test", "application/json", """{"instProfileIds":[1001]}""")));
    }

    [Test]
    public async Task PostAsync_NoCsrfCookie_ReturnsErrorWithoutCallingAula()
    {
        int calls = 0;
        using AulaClient client = new(new FakeHandler(_ =>
        {
            calls++;
            return Reply(HttpStatusCode.OK, OkBody);
        }), apiVersion: 21);

        Assert.That(ErrorCode(await client.PostAsync("sample.post", new { })), Is.EqualTo("aula.no_csrf_token"));
        Assert.That(calls, Is.Zero);
    }

    [Test]
    public async Task PostAsync_NotConnected_ReturnsNotConnected()
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(HttpStatusCode.OK, OkBody)), cookies: [CsrfCookie]);

        Assert.That(ErrorCode(await client.PostAsync("sample.post", new { })), Is.EqualTo("aula.not_connected"));
    }

    [Test]
    public async Task PostAsync_HttpError_ReturnsHttpError()
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(HttpStatusCode.Forbidden, "")), apiVersion: 21, cookies: [CsrfCookie]);

        Assert.That(ErrorCode(await client.PostAsync("sample.post", new { })), Is.EqualTo("aula.http_error"));
    }

    private static readonly SavedCookie CsrfCookie = new("Csrfp-Token", "csrf-test", ".aula.dk", "/", -1, Secure: true, HttpOnly: false);

    private sealed record Sample
    {
        public required int Id { get; init; }
        public required string Name { get; init; }
    }

    private static AulaClient ClientAnswering(string body, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(_ => Reply(HttpStatusCode.OK, body)), apiVersion: 21, serializerOptions);

    [Test]
    public async Task DownloadAsync_ReturnsTheFilesBytes()
    {
        using AulaClient client = new(new FakeHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }));

        byte[]? bytes = await client.DownloadAsync(new Uri("https://media-prod.aula.dk/test/plan.pdf?Signature=x")) switch
        {
            byte[] value => value,
            Error => null,
        };

        Assert.That(bytes, Is.EqualTo(new byte[] { 1, 2, 3 }));
    }

    [Test]
    public async Task DownloadAsync_ExpiredLink_TellsTheStatus()
    {
        using AulaClient client = new(new FakeHandler(_ => Reply(HttpStatusCode.Forbidden, "")));

        Result<byte[]> result = await client.DownloadAsync(new Uri("https://media-prod.aula.dk/test/plan.pdf"));

        Assert.That(ErrorCode(result), Is.EqualTo("aula.download_failed"));
        Assert.That(result switch { byte[] => "", Error error => error.Message }, Does.Contain("HTTP 403").And.Not.Contain("plan.pdf"));
    }

    [TestCase("http://media-prod.aula.dk/plan.pdf")]
    [TestCase("https://example.com/plan.pdf")]
    [TestCase("https://evilaula.dk/plan.pdf")]
    public async Task DownloadAsync_OutsideAula_IsRefusedWithoutARequest(string url)
    {
        bool sent = false;
        using AulaClient client = new(new FakeHandler(_ =>
        {
            sent = true;
            return Reply(HttpStatusCode.OK, "");
        }));

        Assert.That(ErrorCode(await client.DownloadAsync(new Uri(url))), Is.EqualTo("aula.untrusted_download"));
        Assert.That(sent, Is.False);
    }

    private static string? ErrorCode<T>(Result<T> result) where T : notnull => result switch
    {
        Error error => error.Code,
        T => null,
    };

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };
}
