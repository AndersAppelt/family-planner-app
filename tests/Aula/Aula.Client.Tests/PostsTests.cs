using System.Net;
using System.Text.Json;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class PostsTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "posts.getAllPosts.json"));

    [Test]
    public async Task GetPostsAsync_SampleResponse_ReadsPosts()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        PostsPage page = await client.GetPostsAsync([1001]) switch
        {
            PostsPage value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(page.HasMorePosts, Is.False);
        Assert.That(page.Posts, Has.Count.EqualTo(2));
        Post post = page.Posts[0];
        Assert.That(post.Id, Is.EqualTo(31001));
        Assert.That(post.Title, Is.EqualTo("Test: Juleklip"));
        Assert.That(post.Content.Html, Is.EqualTo("<p>Test: Vi klipper julepynt på fredag.</p>"));
        Assert.That(post.Timestamp, Is.EqualTo(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.FromHours(1))));
        Assert.That(post.OwnerProfile.FullName, Is.EqualTo("Test Lærer"));
        Assert.That(post.OwnerProfile.Role, Is.EqualTo("employee"));
        Assert.That(post.RelatedProfiles.Select(profile => (profile.ProfileId, profile.FullName, profile.Role)),
            Is.EqualTo(new[] { (2002, "Test Barn", "child") }));
        Assert.That(post.Attachments.Select(attachment => (attachment.Id, attachment.Name, attachment.File)),
            Is.EqualTo(new[]
            {
                (5001L, "plan.pdf",
                    (AttachmentFile?)new AttachmentFile { Id = 6001, Name = "plan.pdf", Url = new Uri("https://example.invalid/plan.pdf") }),
            }));
        Assert.That(page.Posts[1].Attachments.Single().File, Is.Null, "a photo has no file");
    }

    [Test]
    public async Task GetPostsAsync_SendsEveryInstitutionProfileAndPaging()
    {
        Uri? sent = null;
        using AulaClient client = new(new FakeHandler(request =>
        {
            sent = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SampleBody) };
        }), apiVersion: 21);

        _ = await client.GetPostsAsync([1001, 1002], index: 20, limit: 10); // only the request matters here

        Assert.That(sent?.PathAndQuery, Is.EqualTo(
            "/api/v21/?method=posts.getAllPosts&parent=profile&index=20&limit=10"
            + "&institutionProfileIds%5B%5D=1001&institutionProfileIds%5B%5D=1002"));
    }

    [Test]
    public async Task GetPostsAsync_SampleResponse_PassesStrictOptions()
    {
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient client = ClientAnswering(SampleBody, strict);

        string? errorMessage = await client.GetPostsAsync([1001]) switch
        {
            PostsPage => null,
            Error error => error.Message,
        };

        Assert.That(errorMessage, Is.Null);
    }

    private static AulaClient ClientAnswering(string body, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }), apiVersion: 21, serializerOptions);
}
