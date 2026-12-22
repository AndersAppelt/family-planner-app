using System.Text.Json;
using Family.Core;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Family.Host;

/// <summary>
/// Runs what a parent approved on Today (docs/features/workflows-mvp.md): the block's stored tool call on the family MCP
/// server, the family host's own, with no AI involved. The block is claimed first, so it runs once however many devices
/// show it, and a receipt is left when it succeeds.
/// </summary>
public static class BlockActions
{
    /// <summary>The workflow receipts are kept under, so a workflow's next run doesn't close them.</summary>
    public const string ReceiptsWorkflow = "receipts";

    /// <summary>
    /// Claims <paramref name="block"/>, runs <paramref name="action"/> and leaves a receipt with what the tool said.
    /// When the tool fails the block opens again. Fails with <c>blocks.changed</c> when the block no longer offers the
    /// action, such as when a sync found it answered or another device ran it.
    /// </summary>
    public static async Task<Result<string>> ApproveAsync(string databasePath, Uri endpoint, string token, Block block, BlockAction action,
        TimeProvider timeProvider, CancellationToken cancellationToken) =>
        WithStore(databasePath, timeProvider, store => store.Claim(block.Workflow, block.Key, action)) switch
        {
            Error error => error,
            false => new Error("blocks.changed", $"\"{block.Title}\" changed since it was shown, so nothing was done."),
            true => Finish(databasePath, timeProvider, block, action, await RunAsync(endpoint, token, action, cancellationToken)),
        };

    /// <summary>
    /// Calls the action's tool on the family MCP server at <paramref name="endpoint"/> with the token AI apps use, as a
    /// device that may change things, and returns the tool's text. Fails with <c>blocks.unknown_tool</c> when the server
    /// doesn't offer the tool (its connector is off), and <c>blocks.action_failed</c> when the tool reports an error.
    /// </summary>
    public static async Task<Result<string>> RunAsync(Uri endpoint, string token, BlockAction action, CancellationToken cancellationToken)
    {
        if (Arguments(action) is not Dictionary<string, object?> arguments)
        {
            return new Error("blocks.invalid_arguments", $"The arguments for {action.Tool} are not a JSON object: {action.Arguments}");
        }

        return await AssistantTools.ConnectAsync(endpoint, token, new ToolAccess(Read: false, Change: true), cancellationToken) switch
        {
            Error error => error,
            AssistantTools tools => await CallAsync(tools, action, arguments, cancellationToken),
        };
    }

    private static async Task<Result<string>> CallAsync(AssistantTools tools, BlockAction action, Dictionary<string, object?> arguments,
        CancellationToken cancellationToken)
    {
        await using (tools)
        {
            if (tools.Tools.Select(tool => tool.Tool).OfType<McpClientTool>().FirstOrDefault(tool => tool.Name == action.Tool) is not McpClientTool tool)
            {
                return new Error("blocks.unknown_tool", $"The family MCP server doesn't offer {action.Tool} now; is its connector turned off?");
            }

            try
            {
                CallToolResult result = await tool.CallAsync(arguments, cancellationToken: cancellationToken);
                string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(content => content.Text));
                return result.IsError == true ? new Error("blocks.action_failed", text) : text;
            }
            catch (Exception exception) when (exception is McpException or IOException or HttpRequestException)
            {
                return new Error("blocks.action_failed", $"{action.Tool} failed: {exception.Message}");
            }
        }
    }

    private static Result<string> Finish(string databasePath, TimeProvider timeProvider, Block block, BlockAction action, Result<string> ran) =>
        ran switch
        {
            Error error => Reopened(databasePath, timeProvider, block, error),
            string text => Receipted(databasePath, timeProvider, block, action, text),
        };

    private static Error Reopened(string databasePath, TimeProvider timeProvider, Block block, Error error)
    {
        // best effort: if it can't be reopened, the card stays done and the error still says what happened
        _ = WithStore(databasePath, timeProvider, store => store.Reopen(block.Workflow, block.Key));
        return error;
    }

    private static string Receipted(string databasePath, TimeProvider timeProvider, Block block, BlockAction action, string text)
    {
        // best effort: the action ran, which matters more than its receipt; the device shows the text either way
        _ = WithStore(databasePath, timeProvider, store => store.Add(Receipt(block, action, text)));
        return text;
    }

    internal static Block Receipt(Block block, BlockAction action, string text) =>
        new(ReceiptsWorkflow, $"{block.Workflow}:{block.Key}", BlockType.Receipt, BlockState.Open, $"{action.Label}: {block.Title}", text, block.At);

    // Null when the arguments aren't a JSON object. JsonElement values go to the server as they are.
    internal static Dictionary<string, object?>? Arguments(BlockAction action)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(action.Arguments);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone())
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Result<T> WithStore<T>(string databasePath, TimeProvider timeProvider, Func<BlockStore, Result<T>> use) where T : notnull =>
        BlockStore.Open(databasePath, timeProvider) switch
        {
            Error error => error,
            BlockStore store => Use(store, use),
        };

    private static Result<T> Use<T>(BlockStore store, Func<BlockStore, Result<T>> use) where T : notnull
    {
        using (store)
        {
            return use(store);
        }
    }
}
