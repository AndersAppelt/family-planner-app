using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class MessagesTests
{
    private static readonly string SampleBody =
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", "messaging.getMessagesForThread.json"));

    [Test]
    public async Task GetMessagesForThreadAsync_SampleResponse_ReadsMessages()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        MessagesPage page = await client.GetMessagesForThreadAsync(12001) switch
        {
            MessagesPage value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(page.MoreMessagesExist, Is.False);
        Assert.That(page.Messages, Has.Count.EqualTo(2));
        ThreadMessage message = page.Messages[0];
        Assert.That(message.Id, Is.EqualTo("msg-0001"));
        Assert.That(message.SendDateTime, Is.EqualTo(new DateTimeOffset(2026, 1, 15, 8, 30, 0, TimeSpan.FromHours(1))));
        Assert.That(message.Text?.Html, Is.EqualTo("<div>Test: Husk madpakke i morgen.</div>"));
        Assert.That(page.Messages.Select(each => each.Sender?.FullName), Is.EqualTo(new[] { "Test Forælder", "Test Lærer" }));
    }

    [Test]
    public async Task GetMessagesForThreadAsync_SampleResponse_ReadsAttachments()
    {
        using AulaClient client = ClientAnswering(SampleBody);

        MessagesPage page = await client.GetMessagesForThreadAsync(12001) switch
        {
            MessagesPage value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(page.Messages[0].Attachments, Is.Null, "a message without attachments");
        Assert.That(page.Messages[1].Attachments?.Select(attachment => (attachment.Id, attachment.Name, attachment.File)),
            Is.EqualTo(new[]
            {
                (5001L, "photo.jpg", (AttachmentFile?)null),
                (5002L, "tur.pdf", new AttachmentFile { Id = 6002, Name = "tur.pdf", Url = new Uri("https://example.invalid/tur.pdf") }),
            }), "a photo has no file; a document has its download link");
    }

    [Test]
    public async Task GetMessagesForThreadAsync_SystemMessageWithoutSenderAndText_PassesStrictOptions()
    {
        JsonNode body = JsonNode.Parse(SampleBody)!;
        // As Aula sends "RecipientsAdded" and other system messages.
        body["data"]!["messages"]![0]!["sender"] = null;
        body["data"]!["messages"]![0]!["text"] = null;
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient client = ClientAnswering(body.ToJsonString(), strict);

        MessagesPage page = await client.GetMessagesForThreadAsync(12001) switch
        {
            MessagesPage value => value,
            Error error => throw new AssertionException(error.Message),
        };

        Assert.That(page.Messages[0].Sender, Is.Null);
        Assert.That(page.Messages[0].Text, Is.Null);
    }

    [Test]
    public async Task GetMessagesForThreadAsync_SendsThreadAndPage()
    {
        Uri? sent = null;
        using AulaClient client = new(new FakeHandler(request =>
        {
            sent = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SampleBody) };
        }), apiVersion: 21);

        _ = await client.GetMessagesForThreadAsync(12001, page: 2); // only the request matters here

        Assert.That(sent?.PathAndQuery, Is.EqualTo("/api/v21/?method=messaging.getMessagesForThread&threadId=12001&page=2"));
    }

    [Test]
    public async Task GetMessagesForThreadAsync_SampleResponse_PassesStrictOptions()
    {
        JsonSerializerOptions strict = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true };
        using AulaClient client = ClientAnswering(SampleBody, strict);

        string? errorMessage = await client.GetMessagesForThreadAsync(12001) switch
        {
            MessagesPage => null,
            Error error => error.Message,
        };

        Assert.That(errorMessage, Is.Null);
    }

    private static AulaClient ClientAnswering(string body, JsonSerializerOptions? serializerOptions = null) =>
        new(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }), apiVersion: 21, serializerOptions);
}
