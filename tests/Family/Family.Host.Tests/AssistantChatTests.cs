using System.Runtime.CompilerServices;
using System.Text.Json;
using Family.Core;
using Microsoft.Extensions.AI;

namespace Family.Host.Tests;

[TestFixture]
public sealed class AssistantChatTests
{
    private static readonly Uri Endpoint = new("http://localhost:1234/v1");

    private string _folder = null!;

    private FakeModel _model = null!;

    private readonly List<string> _ran = [];

    private readonly List<ToolApproval> _asked = [];

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("assistant-chat-tests").FullName;
        _model = new FakeModel();
        _ran.Clear();
        _asked.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        _model.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task ToolCall_RunsAndTheModelAnswersWithItsResult()
    {
        _model.Answers.Enqueue(Call("aula_list_threads", new() { ["weeks"] = 2 }));
        _model.Answers.Enqueue(Text("Der er to tråde."));

        Result<string> answer = await Chat(approve: true).AskAsync("Hvad skrev skolen?", _ => { }, CancellationToken.None);

        Assert.That(Value(answer), Is.EqualTo("Der er to tråde."));
        Assert.That(_ran, Is.EqualTo(new[] { "aula_list_threads weeks=2" }));
        Assert.That(_asked, Is.Empty, "a read tool runs without asking");
        Assert.That(ToolResults(_model.Requests[1]), Is.EqualTo(new[] { "result of aula_list_threads" }));
    }

    [Test]
    public async Task MarkedToolCall_WaitsForTheYesThenRuns()
    {
        _model.Answers.Enqueue(Call("kampklar_sign_up", new() { ["activityId"] = 7 }));
        _model.Answers.Enqueue(Text("Tilmeldt."));

        _ = await Chat(approve: true).AskAsync("Meld ham til", _ => { }, CancellationToken.None); // the answer isn't checked here

        Assert.That(_asked.Select(approval => $"{approval.ToolName} activityId={approval.Arguments["activityId"]}"),
            Is.EqualTo(new[] { "kampklar_sign_up activityId=7" }));
        Assert.That(_ran, Is.EqualTo(new[] { "kampklar_sign_up activityId=7" }));
    }

    [Test]
    public async Task MarkedToolCall_No_DoesNotRunAndTheModelIsTold()
    {
        _model.Answers.Enqueue(Call("kampklar_sign_up", new() { ["activityId"] = 7 }));
        _model.Answers.Enqueue(Text("Okay, jeg melder ham ikke til."));

        _ = await Chat(approve: false).AskAsync("Meld ham til", _ => { }, CancellationToken.None); // the answer isn't checked here

        Assert.That(_ran, Is.Empty);
        Assert.That(ToolResults(_model.Requests[1]), Is.EqualTo(new[] { AssistantChat.RefusedAnswer }));
    }

    [Test]
    public async Task EachRequest_IsLoggedWithTheToolResults()
    {
        _model.Answers.Enqueue(Call("aula_list_threads", new() { ["weeks"] = 2 }));
        _model.Answers.Enqueue(Text("Der er to tråde."));

        _ = await Chat(approve: true).AskAsync("Hvad skrev skolen?", _ => { }, CancellationToken.None); // the answer isn't checked here

        string[] lines = File.ReadAllLines(Path.Combine(_folder, "2026-12-12.jsonl"));
        Assert.That(lines, Has.Length.EqualTo(2), "one line per request to the model");
        JsonElement second = JsonDocument.Parse(lines[1]).RootElement;
        Assert.That((second.GetProperty("endpoint").GetString(), second.GetProperty("model").GetString()),
            Is.EqualTo(("http://localhost:1234/v1", "chat-model")));
        Assert.That(lines[1], Does.Contain("Hvad skrev skolen?").And.Contain("result of aula_list_threads"));
    }

    [Test]
    public async Task Answer_StreamsToTheCallerAndStaysInTheConversation()
    {
        _model.Answers.Enqueue(Text("Hej."));
        _model.Answers.Enqueue(Text("Igen."));
        AssistantChat chat = Chat(approve: true);
        List<string> streamed = [];

        _ = await chat.AskAsync("Hej", update => streamed.Add(update.Text), CancellationToken.None); // streamed is checked
        _ = await chat.AskAsync("Igen", _ => { }, CancellationToken.None); // only the request matters

        Assert.That(string.Concat(streamed), Is.EqualTo("Hej."));
        Assert.That(_model.Requests[1].Select(message => $"{message.Role}: {message.Text}"),
            Is.EqualTo(new[] { "system: Read the family notes first.", "user: Hej", "assistant: Hej.", "user: Igen" }));
    }

