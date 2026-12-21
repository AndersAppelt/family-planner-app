using System.Net;

namespace Family.Runner.Tests;

[TestFixture]
public class AppStartTests
{
    private static readonly Uri AdminSystem = new("http://127.0.0.1:7358/");

    [Test]
    public async Task AnAnswerMeansTheHostRuns()
    {
        using HttpClient client = new(new Answering(HttpStatusCode.OK));
        Assert.That(await AppStart.IsRunningAsync(client, AdminSystem), Is.True);
    }

    [Test]
    public async Task AnErrorStatusStillMeansSomethingRunsThere()
    {
        using HttpClient client = new(new Answering(HttpStatusCode.Forbidden));
        Assert.That(await AppStart.IsRunningAsync(client, AdminSystem), Is.True);
    }

    [Test]
    public async Task NoAnswerMeansTheHostMustStart()
    {
        using HttpClient client = new(new Failing(new HttpRequestException("Connection refused")));
        Assert.That(await AppStart.IsRunningAsync(client, AdminSystem), Is.False);
    }

    [Test]
    public async Task ATimeoutMeansTheHostMustStart()
    {
        using HttpClient client = new(new Failing(new TaskCanceledException("Timed out")));
        Assert.That(await AppStart.IsRunningAsync(client, AdminSystem), Is.False);
    }

    private sealed class Answering(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class Failing(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exception);
    }
}
