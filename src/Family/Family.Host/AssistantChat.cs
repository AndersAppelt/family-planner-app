using System.ClientModel;
using System.Net.Sockets;
using Family.Core;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Family.Host;

/// <summary>A tool call that waits for the user's yes: the tool and the arguments the model gave it.</summary>
public sealed record ToolApproval(string ToolName, IReadOnlyDictionary<string, object?> Arguments);

/// <summary>
/// One conversation with the assistant's model. The model may call the tools; a tool that needs a yes waits for
/// <c>approve</c>, and a no is returned to the model as <see cref="RefusedAnswer"/>. Every request to the model is
/// written to the request log first. The conversation lives in memory only: a new chat is a new instance.
/// </summary>
public sealed class AssistantChat
{
    /// <summary>What the model is told when the user says no to a tool call.</summary>
    public const string RefusedAnswer = "The user said no, so this was not done. Don't try it again unless the user asks.";

    private readonly IChatClient _client;

    private readonly ChatOptions _options;

    private readonly List<ChatMessage> _messages = [];

    public AssistantChat(IChatClient model, string? instructions, IReadOnlyList<AssistantTool> tools,
        Func<ToolApproval, CancellationToken, Task<bool>> approve, AssistantRequestLog log)
    {
        // Tool calling outside the log, so each round trip to the model is logged with the tool results it carries.
        _client = new ChatClientBuilder(model).UseFunctionInvocation().Use(inner => new LoggingChatClient(inner, log)).Build();
        _options = new ChatOptions
        {
            Tools = [.. tools.Select(tool => tool.NeedsApproval ? new ApprovedFunction(tool.Tool, approve) : tool.Tool)],
        };
        if (!string.IsNullOrWhiteSpace(instructions))
        {
            _messages.Add(new ChatMessage(ChatRole.System, instructions));
        }
    }

    /// <summary>
    /// A chat with the model in <paramref name="settings"/> on its chat-completions endpoint, such as LM Studio.
    /// Fails with <c>assistant.no_model</c> when no model is picked.
    /// </summary>
    public static Result<AssistantChat> Create(AssistantSettings settings, AssistantTools tools,
        Func<ToolApproval, CancellationToken, Task<bool>> approve, string dataFolder, TimeProvider timeProvider)
    {
        if (settings.Model is not string model)
        {
            return new Error("assistant.no_model", "Pick a model in the assistant settings first.");
        }

        // LM Studio needs no key, but the client requires one.
        OpenAIClient client = new(new ApiKeyCredential("lm-studio"), new OpenAIClientOptions { Endpoint = settings.Endpoint });
        AssistantRequestLog log = new(Path.Combine(dataFolder, AssistantRequestLog.FolderName), settings.Endpoint, model, timeProvider);
        return new AssistantChat(client.GetChatClient(model).AsIChatClient(), tools.Instructions, tools.Tools, approve, log);
    }

    /// <summary>
    /// Asks the model, which may call tools first, and gives the answer's text. Each part of the answer, tool calls and
    /// their results included, goes to <paramref name="onUpdate"/> as it arrives. A question that fails is left out of
    /// the conversation: <c>assistant.not_running</c> when nothing answers at the endpoint, <c>assistant.no_answer</c>
    /// when the model gives no text, <c>assistant.log_failed</c> when the request log can't be written, and
    /// <c>assistant.model_failed</c> for an error from the model's server.
    /// </summary>
    public async Task<Result<string>> AskAsync(string question, Action<ChatResponseUpdate> onUpdate, CancellationToken cancellationToken)
    {
        int before = _messages.Count;
        _messages.Add(new ChatMessage(ChatRole.User, question));
        List<ChatResponseUpdate> updates = [];
        try
        {
            await foreach (ChatResponseUpdate update in _client.GetStreamingResponseAsync(_messages, _options, cancellationToken))
            {
                updates.Add(update);
                onUpdate(update);
            }
        }
        catch (Exception exception) when (exception is LogFailedException or ClientResultException or HttpRequestException)
        {
            _messages.RemoveRange(before, _messages.Count - before);
            return Failed(exception);
        }

        ChatResponse response = updates.ToChatResponse();
        // A streamed request longer than the context ends in an error event the client skips, so the answer is
        // empty; it is the usual reason for one.
        if (string.IsNullOrWhiteSpace(response.Text))
        {
            _messages.RemoveRange(before, _messages.Count - before);
            return new Error("assistant.no_answer",
                "The model gave no answer. The conversation is probably longer than it can read: start a new chat, or give the model a larger context in LM Studio.");
        }

        _messages.AddRange(response.Messages);
        return response.Text;
    }

    private static Error Failed(Exception exception) => exception switch
    {
        LogFailedException failed => failed.Error,
        _ when IsConnectionRefused(exception) => new Error("assistant.not_running",
            "Nothing answers at the model server. Start LM Studio and its server, then ask again."),
        _ => new Error("assistant.model_failed", $"The model's server failed: {exception.Message}"),
    };

    private static bool IsConnectionRefused(Exception? exception) =>
        exception is not null
        && (exception is SocketException { SocketErrorCode: SocketError.ConnectionRefused } || IsConnectionRefused(exception.InnerException));

    /// <summary>A tool that asks the user before it runs.</summary>
    private sealed class ApprovedFunction(AIFunction tool, Func<ToolApproval, CancellationToken, Task<bool>> approve) : DelegatingAIFunction(tool)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
            await approve(new ToolApproval(Name, arguments.ToDictionary()), cancellationToken)
                ? await base.InvokeCoreAsync(arguments, cancellationToken)
                : RefusedAnswer;
    }

    /// <summary>Writes each request to the log before it goes to the model, and stops it when the log fails.</summary>
    private sealed class LoggingChatClient(IChatClient model, AssistantRequestLog log) : DelegatingChatClient(model)
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Logged(messages);
            return base.GetResponseAsync(messages, options, cancellationToken);
        }

        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Logged(messages);
            return base.GetStreamingResponseAsync(messages, options, cancellationToken);
        }

        // IChatClient can't return a Result, so a failed log travels up as an exception that AskAsync turns back into it.
        private void Logged(IEnumerable<ChatMessage> messages)
        {
            switch (log.Write(messages))
            {
                case string:
                    return;
                case Error error:
                    throw new LogFailedException(error);
            }
        }
    }

    private sealed class LogFailedException(Error error) : Exception(error.Message)
    {
        public Error Error { get; } = error;
    }
}
