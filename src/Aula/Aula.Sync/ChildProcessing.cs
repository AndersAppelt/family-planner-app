using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Turns the raw <c>child</c> items into the <c>aula_children</c> table. Reads every raw item on each run; rows are
/// inserted or updated and never deleted.
/// </summary>
public sealed class ChildProcessing(AulaStore store)
{
    /// <summary>Returns the number of children written.</summary>
    public Result<int> Process() =>
        RawItems.Parse<ProfileContextChild>(store, ChildSync.Kind) switch
        {
            Error error => error,
            List<(string AulaId, ProfileContextChild Value)> children => store.SaveChildren([.. children.Select(child => child.Value)]),
        };
}
