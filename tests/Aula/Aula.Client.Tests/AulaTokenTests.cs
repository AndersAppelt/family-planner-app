using System.Net;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class AulaTokenTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "aulaToken.getAulaToken.json"));

    [Test]
    public async Task GetAulaTokenAsync_SampleResponse_ReturnsTheToken()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        string? token = await client.GetAulaTokenAsync("0029") switch
        {
            string value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(token, Is.EqualTo("test-widget-token"));
    }

    [Test]
    public async Task GetAulaTokenAsync_SendsTheWidgetId()
    {
        Uri? sent = null;
        using AulaClient client = new(new FakeHandler(request =>
        {
            sent = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SampleBody) };
        }), apiVersion: 21);

        _ = await client.GetAulaTokenAsync("0029"); // only the request matters here

        Assert.That(sent?.PathAndQuery, Is.EqualTo("/api/v21/?method=aulaToken.getAulaToken&widgetId=0029"));
    }

    [TestCase("""{ "status": { "code": 0 }, "data": null }""")]
    [TestCase("""{ "status": { "code": 0 }, "data": { "token": "test" } }""")]
    public async Task GetAulaTokenAsync_DataIsNotAString_ReturnsUnexpectedResponse(string body)
    {
        using AulaClient client = ClientAnswering(body);

        Assert.That(ErrorCode(await client.GetAulaTokenAsync("0029")), Is.EqualTo("aula.unexpected_response"));
    }

    [Test]
    public async Task GetAulaTokenAsync_RequestFails_PassesTheErrorOn()
    {
        using AulaClient client = new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)), apiVersion: 21);

        Assert.That(ErrorCode(await client.GetAulaTokenAsync("0029")), Is.EqualTo("aula.http_error"));
    }

    private static string? ErrorCode(Result<string> result) => result switch
    {
        Error error => error.Code,
        string => null,
    };

    private static AulaClient ClientAnswering(string body) =>
        new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }), apiVersion: 21);
}
