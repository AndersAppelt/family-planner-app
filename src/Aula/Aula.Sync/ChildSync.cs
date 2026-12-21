using System.Globalization;
using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Stores the guardian's children from the profile context the run already read, one item per child, keyed by
/// institution profile id. The JSON is the child as the model reads it, not Aula's whole object: the profile context
/// is read typed, and a raw copy would need a second request for a few fields.
/// </summary>
public sealed class ChildSync(AulaStore store, IReadOnlyList<ProfileContextChild> children)
{
    public const string Kind = "child";

    public Result<SyncCounts> Sync() =>
        store.UpsertAll([.. children.Select(child =>
            new AulaItem(Kind, child.Id.ToString(CultureInfo.InvariantCulture), JsonSerializer.Serialize(child, JsonSerializerOptions.Web)))]) switch
        {
            Error error => error,
            List<UpsertOutcome> outcomes => SyncCounts.None.Add(outcomes),
        };
}
