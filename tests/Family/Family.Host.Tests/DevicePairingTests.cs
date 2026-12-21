using Family.Core;

namespace Family.Host.Tests;

[TestFixture]
public sealed class DevicePairingTests
{
    private string _folder = null!;

    private Clock _clock = null!;

    private FamilyMembers _members = null!;

    private DevicePairing _pairing = null!;

    private string DevicesPath => Path.Combine(_folder, DevicePairing.FileName);

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("device-pairing-tests").FullName;
        _clock = new Clock();
        _members = new FamilyMembers(Path.Combine(_folder, FamilyMembers.FileName));
        _pairing = new DevicePairing(DevicesPath, _clock, _members);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void NoCode_CurrentCodeIsNullAndPairingFails() =>
        Assert.Multiple(() =>
        {
            Assert.That(_pairing.CurrentCode(), Is.Null);
            Assert.That(ErrorCode(_pairing.Pair("123456", "Kitchen iPad")), Is.EqualTo("family.no_pairing_code"));
        });

    [Test]
    public void NewCode_IsSixDigitsForTenMinutes()
    {
        PairingCode code = _pairing.NewCode(DeviceRole.Parent);

        Assert.Multiple(() =>
        {
            Assert.That(code.Code, Does.Match("^[0-9]{6}$"));
            Assert.That(code.ExpiresAt, Is.EqualTo(_clock.Now + TimeSpan.FromMinutes(10)));
            Assert.That(_pairing.CurrentCode(), Is.EqualTo(code));
        });
    }

