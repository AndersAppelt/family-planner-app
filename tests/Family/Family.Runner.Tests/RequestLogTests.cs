using System.Text.Json;
using Family.Host;
using Family.Runner.Web;
using Microsoft.Extensions.AI;

namespace Family.Runner.Tests;

[TestFixture]
public sealed class RequestLogTests
{
    private static readonly ChatMessage Question = new(ChatRole.User, "What did the school write?\nAbout the trip.");
    private static readonly ChatMessage Call = new(ChatRole.Assistant,
        [new FunctionCallContent("call_1", "aula_read_post", new Dictionary<string, object?> { ["id"] = 48213 })]);
    private static readonly ChatMessage Answer = new(ChatRole.Tool, [new FunctionResultContent("call_1", "Trip on Thursday\nBring rain clothes.")]);
    private static readonly ChatMessage[] Sent = [Question, Call, Answer];

    [Test]
    public void ShowsATextByItsFirstLine()
    {
        RequestLog.ShownMessage shown = RequestLog.Describe(Question, Sent);

        Assert.That(shown, Is.EqualTo(new RequestLog.ShownMessage("text", "What did the school write?", Question.Text, Code: false)));
    }

    [Test]
    public void ShowsAFunctionCallWithItsArguments()
    {
        RequestLog.ShownMessage shown = RequestLog.Describe(Call, Sent);

        Assert.That(shown, Is.EqualTo(new RequestLog.ShownMessage("function call", "aula_read_post", "aula_read_post\n{\n  \"id\": 48213\n}", Code: true)));
    }

    [Test]
    public void NamesTheCallAFunctionResultAnswers()
    {
        RequestLog.ShownMessage shown = RequestLog.Describe(Answer, Sent);

        Assert.That(shown, Is.EqualTo(new RequestLog.ShownMessage("function result", "aula_read_post: Trip on Thursday", "Trip on Thursday\nBring rain clothes.", Code: false)));
    }

    [TestCase("{\"$type\":\"text\",\"text\":\"Trip\\nRain\"}", "Trip\nRain")]
    [TestCase("[{\"$type\":\"text\",\"text\":\"Trip\"},{\"$type\":\"text\",\"text\":\"Rain\"}]", "Trip\nRain")]
    [TestCase("{\"count\":2}", "{\n  \"count\": 2\n}")]
    public void ShowsTheTextInALoggedToolResult(string result, string body)
    {
        ChatMessage logged = new(ChatRole.Tool, [new FunctionResultContent("call_1", JsonDocument.Parse(result).RootElement)]);

        Assert.That(RequestLog.Describe(logged, Sent).Body, Is.EqualTo(body));
    }

    [TestCase("", true)]
    [TestCase("RAIN CLOTHES", true)]
    [TestCase("chat-model", true)]
    [TestCase("48213", true)]
    [TestCase("football", false)]
    public void SearchesWhatThePageShows(string query, bool matches)
    {
        LoggedRequest request = new(DateTimeOffset.UnixEpoch, "http://localhost:1234/v1", "chat-model", Sent, "1970-01-01.jsonl", 1, "{}");

        Assert.That(RequestLog.Matches(request, query), Is.EqualTo(matches));
    }

    [Test, SetCulture("en")]
    public void ShowsSizesInKilobytes() => Assert.That(RequestLog.Kilobytes(2140), Is.EqualTo("2.1 KB"));

    [Test, SetCulture("da")]
    public void ShowsSizesInTheScreensLanguage() => Assert.That(RequestLog.Kilobytes(2140), Is.EqualTo("2,1 KB"));
}
