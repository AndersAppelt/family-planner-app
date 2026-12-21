using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Turns the raw <c>post</c> items into the <c>aula_posts</c> and <c>aula_post_children</c> tables. Reads every raw
/// item on each run; rows are inserted or updated and never deleted.
/// </summary>
public sealed class PostProcessing(AulaStore store)
{
    /// <summary>Returns the number of posts written.</summary>
    public Result<int> Process() =>
        RawItems.Parse<Post>(store, PostSync.Kind) switch
        {
            Error error => error,
            List<(string AulaId, Post Value)> posts => store.SavePosts([.. posts.Select(post => post.Value)]),
        };
}
