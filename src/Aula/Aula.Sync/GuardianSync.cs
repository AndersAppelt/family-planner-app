using System.Globalization;
using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// The parent who logged in, at one institution: the same two ids as a child in <c>aula_children</c>, so a family
/// member can be linked to them (docs/features/member-links.md).
/// </summary>
public sealed record Guardian(int InstitutionProfileId, int ProfileId, string Name);

/// <summary>
/// Stores the guardian who logged in from the profile context the run already read, one item per institution, keyed by
/// institution profile id, like <see cref="ChildSync"/>.
/// </summary>
public sealed class GuardianSync(AulaStore store, ProfileContext context)
{
    public const string Kind = "guardian";

    public Result<SyncCounts> Sync() =>
        store.UpsertAll([.. context.Institutions.Select(institution =>
        {
            Guardian guardian = new(institution.InstitutionProfileId, context.InstitutionProfile.ProfileId, context.InstitutionProfile.FullName);
            return new AulaItem(Kind, guardian.InstitutionProfileId.ToString(CultureInfo.InvariantCulture), JsonSerializer.Serialize(guardian, JsonSerializerOptions.Web));
        })]) switch
        {
            Error error => error,
            List<UpsertOutcome> outcomes => SyncCounts.None.Add(outcomes),
        };
}
