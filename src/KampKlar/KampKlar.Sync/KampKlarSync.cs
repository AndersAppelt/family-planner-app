using Family.Core;
using KampKlar.Client;

namespace KampKlar.Sync;

/// <summary>How one child's sync went: its counts, or the error that stopped it.</summary>
public sealed record ChildResult(string Child, Result<SyncCounts> Result);

/// <summary>
/// One sync: reads the list of children, then each child's team page and the details of every activity on it, and
/// saves them in the store. Children are read one at a time, since mit.dbu.dk keeps the selected child in its
/// session. A child that fails doesn't stop the others; the run fails only when the list of children can't be read.
/// Expects a logged-in <see cref="KampKlarClient"/>; it never logs in.
/// </summary>
public sealed class KampKlarSync(KampKlarClient client, KampKlarStore store, TimeProvider? timeProvider = null)
{
    public async Task<Result<List<ChildResult>>> RunAsync(CancellationToken cancellationToken) =>
        await client.ListChildrenAsync(cancellationToken) switch
        {
            Error error => error,
            List<Child> children => await SyncEachAsync(children, cancellationToken),
        };

    private async Task<List<ChildResult>> SyncEachAsync(List<Child> children, CancellationToken cancellationToken)
    {
        List<ChildResult> results = [];
        foreach (Child child in children)
        {
            results.Add(new ChildResult(child.Name, await SyncChildAsync(child, cancellationToken)));
        }

        return results;
    }

    /// <summary>Syncs one child, such as after a reply changed their sign-up.</summary>
    public async Task<Result<SyncCounts>> SyncChildAsync(Child child, CancellationToken cancellationToken) =>
        await client.GetChildActivitiesAsync(child, cancellationToken) switch
        {
            Error error => error,
            ChildActivities read => store.SaveChild(read, DateOnly.FromDateTime((timeProvider ?? TimeProvider.System).GetLocalNow().DateTime)),
        };
}
