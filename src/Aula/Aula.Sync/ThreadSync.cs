using System.Globalization;
using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// How many items one sync run inserted, updated or found unchanged, and how many it marked deleted because Aula
/// stopped returning them (only the calendar sync does that).
/// </summary>
public sealed record SyncCounts(int Inserted, int Updated, int Unchanged, int Deleted = 0)
{
    public static readonly SyncCounts None = new(0, 0, 0);

    public SyncCounts Add(IReadOnlyList<UpsertOutcome> outcomes) => new(
        Inserted + outcomes.Count(outcome => outcome == UpsertOutcome.Inserted),
        Updated + outcomes.Count(outcome => outcome == UpsertOutcome.Updated),
        Unchanged + outcomes.Count(outcome => outcome == UpsertOutcome.Unchanged));
}

/// <summary>
/// Copies the message thread list into the store, newest first. It stops paging after a page with an unchanged
/// thread (older threads have not changed either), at the end of the list, or at threads older than the window.
/// </summary>
public sealed class ThreadSync(AulaClient client, AulaStore store, TimeProvider? timeProvider = null)
{
    public const string Kind = "thread";
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    private const string Method = "messaging.getThreads";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public Task<Result<SyncCounts>> SyncAsync() => SyncPageAsync(0, SyncCounts.None);

    private async Task<Result<SyncCounts>> SyncPageAsync(int page, SyncCounts counts) =>
        await client.GetThreadsJsonAsync(page) switch
        {
            Error error => error,
            JsonElement data => await SaveAndContinueAsync(page, data, counts),
        };

    private async Task<Result<SyncCounts>> SaveAndContinueAsync(int page, JsonElement data, SyncCounts counts) =>
        client.Deserialize<ThreadsPage>(data, Method) switch
        {
            Error error => error,
            // The model read succeeded, so "threads" is there and in the same order as the typed list.
            ThreadsPage threadsPage => await SaveThreadsAsync(page, threadsPage, data.GetProperty("threads"), counts),
        };

    private async Task<Result<SyncCounts>> SaveThreadsAsync(int page, ThreadsPage threadsPage, JsonElement rawThreads, SyncCounts counts)
    {
        DateTimeOffset oldest = _timeProvider.GetUtcNow() - Window;
        List<AulaItem> items = threadsPage.Threads.Zip(rawThreads.EnumerateArray())
            .TakeWhile(pair => pair.First.LatestMessage.SendDateTime >= oldest)
            .Select(pair => new AulaItem(Kind, pair.First.Id.ToString(CultureInfo.InvariantCulture), pair.Second.GetRawText()))
            .ToList();
        bool reachedWindowEnd = items.Count < threadsPage.Threads.Count;

        return store.UpsertAll(items) switch
        {
            Error error => error,
            List<UpsertOutcome> outcomes when reachedWindowEnd || !threadsPage.MoreMessagesExist || outcomes.Contains(UpsertOutcome.Unchanged)
                => counts.Add(outcomes),
            List<UpsertOutcome> outcomes => await SyncPageAsync(page + 1, counts.Add(outcomes)),
        };
    }
}
