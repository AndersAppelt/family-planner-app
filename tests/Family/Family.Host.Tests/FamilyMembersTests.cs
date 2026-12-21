using Family.Core;

namespace Family.Host.Tests;

[TestFixture]
public sealed class FamilyMembersTests
{
    private string _folder = null!;

    private FamilyMembers _members = null!;

    private string MembersPath => Path.Combine(_folder, FamilyMembers.FileName);

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("family-members-tests").FullName;
        _members = new FamilyMembers(MembersPath);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void NoFile_HasNoMembers() =>
        Assert.That(Members(_members.Members()), Is.Empty);

    [Test]
    public void Add_KeepsTheMemberInTheFile()
    {
        FamilyMember added = Member(_members.Add(" Ada ", new DateOnly(2017, 4, 12), DeviceRole.Child, "#2F5D8A"));

        FamilyMember read = Members(new FamilyMembers(MembersPath).Members()).Single();
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(added));
            Assert.That(read.Name, Is.EqualTo("Ada"));
            Assert.That(read.Birthday, Is.EqualTo(new DateOnly(2017, 4, 12)));
            Assert.That(read.Role, Is.EqualTo(DeviceRole.Child));
            Assert.That(File.ReadAllText(MembersPath), Does.Contain("\"Child\""));
        });
    }

    [Test]
    public void Add_WithoutBirthday_IsAllowed() =>
        Assert.That(Member(_members.Add("Ben", null, DeviceRole.Parent, "#B4540F")).Birthday, Is.Null);

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("A name that is far too long to fit anywhere on the members page at all")]
    public void Add_InvalidName_IsAnErrorAndAddsNobody(string name) =>
        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(_members.Add(name, null, DeviceRole.Child, "#2F5D8A")), Is.EqualTo("family.invalid_member_name"));
            Assert.That(File.Exists(MembersPath), Is.False);
        });

    [TestCase("blue")]
    [TestCase("#2F5D8")]
    [TestCase("2F5D8A")]
    public void Add_InvalidColour_IsAnError(string colour) =>
        Assert.That(ErrorCode(_members.Add("Ada", null, DeviceRole.Child, colour)), Is.EqualTo("family.invalid_member_colour"));

    [Test]
    public void Change_ReplacesOnlyThatMember()
    {
        FamilyMember first = Member(_members.Add("Ada", null, DeviceRole.Child, "#2F5D8A"));
        FamilyMember second = Member(_members.Add("Ben", null, DeviceRole.Parent, "#B4540F"));

        FamilyMember[] members = Members(_members.Change(first with { Name = "Ada Lovelace", Role = DeviceRole.Parent }));

        Assert.That(members, Is.EqualTo(new[] { first with { Name = "Ada Lovelace", Role = DeviceRole.Parent }, second }));
    }

    [Test]
    public void Change_UnknownMember_IsAnError() =>
        Assert.That(ErrorCode(_members.Change(new FamilyMember("gone", "Ada", null, DeviceRole.Child, "#2F5D8A"))), Is.EqualTo("family.unknown_member"));

    [Test]
    public void Change_InvalidColour_LeavesTheMemberAsItWas()
    {
        FamilyMember member = Member(_members.Add("Ada", null, DeviceRole.Child, "#2F5D8A"));

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(_members.Change(member with { Colour = "red" })), Is.EqualTo("family.invalid_member_colour"));
            Assert.That(Members(_members.Members()), Is.EqualTo(new[] { member }));
        });
    }

    [Test]
    public void Remove_LeavesTheOthers()
    {
        FamilyMember first = Member(_members.Add("Ada", null, DeviceRole.Child, "#2F5D8A"));
        FamilyMember second = Member(_members.Add("Ben", null, DeviceRole.Parent, "#B4540F"));

        Assert.That(Members(_members.Remove(first.Id)), Is.EqualTo(new[] { second }));
    }

    [Test]
    public void InvalidFile_IsAnError()
    {
        File.WriteAllText(MembersPath, "{ not json");

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(_members.Members()), Is.EqualTo("family.invalid_members"));
            Assert.That(ErrorCode(_members.Add("Ada", null, DeviceRole.Child, "#2F5D8A")), Is.EqualTo("family.invalid_members"));
        });
    }

    private static FamilyMember Member(Result<FamilyMember> result) => result switch
    {
        FamilyMember member => member,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static FamilyMember[] Members(Result<FamilyMember[]> result) => result switch
    {
        FamilyMember[] members => members,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string ErrorCode(Result<FamilyMember> result) => result switch
    {
        FamilyMember member => $"no error but {member.Name}",
        Error error => error.Code,
    };

    private static string ErrorCode(Result<FamilyMember[]> result) => result switch
    {
        FamilyMember[] members => $"no error but {members.Length} members",
        Error error => error.Code,
    };
}
