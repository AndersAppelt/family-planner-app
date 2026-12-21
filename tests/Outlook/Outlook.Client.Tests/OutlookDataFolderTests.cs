using System.Runtime.Versioning;
using Family.Core;

namespace Outlook.Client.Tests;

[TestFixture]
public class OutlookDataFolderTests
{
    private const string ClientId = "00000000-1111-2222-3333-444444444444";

    private const string BuiltInClientId = "55555555-6666-7777-8888-999999999999";

    private string _folder = null!;

    [SetUp]
    public void SetUp() => _folder = Path.Combine(Path.GetTempPath(), $"outlook-tests-{Guid.NewGuid()}");

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Test]
    public void ReadTokenCache_WithoutAFile_ReturnsNull() =>
        Assert.That(new OutlookDataFolder(_folder).ReadTokenCache(), Is.Null);

    [Test]
    public void WriteTokenCache_ThenRead_ReturnsTheSameBytes()
    {
        OutlookDataFolder dataFolder = new(_folder);

        dataFolder.WriteTokenCache([1, 2, 3]);
        dataFolder.WriteTokenCache([4, 5]);

        Assert.That(dataFolder.ReadTokenCache(), Is.EqualTo(new byte[] { 4, 5 }));
    }

    [Test]
    public void WriteTokenCache_SavesAtTheSameTime_ReadersOnlySeeWholeSaves()
    {
        OutlookDataFolder dataFolder = new(_folder);
        byte[][] saves = [.. Enumerable.Range(1, 8).Select(save => Enumerable.Repeat((byte)save, 256 * 1024 * save).ToArray())];
        dataFolder.WriteTokenCache(saves[0]);
        List<byte[]> reads = [];

        Task writers = Task.WhenAll(saves.Select(save => Task.Run(() =>
        {
            for (int round = 0; round < 20; round++)
            {
                dataFolder.WriteTokenCache(save);
            }
        })));
        while (!writers.IsCompleted)
        {
            reads.Add(dataFolder.ReadTokenCache()!);
        }

        writers.GetAwaiter().GetResult(); // throws if a write failed
        reads.Add(dataFolder.ReadTokenCache()!);
        Assert.Multiple(() =>
        {
            Assert.That(reads, Has.All.Matches<byte[]>(read => saves.Any(save => save.AsSpan().SequenceEqual(read))));
            Assert.That(Directory.GetFiles(_folder), Is.EqualTo(new[] { dataFolder.TokenCachePath }), "no temporary files are left");
        });
    }

    [Test]
    [Platform(Exclude = "Win")]
    [UnsupportedOSPlatform("windows")]
    public void WriteTokenCache_IsReadableByTheUserOnly()
    {
        OutlookDataFolder dataFolder = new(_folder);

        dataFolder.WriteTokenCache([1]);

        Assert.That(File.GetUnixFileMode(dataFolder.TokenCachePath), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Test]
    public void WriteClientId_ThenRead_ReturnsIt()
    {
        OutlookDataFolder dataFolder = new(_folder);

        string written = Unwrap(dataFolder.WriteClientId(ClientId));

        Assert.That(Unwrap(dataFolder.ReadClientId()), Is.EqualTo(written));
    }

    [Test]
    public void WriteClientId_NotAGuid_ReturnsAnErrorAndSavesNothing()
    {
        OutlookDataFolder dataFolder = new(_folder);

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(dataFolder.WriteClientId("not-an-id")), Is.EqualTo("outlook.invalid_client_id"));
            Assert.That(File.Exists(dataFolder.SettingsPath), Is.False);
        });
    }

    [Test]
    public void ReadClientId_WithoutSettings_ReturnsNotConfigured() =>
        Assert.That(ErrorCode(new OutlookDataFolder(_folder).ReadClientId()), Is.EqualTo("outlook.not_configured"));

    [Test]
    public void ReadClientId_WithoutSettings_ReturnsTheBuiltInId() =>
        Assert.That(Unwrap(new OutlookDataFolder(_folder, BuiltInClientId).ReadClientId()), Is.EqualTo(BuiltInClientId));

    [Test]
    public void ReadClientId_SavedSettings_WinOverTheBuiltInId()
    {
        _ = new OutlookDataFolder(_folder).WriteClientId(ClientId);

        Assert.That(Unwrap(new OutlookDataFolder(_folder, BuiltInClientId).ReadClientId()), Is.EqualTo(ClientId));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not-an-id")]
    public void ReadClientId_NoValidBuiltInId_ReturnsNotConfigured(string? builtInClientId) =>
        Assert.That(ErrorCode(new OutlookDataFolder(_folder, builtInClientId).ReadClientId()), Is.EqualTo("outlook.not_configured"));

    [Test]
    public void ReadClientId_BrokenSettings_ReturnsInvalidSettings()
    {
        OutlookDataFolder dataFolder = new(_folder);
        _ = Directory.CreateDirectory(_folder);
        File.WriteAllText(dataFolder.SettingsPath, "{ not json");

        Assert.That(ErrorCode(dataFolder.ReadClientId()), Is.EqualTo("outlook.invalid_settings"));
    }

    [Test]
    public async Task GetAccessToken_NeverSignedIn_ReturnsSignInRequired()
    {
        OutlookSignIn signIn = new(ClientId, new OutlookDataFolder(_folder));

        Result<string> token = await signIn.GetAccessTokenAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(token), Is.EqualTo("outlook.sign_in_required"));
            Assert.That(ErrorMessage(token), Does.Contain("outlook_sign_in"), "the message names the MCP sign-in tool");
        });
    }

    [Test]
    public async Task GetAccessToken_UnreadableTokenCache_ReturnsSignInRequired()
    {
        OutlookDataFolder dataFolder = new(_folder);
        dataFolder.WriteTokenCache("{}{\"two\":\"saves\"}"u8.ToArray());
        OutlookSignIn signIn = new(ClientId, dataFolder);

        Result<string> token = await signIn.GetAccessTokenAsync(CancellationToken.None);

        Assert.That(ErrorCode(token), Is.EqualTo("outlook.sign_in_required"), "signing in again writes a new cache");
    }

    private static string Unwrap(Result<string> result) => result switch
    {
        string value => value,
        Error error => throw new AssertionException($"Expected a value, got {error.Code}: {error.Message}"),
    };

    private static string ErrorCode(Result<string> result) => result switch
    {
        string value => throw new AssertionException($"Expected an error, got '{value}'"),
        Error error => error.Code,
    };

    private static string ErrorMessage(Result<string> result) => result switch
    {
        string value => throw new AssertionException($"Expected an error, got '{value}'"),
        Error error => error.Message,
    };
}