    [Test]
    public void Pair_RightCode_GivesATokenThatSignsInAndKeepsOnlyItsHash()
    {
        string token = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent).Code, " Kitchen iPad "));

        PairedDevice device = Devices(_pairing.Devices()).Single();
        Assert.Multiple(() =>
        {
            Assert.That(_pairing.RoleOf(token), Is.EqualTo(DeviceRole.Parent));
            Assert.That(device.Name, Is.EqualTo("Kitchen iPad"));
            Assert.That(device.PairedAt, Is.EqualTo(_clock.Now));
            Assert.That(File.ReadAllText(DevicesPath), Does.Not.Contain(token));
        });
    }

    [Test]
    public void Pair_CodeWorksOnce()
    {
        string code = _pairing.NewCode(DeviceRole.Parent).Code;
        _ = Token(_pairing.Pair(code, "Kitchen iPad"));

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(_pairing.Pair(code, "Another iPad")), Is.EqualTo("family.no_pairing_code"));
            Assert.That(_pairing.CurrentCode(), Is.Null);
        });
    }

    [Test]
    public void Pair_ExpiredCode_Fails()
    {
        string code = _pairing.NewCode(DeviceRole.Parent).Code;
        _clock.Now += TimeSpan.FromMinutes(10);

        Assert.That(ErrorCode(_pairing.Pair(code, "Kitchen iPad")), Is.EqualTo("family.no_pairing_code"));
    }

    [Test]
    public void Pair_FiveWrongTries_DiscardTheCode()
    {
        string code = _pairing.NewCode(DeviceRole.Parent).Code;
        string wrong = code == "000000" ? "111111" : "000000";
        for (int tries = 0; tries < 4; tries++)
        {
            Assert.That(ErrorCode(_pairing.Pair(wrong, "Kitchen iPad")), Is.EqualTo("family.wrong_pairing_code"));
        }

        Assert.That(_pairing.CurrentCode(), Is.Not.Null, "four wrong tries keep the code");
        Assert.That(ErrorCode(_pairing.Pair(wrong, "Kitchen iPad")), Is.EqualTo("family.wrong_pairing_code"));

        Assert.That(ErrorCode(_pairing.Pair(code, "Kitchen iPad")), Is.EqualTo("family.no_pairing_code"));
    }

    [TestCase("")]
    [TestCase("   ")]
    public void Pair_NoName_FailsAndKeepsTheCode(string name)
    {
        string code = _pairing.NewCode(DeviceRole.Parent).Code;

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(_pairing.Pair(code, name)), Is.EqualTo("family.invalid_device_name"));
            Assert.That(_pairing.CurrentCode()?.Code, Is.EqualTo(code));
        });
    }

    [Test]
    public void Remove_TheDeviceNoLongerSignsIn_TheOthersStill()
    {
        string first = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent).Code, "Kitchen iPad"));
        string second = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent).Code, "Phone"));
        string firstId = Devices(_pairing.Devices()).Single(device => device.Name == "Kitchen iPad").Id;

        PairedDevice[] left = Devices(_pairing.Remove(firstId));

        Assert.Multiple(() =>
        {
            Assert.That(left.Select(device => device.Name), Is.EqualTo(new[] { "Phone" }));
            Assert.That(_pairing.RoleOf(first), Is.Null);
            Assert.That(_pairing.RoleOf(second), Is.EqualTo(DeviceRole.Parent));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not-a-token")]
    public void RoleOf_UnknownToken_IsNull(string? token)
    {
        _ = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent).Code, "Kitchen iPad"));

        Assert.That(_pairing.RoleOf(token), Is.Null);
    }

    [Test]
    public void Pair_TheDeviceGetsTheRoleTheCodeWasShownFor()
    {
        string token = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Child).Code, "Tablet"));

        Assert.Multiple(() =>
        {
            Assert.That(_pairing.RoleOf(token), Is.EqualTo(DeviceRole.Child));
            Assert.That(Devices(_pairing.Devices()).Single().Role, Is.EqualTo(DeviceRole.Child));
        });
    }

    [Test]
    public void SetOwner_ChangesOnlyThatDevicesRole()
    {
        string tablet = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent).Code, "Tablet"));
        string phone = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent).Code, "Phone"));
        string tabletId = Devices(_pairing.Devices()).Single(device => device.Name == "Tablet").Id;

        PairedDevice[] devices = Devices(_pairing.SetOwner(tabletId, DeviceRole.Child, memberId: null));

        Assert.Multiple(() =>
        {
            Assert.That(devices.Select(device => device.Role), Is.EqualTo(new[] { DeviceRole.Child, DeviceRole.Parent }));
            Assert.That(_pairing.RoleOf(tablet), Is.EqualTo(DeviceRole.Child));
            Assert.That(_pairing.RoleOf(phone), Is.EqualTo(DeviceRole.Parent));
        });
    }

    [Test]
    public void AMembersDevice_HasTheMembersRoleAndFollowsIt()
    {
        FamilyMember member = Member(_members.Add("Ada", null, DeviceRole.Child, "#2F5D8A"));
        PairingCode code = _pairing.NewCode(DeviceRole.Parent, member.Id);
        string token = Token(_pairing.Pair(code.Code, "Tablet"));

        DeviceRole? before = _pairing.RoleOf(token);
        _ = Members(_members.Change(member with { Role = DeviceRole.Parent })); // the devices are read below

        Assert.Multiple(() =>
        {
            Assert.That(code.MemberId, Is.EqualTo(member.Id));
            Assert.That(Devices(_pairing.Devices()).Single().MemberId, Is.EqualTo(member.Id));
            Assert.That(before, Is.EqualTo(DeviceRole.Child));
            Assert.That(_pairing.RoleOf(token), Is.EqualTo(DeviceRole.Parent));
        });
    }

    [Test]
    public void SetOwner_GivesASharedDeviceToAMember()
    {
        FamilyMember member = Member(_members.Add("Ada", null, DeviceRole.Child, "#2F5D8A"));
        string token = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent).Code, "Tablet"));

        _ = Devices(_pairing.SetOwner(Devices(_pairing.Devices()).Single().Id, DeviceRole.Parent, member.Id)); // read below

        Assert.That(_pairing.RoleOf(token), Is.EqualTo(DeviceRole.Child));
    }

    [Test]
    public void ADeviceWhoseMemberIsGone_SignsNobodyIn()
    {
        FamilyMember member = Member(_members.Add("Ada", null, DeviceRole.Parent, "#2F5D8A"));
        string token = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent, member.Id).Code, "Phone"));

        _ = Members(_members.Remove(member.Id)); // the device is checked below

        Assert.That(_pairing.RoleOf(token), Is.Null);
    }

    [Test]
    public void AnUnreadableMembersFile_SignsMembersDevicesOutButNotSharedOnes()
    {
        FamilyMember member = Member(_members.Add("Ada", null, DeviceRole.Parent, "#2F5D8A"));
        string phone = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent, member.Id).Code, "Phone"));
        string kitchen = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Child).Code, "Kitchen iPad"));

        File.WriteAllText(Path.Combine(_folder, FamilyMembers.FileName), "{ not json");

        Assert.Multiple(() =>
        {
            Assert.That(_pairing.RoleOf(phone), Is.Null);
            Assert.That(_pairing.RoleOf(kitchen), Is.EqualTo(DeviceRole.Child));
        });
    }

    [Test]
    public void RemoveDevicesOf_RemovesOnlyThatMembersDevices()
    {
        FamilyMember first = Member(_members.Add("Ada", null, DeviceRole.Parent, "#2F5D8A"));
        FamilyMember second = Member(_members.Add("Ben", null, DeviceRole.Child, "#B4540F"));
        string phone = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent, first.Id).Code, "Phone"));
        string tablet = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent, second.Id).Code, "Tablet"));
        string kitchen = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Parent).Code, "Kitchen iPad"));

        PairedDevice[] left = Devices(_pairing.RemoveDevicesOf(first.Id));

        Assert.Multiple(() =>
        {
            Assert.That(left.Select(device => device.Name), Is.EqualTo(new[] { "Tablet", "Kitchen iPad" }));
            Assert.That(_pairing.RoleOf(phone), Is.Null);
            Assert.That(_pairing.RoleOf(tablet), Is.EqualTo(DeviceRole.Child));
            Assert.That(_pairing.RoleOf(kitchen), Is.EqualTo(DeviceRole.Parent));
        });
    }

    // devices.json from before members has no member; those devices stay shared, with the role they had.
    [Test]
    public void ADeviceWithoutAMemberInTheFile_KeepsItsRole()
    {
        string token = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Child).Code, "Old iPad"));
        File.WriteAllText(DevicesPath, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(DevicesPath), ",\\s*\"memberId\":\\s*null", ""));

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(DevicesPath), Does.Not.Contain("memberId"));
            Assert.That(_pairing.RoleOf(token), Is.EqualTo(DeviceRole.Child));
        });
    }

    // devices.json from before roles has no role; those devices stay a parent's.
    [Test]
    public void ADeviceWithoutARoleInTheFile_IsAParents()
    {
        string token = Token(_pairing.Pair(_pairing.NewCode(DeviceRole.Child).Code, "Old iPad"));
        File.WriteAllText(DevicesPath, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(DevicesPath), ",\\s*\"role\":\\s*\"Child\"", ""));

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(DevicesPath), Does.Not.Contain("role"));
            Assert.That(_pairing.RoleOf(token), Is.EqualTo(DeviceRole.Parent));
        });
    }

    [Test]
    public void InvalidFile_SignsNobodyInAndIsAnError()
    {
        File.WriteAllText(DevicesPath, "{ not json");

        Assert.Multiple(() =>
        {
            Assert.That(_pairing.RoleOf("anything"), Is.Null);
            Assert.That(ErrorCode(_pairing.Devices()), Is.EqualTo("family.invalid_devices"));
        });
    }

    private static string Token(Result<string> result) => result switch
    {
        string token => token,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static PairedDevice[] Devices(Result<PairedDevice[]> result) => result switch
    {
        PairedDevice[] devices => devices,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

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

    private static string ErrorCode(Result<string> result) => result switch
    {
        string token => $"no error but the token {token}",
        Error error => error.Code,
    };

    private static string ErrorCode(Result<PairedDevice[]> result) => result switch
    {
        PairedDevice[] devices => $"no error but {devices.Length} devices",
        Error error => error.Code,
    };

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
