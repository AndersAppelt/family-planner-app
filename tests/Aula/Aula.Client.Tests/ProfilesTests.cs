using System.Net;
using System.Text.Json;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class ProfilesTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "profiles.getProfilesByLogin.json"));

    [Test]
    public async Task GetProfilesAsync_SampleResponse_ReadsProfileAndChildren()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        List<Profile> profiles = await client.GetProfilesAsync() switch
        {
            List<Profile> value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(profiles, Has.Count.EqualTo(1));
        Profile profile = profiles[0];
        Assert.That(profile.ProfileId, Is.EqualTo(2001));
        Assert.That(profile.DisplayName, Is.EqualTo("Test Forælder"));
        Assert.That(profile.Children, Has.Count.EqualTo(1));
        Child child = profile.Children[0];
        Assert.That(child.Id, Is.EqualTo(1002));
        Assert.That(child.Name, Is.EqualTo("Test Barn"));
        Assert.That(child.InstitutionProfile, Is.EqualTo(new InstitutionProfile { InstitutionCode = "100001", InstitutionName = "Testskolen" }));
    }

    [Test]
    public async Task GetProfilesAsync_SampleResponse_PassesStrictOptions()
    {
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient client = ClientAnswering(SampleBody, strict);

        string? errorMessage = await client.GetProfilesAsync() switch
        {
            List<Profile> => null,
            Error error => error.Message,
        };

        Assert.That(errorMessage, Is.Null);
    }

    [Test]
    public async Task GetProfilesAsync_ChildWithoutName_ReturnsUnexpectedResponse()
    {
        using AulaClient client = ClientAnswering(SampleBody.Replace("\"name\": \"Test Barn\",", ""));

        string? code = await client.GetProfilesAsync() switch
        {
            List<Profile> => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.unexpected_response"));
    }

    private static AulaClient ClientAnswering(string body, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }), apiVersion: 21, serializerOptions);
}