    [Test]
    public async Task ServerFailure_IsAnErrorAndTheQuestionIsLeftOut()
    {
        _model.Failure = new HttpRequestException("refused", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused));
        AssistantChat chat = Chat(approve: true);

        Result<string> failed = await chat.AskAsync("Hej", _ => { }, CancellationToken.None);
        _model.Failure = null;
        _model.Answers.Enqueue(Text("Hej."));
        _ = await chat.AskAsync("Igen", _ => { }, CancellationToken.None); // only the request matters

        Assert.That(Code(failed), Is.EqualTo("assistant.not_running"));
        Assert.That(_model.Requests[^1].Select(message => message.Text), Is.EqualTo(new[] { "Read the family notes first.", "Igen" }));
    }

    [Test]
    public async Task EmptyAnswer_IsAnErrorAndTheQuestionIsLeftOut()
    {
        _model.Answers.Enqueue(Text(""));
        _model.Answers.Enqueue(Text("Hej."));
        AssistantChat chat = Chat(approve: true);

        Result<string> empty = await chat.AskAsync("Hej", _ => { }, CancellationToken.None);
        _ = await chat.AskAsync("Igen", _ => { }, CancellationToken.None); // only the request matters

        Assert.That(Code(empty), Is.EqualTo("assistant.no_answer"));
        Assert.That(_model.Requests[^1].Select(message => message.Text), Is.EqualTo(new[] { "Read the family notes first.", "Igen" }));
    }

    [Test]
    public async Task LogThatCannotBeWritten_StopsTheRequest()
    {
        File.WriteAllText(Path.Combine(_folder, "blocked"), "a file, not a folder");
        AssistantRequestLog log = new(Path.Combine(_folder, "blocked"), Endpoint, "chat-model", new FixedTime());
        AssistantChat chat = new(_model, null, [], (_, _) => Task.FromResult(true), log);

        Result<string> result = await chat.AskAsync("Hej", _ => { }, CancellationToken.None);

        Assert.That((Code(result), _model.Requests.Count), Is.EqualTo(("assistant.log_failed", 0)));
    }

    private AssistantChat Chat(bool approve)
    {
        List<AssistantTool> tools =
        [
            new(Tool("aula_list_threads"), NeedsApproval: false),
            new(Tool("kampklar_sign_up"), NeedsApproval: true),
        ];
        return new AssistantChat(_model, "Read the family notes first.", tools,
            (approval, _) =>
            {
                _asked.Add(approval);
                return Task.FromResult(approve);
            },
            new AssistantRequestLog(_folder, Endpoint, "chat-model", new FixedTime()));
    }

    private AIFunction Tool(string name) =>
        AIFunctionFactory.Create((AIFunctionArguments arguments) =>
        {
            _ran.Add($"{name} {string.Join(" ", arguments.Select(argument => $"{argument.Key}={argument.Value}"))}");
            return $"result of {name}";
        }, name);

    private static ChatResponse Call(string name, Dictionary<string, object?> arguments) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"call-{name}", name, arguments)]));

    private static ChatResponse Text(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    private static string[] ToolResults(List<ChatMessage> request) =>
        [.. request.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Select(result => result.Result?.ToString() ?? "")];

    private static string Value(Result<string> result) => result switch
    {
        string text => text,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string Code(Result<string> result) => result switch
    {
        string text => $"no error but {text}",
        Error error => error.Code,
    };

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Plays back scripted answers, streamed, and keeps every request it was sent.</summary>
    private sealed class FakeModel : IChatClient
    {
        public Queue<ChatResponse> Answers { get; } = new();

        public List<List<ChatMessage>> Requests { get; } = [];

        public Exception? Failure { get; set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new AssertionException("The chat streams.");

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (Failure is not null)
            {
                throw Failure;
            }

            Requests.Add([.. messages]);
            foreach (ChatResponseUpdate update in Answers.Dequeue().ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
