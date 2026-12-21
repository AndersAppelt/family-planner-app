using System.Net;
using System.Text.Json;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class PresenceTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "presence.getDailyOverview.json"));

    [Test]
    public async Task GetDailyOverviewAsync_SampleResponse_ReadsOverviews()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        List<DailyOverview> overviews = await client.GetDailyOverviewAsync([1002]) switch
        {
            List<DailyOverview> value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(overviews, Has.Count.EqualTo(1));
        Assert.That(overviews[0].InstitutionProfile.Id, Is.EqualTo(1002));
        Assert.That(overviews[0].Status, Is.EqualTo(0));
    }

    [Test]
    public async Task GetDailyOverviewAsync_SendsEveryChild()
    {
        Uri? sent = null;
        using AulaClient client = new(new FakeHandler(request =>
        {
            sent = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SampleBody) };
        }), apiVersion: 21);

        _ = await client.GetDailyOverviewAsync([1002, 1003]); // only the request matters here

        Assert.That(sent?.PathAndQuery, Is.EqualTo(
            "/api/v21/?method=presence.getDailyOverview&childIds%5B%5D=1002&childIds%5B%5D=1003"));
    }

    [Test]
    public async Task GetDailyOverviewAsync_SampleResponse_PassesStrictOptions()
    {
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient client = ClientAnswering(SampleBody, strict);

        string? errorMessage = await client.GetDailyOverviewAsync([1002]) switch
        {
            List<DailyOverview> => null,
            Error error => error.Message,
        };

        Assert.That(errorMessage, Is.Null);
    }

    private static AulaClient ClientAnswering(string body, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }), apiVersion: 21, serializerOptions);
}
