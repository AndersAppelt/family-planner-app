using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Family.Core;
using Microsoft.Extensions.AI;

namespace Family.Host;

/// <summary>One request as the log holds it: when, to which endpoint and model, the messages sent, and where and how it was written.</summary>
public sealed record LoggedRequest(DateTimeOffset Time, string Endpoint, string Model, IReadOnlyList<ChatMessage> Messages, string File, int Line, string Json);

/// <summary>The log's requests, newest first, and each line that could not be read, by file and line number.</summary>
public sealed record RequestLogContents(IReadOnlyList<LoggedRequest> Requests, IReadOnlyList<string> Problems);

/// <summary>
/// The log of every request to the assistant's model, one JSON line per request in a file per day (UTC) in
/// <paramref name="folder"/>: the time, the endpoint, the model, and the messages sent, tool results included. It holds
/// family data, so it lives in the data folder like family.db. Kept until deleted by hand.
/// </summary>
public sealed class AssistantRequestLog(string folder, Uri endpoint, string model, TimeProvider timeProvider)
{
    /// <summary>The log folder's name in the data folder.</summary>
    public const string FolderName = "assistant-log";

    private static readonly JsonTypeInfo MessagesType = AIJsonUtilities.DefaultOptions.GetTypeInfo(typeof(IList<ChatMessage>));

    /// <summary>Appends one request; fails with <c>assistant.log_failed</c> when the file can't be written.</summary>
    public Result<string> Write(IEnumerable<ChatMessage> messages)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        string path = Path.Combine(folder, $"{now:yyyy-MM-dd}.jsonl");
        JsonObject line = new()
        {
            ["time"] = now.ToString("O"),
            ["endpoint"] = endpoint.ToString(),
            ["model"] = model,
            ["messages"] = JsonSerializer.SerializeToNode(messages.ToList(), MessagesType),
        };
        try
        {
            _ = Directory.CreateDirectory(folder); // returns the folder
            File.AppendAllText(path, line.ToJsonString() + "\n");
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("assistant.log_failed", $"Could not write the request log {path}, so nothing was sent: {exception.Message}");
        }
    }

    /// <summary>
    /// Reads every day file in <paramref name="folder"/>. A line that isn't a logged request is reported in
    /// <see cref="RequestLogContents.Problems"/> and the rest are still read; no folder yet is an empty log. Fails with
    /// <c>assistant.log_unreadable</c> when a file can't be read.
    /// </summary>
    public static Result<RequestLogContents> Read(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return new RequestLogContents([], []);
        }

        List<LoggedRequest> requests = [];
        List<string> problems = [];
        try
        {
            foreach (string path in Directory.GetFiles(folder, "*.jsonl").Order(StringComparer.Ordinal))
            {
                string[] lines = File.ReadAllLines(path);
                for (int index = 0; index < lines.Length; index++)
                {
                    if (lines[index].Length > 0)
                    {
                        Collect(Parse(lines[index], Path.GetFileName(path), index + 1), requests, problems);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("assistant.log_unreadable", $"Could not read the request log in {folder}: {exception.Message}");
        }

        return new RequestLogContents([.. requests.OrderByDescending(request => request.Time)], problems);
    }

    private static Result<LoggedRequest> Parse(string line, string file, int number)
    {
        try
        {
            return JsonNode.Parse(line) is JsonObject entry
                && entry["time"]?.GetValue<string>() is string time
                && DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset sentAt)
                && entry["endpoint"]?.GetValue<string>() is string endpoint
                && entry["model"]?.GetValue<string>() is string model
                && entry["messages"] is JsonNode messages
                && messages.Deserialize(MessagesType) is IList<ChatMessage> sent
                ? new LoggedRequest(sentAt, endpoint, model, [.. sent], file, number, line)
                : new Error("assistant.log_line_unreadable", $"{file} line {number}: it is not a logged request.");
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or NotSupportedException)
        {
            return new Error("assistant.log_line_unreadable", $"{file} line {number}: {exception.Message}");
        }
    }

    private static void Collect(Result<LoggedRequest> parsed, List<LoggedRequest> requests, List<string> problems)
    {
        switch (parsed)
        {
            case LoggedRequest request:
                requests.Add(request);
                break;
            case Error error:
                problems.Add(error.Message);
                break;
        }
    }
}
