using Family.Core;

namespace Family.Host.Tests;

[TestFixture]
public sealed class LinkSuggestionsTests
{
    private static readonly FamilyMember Ada = new("ada", "Ada", null, DeviceRole.Child, "#2F5D8A");
    private static readonly FamilyMember Ben = new("ben", "Ben", null, DeviceRole.Parent, "#B4540F");

    private static readonly Dictionary<string, IReadOnlyList<AppPerson>> People = new()
    {
        ["Aula"] = [new AppPerson("2002", "Ada Eksempel"), new AppPerson("2001", "Ben Eksempel")],
        ["KampKlar"] = [new AppPerson("Ada Eksempel", "Ada Eksempel")],
        ["Outlook"] = [new AppPerson("calendar-1", "Calendar"), new AppPerson("calendar-2", "Ada og Ben")],
    };

    [Test]
    public void AFirstName_MatchesTheFullNamesInEveryApp() =>
        Assert.That(LinkSuggestions.Suggest([Ada], People, []), Is.EquivalentTo(new[]
        {
            new MemberLink("ada", "Aula", "2002", "Ada Eksempel"),
            new MemberLink("ada", "KampKlar", "Ada Eksempel", "Ada Eksempel"),
            new MemberLink("ada", "Outlook", "calendar-2", "Ada og Ben"),
        }));

    [Test]
    public void AFullName_MatchesOnlyTheSameFullName()
    {
        Dictionary<string, IReadOnlyList<AppPerson>> people = new() { ["Aula"] = [new AppPerson("2002", "Ada Eksempel"), new AppPerson("2003", "Ada E.")] };

        Assert.That(LinkSuggestions.Suggest([Ada with { Name = "Ada Eksempel" }], people, []), Is.EqualTo(new[] { new MemberLink("ada", "Aula", "2002", "Ada Eksempel") }));
    }

    [TestCase("ada", "ADA EKSEMPEL")]
    [TestCase("Søren", "SØREN EKSEMPEL")]
    [TestCase(" Ada ", "Ada Eksempel")]
    public void TheMatch_IgnoresCaseAndSpacesAroundTheMembersName(string memberName, string appName)
    {
        Dictionary<string, IReadOnlyList<AppPerson>> people = new() { ["Aula"] = [new AppPerson("2002", appName)] };

        Assert.That(LinkSuggestions.Suggest([Ada with { Name = memberName }], people, []), Has.Length.EqualTo(1));
    }

    [Test]
    public void ASharedCalendar_IsSuggestedForEachMemberInItsName() =>
        Assert.That(LinkSuggestions.Suggest([Ada, Ben], People, []).Where(link => link.App == "Outlook"), Is.EqualTo(new[]
        {
            new MemberLink("ada", "Outlook", "calendar-2", "Ada og Ben"),
            new MemberLink("ben", "Outlook", "calendar-2", "Ada og Ben"),
        }));

    [Test]
    public void AConfirmedLink_IsNotSuggestedAgain()
    {
        MemberLink[] confirmed = [new MemberLink("ada", "Aula", "2002", "Ada Eksempel")];

        Assert.That(LinkSuggestions.Suggest([Ada], People, confirmed).Select(link => link.App), Is.EquivalentTo(new[] { "KampKlar", "Outlook" }));
    }

    [Test]
    public void AnAppWithAnotherConfirmedLink_SuggestsNothingForThatMember()
    {
        MemberLink[] confirmed = [new MemberLink("ada", "Aula", "2009", "Someone else")];

        Assert.That(LinkSuggestions.Suggest([Ada], People, confirmed).Select(link => link.App), Is.EquivalentTo(new[] { "KampKlar", "Outlook" }));
    }

    [Test]
    public void TheSamePersonConfirmedForAnotherMember_IsStillSuggested()
    {
        MemberLink[] confirmed = [new MemberLink("ben", "Outlook", "calendar-2", "Ada og Ben")];

        Assert.That(LinkSuggestions.Suggest([Ada], People, confirmed), Does.Contain(new MemberLink("ada", "Outlook", "calendar-2", "Ada og Ben")));
    }

    [Test]
    public void NoMatchingName_SuggestsNothing() =>
        Assert.That(LinkSuggestions.Suggest([Ada with { Name = "Cille" }], People, []), Is.Empty);
}
