using System.Net;
using System.Net.Sockets;
using Family.Core;

namespace Family.Host.Tests;

[TestFixture]
public sealed class AssistantModelsTests
{
    private static readonly Uri Endpoint = new("http://localhost:1234/v1");

    [Test]
    public async Task ModelList_GivesTheChatModelsWithoutEmbeddingModels()
    {
        Uri? asked = null;
        HttpClient http = Http(request =>
        {
            asked = request.RequestUri;
            return Json("""
                { "data": [ { "id": "local_chat-9b", "object": "model" }, { "id": "text-embedding-nomic-embed-text-v1.5" },
                    { "id": "meta/muse-glimmer" } ], "object": "list" }
                """);
        });

        Result<List<string>> result = await AssistantModels.ListAsync(http, Endpoint, CancellationToken.None);

        Assert.That(Text(result), Is.EqualTo("local_chat-9b, meta/muse-glimmer"));
        Assert.That(asked, Is.EqualTo(new Uri("http://localhost:1234/v1/models")));
    }

    [Test]
    public async Task NoChatModels_IsAnError() =>
        Assert.That(Text(await AssistantModels.ListAsync(Http(_ => Json("""{ "data": [] }""")), Endpoint, CancellationToken.None)),
            Does.StartWith("assistant.no_models: "));

    [Test]
    public async Task ConnectionRefused_IsNotRunning() =>
        Assert.That(Text(await AssistantModels.ListAsync(
                Http(_ => throw new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused))),
                Endpoint, CancellationToken.None)),
            Does.StartWith("assistant.not_running: "));

    [Test]
    public async Task OtherNetworkFailure_IsUnreachable() =>
        Assert.That(Text(await AssistantModels.ListAsync(
                Http(_ => throw new HttpRequestException("no route", new SocketException((int)SocketError.HostUnreachable))),
                Endpoint, CancellationToken.None)),
            Does.StartWith("assistant.unreachable: "));

    [Test]
    public async Task Timeout_IsUnreachable() =>
        Assert.That(Text(await AssistantModels.ListAsync(Http(_ => throw new TaskCanceledException("timed out")), Endpoint,
                CancellationToken.None)),
            Does.StartWith("assistant.unreachable: "));

    [TestCase(HttpStatusCode.NotFound, "{}")]
    [TestCase(HttpStatusCode.OK, "<html>not json</html>")]
    public async Task OtherAnswer_IsUnexpected(HttpStatusCode status, string body) =>
        Assert.That(Text(await AssistantModels.ListAsync(
                Http(_ => new HttpResponseMessage(status) { Content = new StringContent(body) }), Endpoint, CancellationToken.None)),
            Does.StartWith("assistant.unexpected_response: "));

    private static HttpClient Http(Func<HttpRequestMessage, HttpResponseMessage> respond) => new(new FakeHandler(respond));

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    private static string Text(Result<List<string>> result) => result switch
    {
        List<string> ids => string.Join(", ", ids),
        Error error => $"{error.Code}: {error.Message}",
    };

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
