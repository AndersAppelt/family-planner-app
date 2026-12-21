using Family.Core;
using Microsoft.Extensions.AI;

namespace Family.Host.Tests;

[TestFixture]
public sealed class AssistantRequestLogTests
{
    private static readonly Uri Endpoint = new("http://localhost:1234/v1");

    private string _folder = null!;

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("assistant-request-log-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void Read_ReturnsWhatWasWritten_NewestFirst()
    {
        Write(new DateTimeOffset(2026, 12, 13, 20, 15, 0, TimeSpan.Zero), new ChatMessage(ChatRole.User, "When is the next match?"));
        Write(new DateTimeOffset(2026, 12, 14, 7, 41, 0, TimeSpan.Zero),
            new ChatMessage(ChatRole.User, "What did the school write?"),
            new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call_1", "aula_list_posts", new Dictionary<string, object?> { ["weeks"] = 2 })]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call_1", "2 posts")]));

        RequestLogContents log = Value(AssistantRequestLog.Read(_folder));

        LoggedRequest newest = log.Requests[0];
        Assert.Multiple(() =>
        {
            Assert.That(log.Requests.Select(request => request.Time.Day), Is.EqualTo(new[] { 14, 13 }));
            Assert.That(log.Problems, Is.Empty);
            Assert.That((newest.Endpoint, newest.Model, newest.File, newest.Line), Is.EqualTo((Endpoint.ToString(), "chat-model", "2026-12-14.jsonl", 1)));
            Assert.That(newest.Messages.Select(message => message.Role), Is.EqualTo(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.Tool }));
            Assert.That(newest.Messages[1].Contents.OfType<FunctionCallContent>().Single().Name, Is.EqualTo("aula_list_posts"));
            Assert.That(newest.Messages[2].Contents.OfType<FunctionResultContent>().Single().Result?.ToString(), Is.EqualTo("2 posts"));
            Assert.That(newest.Json, Does.StartWith("{\"time\":\"2026-12-14T07:41:00"));
        });
    }

    [Test]
    public void Read_ReportsALineItCannotRead_AndReadsTheRest()
    {
        Write(new DateTimeOffset(2026, 12, 14, 7, 41, 0, TimeSpan.Zero), new ChatMessage(ChatRole.User, "Hej"));
        string path = Path.Combine(_folder, "2026-12-14.jsonl");
        File.AppendAllText(path, "{\"time\":\"cut off\n{\"time\":\"2026-12-14T08:00:00Z\"}\n");

        RequestLogContents log = Value(AssistantRequestLog.Read(_folder));

        Assert.Multiple(() =>
        {
            Assert.That(log.Requests, Has.Count.EqualTo(1));
            Assert.That(log.Problems, Has.Count.EqualTo(2));
            Assert.That(log.Problems[0], Does.StartWith("2026-12-14.jsonl line 2: "));
            Assert.That(log.Problems[1], Is.EqualTo("2026-12-14.jsonl line 3: it is not a logged request."));
        });
    }

    [Test]
    public void Read_WithoutAFolder_IsAnEmptyLog()
    {
        RequestLogContents log = Value(AssistantRequestLog.Read(Path.Combine(_folder, "missing")));

        Assert.That((log.Requests.Count, log.Problems.Count), Is.EqualTo((0, 0)));
    }

    private void Write(DateTimeOffset time, params ChatMessage[] messages)
    {
        AssistantRequestLog log = new(_folder, Endpoint, "chat-model", new FixedTime(time));
        _ = Value(log.Write(messages)); // the path written to
    }

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
