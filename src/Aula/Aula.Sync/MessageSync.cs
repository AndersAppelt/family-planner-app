using System.Globalization;
using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Copies the newest page of messages for every stored thread whose latest message is not stored yet.
/// Runs after <see cref="ThreadSync"/>. Because it works from the store, a thread missed by a failed run is
/// picked up by the next one.
/// </summary>
public sealed class MessageSync(AulaClient client, AulaStore store)
{
    /// <summary>One item per thread: the raw JSON of its newest page of messages.</summary>
    public const string Kind = "thread_messages";

    private const string Method = "messaging.getMessagesForThread";

    public async Task<Result<SyncCounts>> SyncAsync() =>
        store.ThreadsWithNewMessages(ThreadSync.Kind, Kind) switch
        {
            Error error => error,
            List<string> threadIds => await SyncThreadsAsync(threadIds, 0, SyncCounts.None),
        };

    // One thread at a time, recursively: a Result switch inside a loop confuses the compiler's exhaustiveness check.
    private async Task<Result<SyncCounts>> SyncThreadsAsync(List<string> threadIds, int index, SyncCounts counts) =>
        index == threadIds.Count
            ? counts
            : await SyncThreadAsync(threadIds[index]) switch
            {
                Error error => error,
                UpsertOutcome outcome => await SyncThreadsAsync(threadIds, index + 1, counts.Add([outcome])),
            };

    private async Task<Result<UpsertOutcome>> SyncThreadAsync(string threadId) =>
        await client.GetMessagesForThreadJsonAsync(int.Parse(threadId, CultureInfo.InvariantCulture)) switch
        {
            Error error => error,
            JsonElement data => Save(threadId, data),
        };

    // Read with the model first, so only responses the app can use are stored.
    private Result<UpsertOutcome> Save(string threadId, JsonElement data) =>
        client.Deserialize<MessagesPage>(data, Method) switch
        {
            Error error => error,
            MessagesPage => store.Upsert(new AulaItem(Kind, threadId, data.GetRawText())),
        };
}
