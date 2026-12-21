using System.Net;
using System.Text.Json;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class ThreadsTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "messaging.getThreads.json"));

    [Test]
    public async Task GetThreadsAsync_SampleResponse_ReadsPageAndThreads()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        ThreadsPage page = await client.GetThreadsAsync() switch
        {
            ThreadsPage value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(page.Page, Is.EqualTo(0));
        Assert.That(page.MoreMessagesExist, Is.True);
        Assert.That(page.Threads, Has.Count.EqualTo(2));
        MessageThread thread = page.Threads[0];
        Assert.That(thread.Id, Is.EqualTo(12001));
        Assert.That(thread.Subject, Is.EqualTo("Test: Madpakke"));
        Assert.That(thread.Read, Is.False);
        Assert.That(thread.Sensitive, Is.False);
        Assert.That(thread.LatestMessage.Id, Is.EqualTo("msg-0001"));
        Assert.That(thread.LatestMessage.SendDateTime, Is.EqualTo(new DateTimeOffset(2026, 1, 15, 8, 30, 0, TimeSpan.FromHours(1))));
        Assert.That(thread.LatestMessage.Text?.Html, Is.EqualTo("<div>Test: Husk madpakke i morgen.</div>"));
        Assert.That(thread.LatestMessage.Sender, Is.Null);
        Assert.That(thread.RegardingChildren.Select(child => (child.ProfileId, child.DisplayName)),
            Is.EqualTo(new[] { (2002, "Test Barn") }));
        Assert.That(page.Threads[1].Sensitive, Is.True);
        Assert.That(page.Threads[1].RegardingChildren, Is.Empty);
    }

    [Test]
    public async Task GetThreadsAsync_SendsSortingAndPage()
    {
        Uri? sent = null;
        using AulaClient client = new(new FakeHandler(request =>
        {
            sent = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SampleBody) };
        }), apiVersion: 21);

        _ = await client.GetThreadsAsync(page: 2);

        Assert.That(sent?.PathAndQuery, Is.EqualTo("/api/v21/?method=messaging.getThreads&sortOn=date&orderDirection=desc&page=2"));
    }

    [Test]
    public async Task GetThreadsAsync_SampleResponse_PassesStrictOptions()
    {
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient client = ClientAnswering(SampleBody, strict);

        string? errorMessage = await client.GetThreadsAsync() switch
        {
            ThreadsPage => null,
            Error error => error.Message,
        };

        Assert.That(errorMessage, Is.Null);
    }

    [Test]
    public async Task GetThreadsAsync_DateInAnotherFormat_ReturnsUnexpectedResponse()
    {
        using AulaClient client = ClientAnswering(SampleBody.Replace("\"2026-01-15T08:30:00+01:00\"", "\"yesterday\""));

        string? code = await client.GetThreadsAsync() switch
        {
            ThreadsPage => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.unexpected_response"));
    }

    private static AulaClient ClientAnswering(string body, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }), apiVersion: 21, serializerOptions);
}
