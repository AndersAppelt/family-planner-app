using System.Net;
using System.Text.Json;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class ProfileContextTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "profiles.getProfileContext.json"));

    [Test]
    public async Task GetGuardianContextAsync_SampleResponse_ReadsContextAndInstitutions()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        ProfileContext context = await client.GetGuardianContextAsync() switch
        {
            ProfileContext value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(context.Id, Is.EqualTo(5001));
        Assert.That(context.PortalRole, Is.EqualTo("guardian"));
        Assert.That(context.Institutions, Has.Count.EqualTo(1));
        ProfileContextInstitution institution = context.Institutions[0];
        Assert.That((institution.InstitutionProfileId, institution.InstitutionCode, institution.Name), Is.EqualTo((1001, "100001", "Testskolen")));
    }

    [Test]
    public async Task GetGuardianContextAsync_SampleResponse_ReadsTheUserIdsMinUddannelseTakes()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        ProfileContext context = await client.GetGuardianContextAsync() switch
        {
            ProfileContext value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(context.UserId, Is.EqualTo("testforaelder01"));
        Assert.That(context.InstitutionProfile, Is.EqualTo(new ProfileContextInstitutionProfile { ProfileId = 2001, FullName = "Test Forælder" }));
        Assert.That(context.Institutions[0].Children, Is.EqualTo(new[] { new ProfileContextChild { Id = 1002, ProfileId = 2002, Name = "Test Barn", UserId = "testbarn01" } }));
    }

    [Test]
    public async Task GetGuardianContextAsync_AsksForTheGuardianRole()
    {
        Uri? sent = null;
        using AulaClient client = new(new FakeHandler(request =>
        {
            sent = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SampleBody) };
        }), apiVersion: 21);

        _ = await client.GetGuardianContextAsync();

        Assert.That(sent?.PathAndQuery, Is.EqualTo("/api/v21/?method=profiles.getProfileContext&portalrole=guardian"));
    }

    [Test]
    public async Task GetGuardianContextAsync_SampleResponse_PassesStrictOptions()
    {
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient client = ClientAnswering(SampleBody, strict);

        string? errorMessage = await client.GetGuardianContextAsync() switch
        {
            ProfileContext => null,
            Error error => error.Message,
        };

        Assert.That(errorMessage, Is.Null);
    }

    [Test]
    public async Task GetGuardianContextAsync_InstitutionWithoutProfileId_ReturnsUnexpectedResponse()
    {
        using AulaClient client = ClientAnswering(SampleBody.Replace("\"institutionProfileId\": 1001,", ""));

        string? code = await client.GetGuardianContextAsync() switch
        {
            ProfileContext => null,
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("aula.unexpected_response"));
    }

    private static AulaClient ClientAnswering(string body, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }), apiVersion: 21, serializerOptions);
}
