using Family.Core;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Family.Host;

/// <summary>A tool the assistant chat may call, such as a family MCP server tool, and whether the user must say yes first.</summary>
public sealed record AssistantTool(AIFunction Tool, bool NeedsApproval);

/// <summary>Which tools the device that opens the chat may use: those that read the family's data, those that change things.</summary>
public sealed record ToolAccess(bool Read, bool Change);

/// <summary>
/// The assistant chat's connection to the family MCP server, the family host's own over HTTP, like any AI app's: keeps
/// its instructions and the tools the chat may use. Disposing it closes the connection; a new chat connects again.
/// </summary>
public sealed class AssistantTools : IAsyncDisposable
{
    /// <summary>
    /// The tools that open a browser on the server's machine. The app never does that by itself (the Connections screen
    /// signs in instead), and over HTTP the browser would open on the wrong machine.
    /// </summary>
    public static readonly IReadOnlySet<string> SignInTools = new HashSet<string> { "outlook_sign_in", "kampklar_log_in" };

    private readonly McpClient _client;

    private AssistantTools(McpClient client, List<AssistantTool> tools) => (_client, Tools) = (client, tools);

    /// <summary>The server's instructions to the model, such as reading the family notes first.</summary>
    public string? Instructions => _client.ServerInstructions;

    public IReadOnlyList<AssistantTool> Tools { get; }

    /// <summary>
    /// Connects to the family MCP server at <paramref name="endpoint"/>, the family host's own, with the token AI apps
    /// use, and lists the tools the device's chat may use (<see cref="Offered"/>). Fails with
    /// <c>assistant.server_failed</c> when the server doesn't answer.
    /// </summary>
    public static async Task<Result<AssistantTools>> ConnectAsync(Uri endpoint, string token, ToolAccess access, CancellationToken cancellationToken)
    {
        McpClient? client = null;
        try
        {
            HttpClientTransport transport = new(new HttpClientTransportOptions
            {
                Name = "family",
                Endpoint = endpoint,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
            });
            client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
            IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            return new AssistantTools(client,
                [.. tools.Where(tool => Offered(tool.ProtocolTool, access)).Select(tool => new AssistantTool(tool, NeedsApproval(tool.ProtocolTool)))]);
        }
        // The SDK throws these when the server can't be reached or answers with an error.
        catch (Exception exception) when (exception is IOException or InvalidOperationException or McpException or HttpRequestException)
        {
            if (client is not null)
            {
                await client.DisposeAsync();
            }

            // The SDK's message ("Failed to connect transport") hides the cause, which is in the inner exceptions.
            IEnumerable<string> causes = Causes(exception).Select(cause => cause.Message).Distinct();
            return new Error("assistant.server_failed", $"The family MCP server did not answer: {string.Join(": ", causes)}");
        }
    }

    private static IEnumerable<Exception> Causes(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            yield return exception;
        }
    }

    /// <summary>
    /// Whether the chat offers the tool to the model: never the sign-in tools; a tool marked read-only when the device
    /// may read, any other when it may change things. An unmarked tool counts as changing things, as in
    /// <see cref="NeedsApproval"/>.
    /// </summary>
    public static bool Offered(Tool tool, ToolAccess access) =>
        !SignInTools.Contains(tool.Name) && (tool.Annotations?.ReadOnlyHint == true ? access.Read : access.Change);

    /// <summary>
    /// Whether the user must say yes before the tool runs: a tool that isn't read-only and is destructive or reaches
    /// the outside world. Decided from the MCP annotations, not the name, so new tools are covered; a missing hint
    /// counts as the MCP default (not read-only, destructive, open world), so an unmarked tool asks.
    /// </summary>
    public static bool NeedsApproval(Tool tool) =>
        tool.Annotations?.ReadOnlyHint != true
        && (tool.Annotations?.DestructiveHint != false || tool.Annotations?.OpenWorldHint != false);

    public ValueTask DisposeAsync() => _client.DisposeAsync();
}
