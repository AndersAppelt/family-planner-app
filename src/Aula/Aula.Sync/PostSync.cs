using System.Globalization;
using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Copies posts for the given institution profiles (the guardian's and the children's) into the store, newest first.
/// It stops paging after a page with an unchanged post, at the end of the list, or at posts older than the window.
/// </summary>
public sealed class PostSync(AulaClient client, AulaStore store, IReadOnlyList<int> institutionProfileIds, TimeProvider? timeProvider = null)
{
    public const string Kind = "post";
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    private const string Method = "posts.getAllPosts";
    private const int PageSize = 10;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public Task<Result<SyncCounts>> SyncAsync() => SyncPageAsync(0, SyncCounts.None);

    private async Task<Result<SyncCounts>> SyncPageAsync(int index, SyncCounts counts) =>
        await client.GetPostsJsonAsync(institutionProfileIds, index, PageSize) switch
        {
            Error error => error,
            JsonElement data => await SaveAndContinueAsync(index, data, counts),
        };

    private async Task<Result<SyncCounts>> SaveAndContinueAsync(int index, JsonElement data, SyncCounts counts) =>
        client.Deserialize<PostsPage>(data, Method) switch
        {
            Error error => error,
            // The model read succeeded, so "posts" is there and in the same order as the typed list.
            PostsPage postsPage => await SavePostsAsync(index, postsPage, data.GetProperty("posts"), counts),
        };

    private async Task<Result<SyncCounts>> SavePostsAsync(int index, PostsPage postsPage, JsonElement rawPosts, SyncCounts counts)
    {
        DateTimeOffset oldest = _timeProvider.GetUtcNow() - Window;
        List<AulaItem> items = postsPage.Posts.Zip(rawPosts.EnumerateArray())
            .TakeWhile(pair => pair.First.Timestamp >= oldest)
            .Select(pair => new AulaItem(Kind, pair.First.Id.ToString(CultureInfo.InvariantCulture), pair.Second.GetRawText()))
            .ToList();
        bool reachedWindowEnd = items.Count < postsPage.Posts.Count;
        // An empty page ends paging even if Aula says there are more, so a wrong flag can't loop forever.
        bool lastPage = !postsPage.HasMorePosts || postsPage.Posts.Count == 0;

        return store.UpsertAll(items) switch
        {
            Error error => error,
            List<UpsertOutcome> outcomes when reachedWindowEnd || lastPage || outcomes.Contains(UpsertOutcome.Unchanged)
                => counts.Add(outcomes),
            List<UpsertOutcome> outcomes => await SyncPageAsync(index + postsPage.Posts.Count, counts.Add(outcomes)),
        };
    }
}
