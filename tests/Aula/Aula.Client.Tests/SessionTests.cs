using System.Net;
using System.Runtime.Versioning;

namespace Aula.Client.Tests;

[TestFixture]
public class SavedCookieTests
{
    [Test]
    public void PersistentCookie_SurvivesRoundTripThroughNetCookie()
    {
        SavedCookie saved = new("session", "abc", ".aula.dk", "/", 1_900_000_000, Secure: true, HttpOnly: true);

        SavedCookie roundTripped = SavedCookie.FromNet(saved.ToNetCookie());

        Assert.That(roundTripped, Is.EqualTo(saved));
    }

    [Test]
    public void SessionCookie_HasNoExpiry()
    {
        SavedCookie saved = new("session", "abc", ".aula.dk", "/", -1, Secure: true, HttpOnly: false);

        Cookie cookie = saved.ToNetCookie();

        Assert.That(cookie.Expires, Is.EqualTo(DateTime.MinValue));
        Assert.That(SavedCookie.FromNet(cookie).Expires, Is.EqualTo(-1));
    }

    [Test]
    public void EmptyPath_DefaultsToRoot()
    {
        SavedCookie saved = new("session", "abc", ".aula.dk", "", -1, Secure: false, HttpOnly: false);

        Assert.That(saved.ToNetCookie().Path, Is.EqualTo("/"));
    }
}

[TestFixture]
public class SessionStoreTests
{
    private string _path = null!;

    [SetUp]
    public void SetUp() => _path = Path.Combine(Path.GetTempPath(), $"aula-session-test-{Guid.NewGuid():N}.json");

    [TearDown]
    public void TearDown() => File.Delete(_path);

    [Test]
    public void SavedSession_LoadsBack()
    {
        SessionStore store = new(_path);
        SavedSession session = new(
            DateTimeOffset.Parse("2026-11-30T08:00:00+01:00"),
            DateTimeOffset.Parse("2026-11-30T09:00:00+01:00"),
            21,
            [new SavedCookie("session", "abc", ".aula.dk", "/", -1, true, true)]);

        store.Save(session);
        SavedSession? loaded = store.Load();

        Assert.That(loaded, Is.Not.Null);
        Assert.That(loaded!.LoggedInAt, Is.EqualTo(session.LoggedInAt));
        Assert.That(loaded.ApiVersion, Is.EqualTo(21));
        Assert.That(loaded.Cookies, Is.EqualTo(session.Cookies));
    }

    [Test]
    [Platform(Exclude = "Win")]
    [UnsupportedOSPlatform("windows")]
    public void SavedFile_IsReadableByOwnerOnly()
    {
        SessionStore store = new(_path);

        store.Save(new SavedSession(DateTimeOffset.Now, DateTimeOffset.Now, null, []));

        Assert.That(File.GetUnixFileMode(_path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Test]
    public void MissingFile_LoadsAsNull()
    {
        Assert.That(new SessionStore(_path).Load(), Is.Null);
    }

    [Test]
    public void CorruptFile_LoadsAsNull()
    {
        File.WriteAllText(_path, "{ not json");

        Assert.That(new SessionStore(_path).Load(), Is.Null);
    }
}
