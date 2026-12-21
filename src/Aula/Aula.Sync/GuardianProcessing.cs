using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Turns the raw <c>guardian</c> items into the <c>aula_guardians</c> table, like <see cref="ChildProcessing"/>: rows are
/// inserted or updated and never deleted.
/// </summary>
public sealed class GuardianProcessing(AulaStore store)
{
    /// <summary>Returns the number of guardian rows written.</summary>
    public Result<int> Process() =>
        RawItems.Parse<Guardian>(store, GuardianSync.Kind) switch
        {
            Error error => error,
            List<(string AulaId, Guardian Value)> guardians => store.SaveGuardians([.. guardians.Select(guardian => guardian.Value)]),
        };
}
