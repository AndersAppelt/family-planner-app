using Family.Core;

namespace Family.Host.Tests;

[TestFixture]
public sealed class MemberLinksTests
{
    private static readonly MemberLink AdaInAula = new("ada", "Aula", "2002", "Ada Eksempel");
    private static readonly MemberLink AdaFamilyCalendar = new("ada", "Outlook", "calendar-1", "Familien");
    private static readonly MemberLink BenFamilyCalendar = new("ben", "Outlook", "calendar-1", "Familien");

    private string _folder = null!;

    private MemberLinks _links = null!;

    private string LinksPath => Path.Combine(_folder, MemberLinks.FileName);

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("member-links-tests").FullName;
        _links = new MemberLinks(LinksPath);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void NoFile_HasNoLinks() =>
        Assert.That(Links(_links.Links()), Is.Empty);

    [Test]
    public void Link_IsReadBackFromTheFile()
    {
        _ = Links(_links.Link(AdaInAula)); // read back below

        Assert.That(Links(new MemberLinks(LinksPath).Links()), Is.EqualTo(new[] { AdaInAula }));
    }

    [Test]
    public void Links_AreManyToMany()
    {
        _ = Links(_links.Link(AdaInAula)); // read back below
        _ = Links(_links.Link(AdaFamilyCalendar)); // read back below

        Assert.That(Links(_links.Link(BenFamilyCalendar)), Is.EqualTo(new[] { AdaInAula, AdaFamilyCalendar, BenFamilyCalendar }));
    }

    [Test]
    public void Link_TheSameAgain_OnlyUpdatesTheName()
    {
        _ = Links(_links.Link(AdaInAula)); // replaced below

        Assert.That(Links(_links.Link(AdaInAula with { Name = "Ada E." })), Is.EqualTo(new[] { AdaInAula with { Name = "Ada E." } }));
    }

    [TestCase("", "Aula", "2002", "Ada")]
    [TestCase("ada", " ", "2002", "Ada")]
    [TestCase("ada", "Aula", "", "Ada")]
    [TestCase("ada", "Aula", "2002", "")]
    public void Link_WithAnEmptyPart_IsAnErrorAndLinksNothing(string memberId, string app, string appId, string name) =>
        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(_links.Link(new MemberLink(memberId, app, appId, name))), Is.EqualTo("family.invalid_link"));
            Assert.That(File.Exists(LinksPath), Is.False);
        });

    [Test]
    public void Unlink_RemovesOnlyThatLink()
    {
        _ = Links(_links.Link(AdaFamilyCalendar)); // one of two below
        _ = Links(_links.Link(BenFamilyCalendar)); // one of two below

        Assert.That(Links(_links.Unlink("ada", "Outlook", "calendar-1")), Is.EqualTo(new[] { BenFamilyCalendar }));
    }

    [Test]
    public void UnlinkMember_RemovesAllOfTheirLinks()
    {
        _ = Links(_links.Link(AdaInAula)); // removed below
        _ = Links(_links.Link(AdaFamilyCalendar)); // removed below
        _ = Links(_links.Link(BenFamilyCalendar)); // kept below

        Assert.That(Links(_links.UnlinkMember("ada")), Is.EqualTo(new[] { BenFamilyCalendar }));
    }

    [Test]
    public void InvalidFile_IsAnError()
    {
        File.WriteAllText(LinksPath, "{ not json");

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(_links.Links()), Is.EqualTo("family.invalid_links"));
            Assert.That(ErrorCode(_links.Link(AdaInAula)), Is.EqualTo("family.invalid_links"));
        });
    }

    private static MemberLink[] Links(Result<MemberLink[]> result) => result switch
    {
        MemberLink[] links => links,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string ErrorCode(Result<MemberLink[]> result) => result switch
    {
        MemberLink[] links => $"no error but {links.Length} links",
        Error error => error.Code,
    };
}
