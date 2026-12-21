using Family.Core;

namespace Family.Host;

/// <summary>
/// Suggests links between the family's members and the people, or calendars, in their apps
/// (docs/features/member-links.md): a plain name match, since a parent confirms every suggestion.
/// </summary>
public static class LinkSuggestions
{
    /// <summary>
    /// A link for each app person whose name contains a member's name, ignoring case, in the apps where that member has
    /// no confirmed link yet: once a parent has chosen, the app stops guessing. One app person can be suggested for
    /// several members. In the order of the members, then the apps, then the people.
    /// </summary>
    /// <param name="members">The family's members.</param>
    /// <param name="peopleByApp">Each app's people, keyed by the connector's name as a link stores it.</param>
    /// <param name="confirmed">The links confirmed so far.</param>
    public static MemberLink[] Suggest(IReadOnlyList<FamilyMember> members, IReadOnlyDictionary<string, IReadOnlyList<AppPerson>> peopleByApp,
        IReadOnlyList<MemberLink> confirmed) =>
        [.. from member in members
            from app in peopleByApp
            from person in app.Value
            where person.Name.Contains(member.Name.Trim(), StringComparison.OrdinalIgnoreCase)
            where !confirmed.Any(link => link.MemberId == member.Id && link.App == app.Key)
            select new MemberLink(member.Id, app.Key, person.Id, person.Name)];
}
