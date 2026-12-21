using Family.Core;
using Microsoft.Data.Sqlite;

namespace Family.Host.Tests;

[TestFixture]
public sealed class AppSyncTests
{
    private static readonly DateTimeOffset Morning = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);

    private FakeClock _clock = null!;

    private string _folder = null!;

    private string ConfigPath => Path.Combine(_folder, HostConfig.FileName);

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("app-sync-tests").FullName;
        _clock = new FakeClock { Now = Morning };
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools(); // pooled connections keep family.db open
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task SyncsOnlyTheSignedInConnectorsThatKeepACopyAndNeverSignsIn()
    {
        FakeConnector school = new("Aula");
        FakeLiveConnector calendar = new("Outlook");
        FakeConnector football = new("KampKlar") { LoginNeeded = true };

        ConnectorStatus[] states = States(await new AppSync(ConfigPath, [school, calendar, football], _clock).SyncAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(states, Is.EqualTo(new[]
            {
                new ConnectorStatus("Aula", ConnectorState.Ready, "Synced.", Morning),
                new ConnectorStatus("Outlook", ConnectorState.Ready, "Outlook status"),
                new ConnectorStatus("KampKlar", ConnectorState.NeedsSignIn, "KampKlar status"),
            }));
            Assert.That(school.SyncCalls, Is.EqualTo(1));
            Assert.That(football.SyncCalls, Is.Zero);
        });
    }

    // 61 checks a minute apart: due at the start, after 30 minutes and after 60.
    [Test]
    public async Task TheScheduleSyncsAtTheStartAndEveryThirtyMinutes()
    {
        FakeConnector school = new("Aula");
        AppSync sync = new(ConfigPath, [school], _clock);
        int checks = 0;

        await sync.RunScheduleAsync(_ =>
        {
            _clock.Now += AppSync.CheckInterval;
            return ValueTask.FromResult(++checks <= 60);
        }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(school.SyncCalls, Is.EqualTo(3));
            Assert.That(sync.NextSync, Is.EqualTo(Morning.AddMinutes(90)));
        });
    }

    [Test]
    public async Task TheScheduleEndsQuietlyWhenTheHostStops()
    {
        AppSync sync = new(ConfigPath, [new FakeConnector("Aula")], _clock);
        using CancellationTokenSource stopping = new();

        await stopping.CancelAsync();

        Assert.DoesNotThrowAsync(() => sync.RunScheduleAsync(cancellationToken => ValueTask.FromCanceled<bool>(cancellationToken), stopping.Token));
    }

    // Every open page shows a sync it didn't start, such as the schedule's.
    [Test]
    public async Task EverySyncIsAnnouncedWhenItStartsAndWithItsResult()
    {
        FakeConnector school = new("Aula");
        AppSync sync = new(ConfigPath, [school], _clock);
        List<string> heard = [];
        sync.SyncStarted += () => heard.Add($"started, syncing {sync.IsSyncing}");
        sync.Synced += result => heard.Add($"synced {States(result).Single().Message}, syncing {sync.IsSyncing}");

        _ = States(await sync.SyncAsync(CancellationToken.None)); // the events carry what this test checks

        Assert.That(heard, Is.EqualTo(new[] { "started, syncing True", "synced Synced., syncing False" }));
    }

    [Test]
    public async Task ATurnedOffConnectorIsNotSynced()
    {
        File.WriteAllText(ConfigPath, """{ "connectors": { "aula": false } }""");
        FakeConnector school = new("Aula");

        ConnectorStatus[] states = States(await new AppSync(ConfigPath, [school], _clock).SyncAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(states.Single().State, Is.EqualTo(ConnectorState.Off));
            Assert.That(school.SyncCalls, Is.Zero);
        });
    }

    [Test]
    public async Task AFailedSyncKeepsTheLastSuccessfulSync()
    {
        FakeConnector school = new("Aula");
        AppSync sync = new(ConfigPath, [school], _clock);
        _ = States(await sync.SyncAsync(CancellationToken.None)); // the first sync succeeds in the morning

        _clock.Now = Morning.AddMinutes(30);
        school.SyncFails = true;
        ConnectorStatus[] states = States(await sync.SyncAsync(CancellationToken.None));

        Assert.That(states.Single(), Is.EqualTo(new ConnectorStatus("Aula", ConnectorState.Failed, "Aula is down.", Morning)));
    }

    [Test]
    public async Task AReportWithErrorsIsAFailedSync()
    {
        FakeConnector school = new("Aula") { SyncErrors = [new Error("test.part_failed", "Posts failed."), new Error("test.part_failed", "Events failed.")] };

        ConnectorStatus[] states = States(await new AppSync(ConfigPath, [school], _clock).SyncAsync(CancellationToken.None));

        Assert.That(states.Single(), Is.EqualTo(new ConnectorStatus("Aula", ConnectorState.Failed, "Posts failed. Events failed.")));
    }

    [Test]
    public async Task IsDueAtStartThenEveryThirtyMinutesAfterASyncStarted()
    {
        AppSync sync = new(ConfigPath, [new FakeConnector("Aula")], _clock);
        bool dueAtStart = sync.IsDue;
        _ = States(await sync.SyncAsync(CancellationToken.None)); // the sync starts in the morning

        _clock.Now = Morning.AddMinutes(29);
        bool dueAfter29Minutes = sync.IsDue;
        _clock.Now = Morning.AddMinutes(30);

        Assert.Multiple(() =>
        {
            Assert.That(dueAtStart, Is.True);
            Assert.That(dueAfter29Minutes, Is.False);
            Assert.That(sync.IsDue, Is.True);
            Assert.That(sync.NextSync, Is.EqualTo(Morning.AddMinutes(30)));
        });
    }

    [Test]
    public async Task RefusesASecondSyncWhileOneRuns()
    {
        FakeConnector school = new("Aula") { Gate = new TaskCompletionSource() };
        AppSync sync = new(ConfigPath, [school], _clock);

        Task<Result<ConnectorStatus[]>> first = sync.SyncAsync(CancellationToken.None);
        Result<ConnectorStatus[]> second = await sync.SyncAsync(CancellationToken.None);
        bool syncingMeanwhile = sync.IsSyncing;
        school.Gate.SetResult();
        _ = States(await first); // the first sync finishes normally

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(second), Is.EqualTo("family.sync_running"));
            Assert.That(syncingMeanwhile, Is.True);
            Assert.That(sync.IsSyncing, Is.False);
            Assert.That(school.SyncCalls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task SkipsAConnectorWhileItIsSignedInTo()
    {
        FakeConnector school = new("Aula");
        FakeConnector football = new("KampKlar");
        AppSync sync = new(ConfigPath, [school, football], _clock);

        Result<string> signedIn = await sync.SignInAsync("Aula", async cancellationToken =>
        {
            _ = States(await sync.SyncAsync(cancellationToken)); // a scheduled sync during the sign-in
            return "Signed in.";
        }, CancellationToken.None);
        _ = States(await sync.SyncAsync(CancellationToken.None)); // a sync after it

        Assert.Multiple(() =>
        {
            Assert.That(signedIn switch { string message => message, Error error => error.Message }, Is.EqualTo("Signed in."));
            Assert.That(school.SyncCalls, Is.EqualTo(1));
            Assert.That(football.SyncCalls, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task ReadKeepsTheLastSuccessfulSync()
    {
        AppSync sync = new(ConfigPath, [new FakeConnector("Aula")], _clock);
        _ = States(await sync.SyncAsync(CancellationToken.None)); // the sync succeeds in the morning

        ConnectorStatus[] states = States(await sync.ReadAsync(CancellationToken.None));

        Assert.That(states.Single(), Is.EqualTo(new ConnectorStatus("Aula", ConnectorState.Ready, "Aula status", Morning)));
    }

    [Test]
    public async Task ASyncLeavesAnAlertForEachConnectorThatNeedsASignInAndClosesItOnceSignedIn()
    {
        _ = States(await new AppSync(ConfigPath, [new FakeConnector("Aula"), new FakeConnector("KampKlar") { LoginNeeded = true }], _clock)
            .SyncAsync(CancellationToken.None)); // KampKlar needs a sign-in
        Block[] before = OpenBlocks();
        _ = States(await new AppSync(ConfigPath, [new FakeConnector("Aula"), new FakeConnector("KampKlar")], _clock)
            .SyncAsync(CancellationToken.None)); // now signed in

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.EqualTo(new[]
            {
                new Block(SignInAlerts.Workflow, "kampklar", BlockType.Alert, BlockState.Open, "KampKlar needs a sign-in", "Sign in on the family computer."),
            }));
            Assert.That(OpenBlocks(), Is.Empty);
        });
    }

    [Test]
    public async Task ASyncWritesTheAlertsInTheFamilysLanguage()
    {
        _ = HostConfig.SetLanguage(ConfigPath, "da") switch
        {
            string language => language,
            Error error => throw new AssertionException(error.Message),
        };

        _ = States(await new AppSync(ConfigPath, [new FakeConnector("KampKlar") { LoginNeeded = true }], _clock).SyncAsync(CancellationToken.None));

        Assert.That(OpenBlocks().Select(block => (block.Title, block.Text)),
            Is.EqualTo(new[] { ("KampKlar skal logges ind", "Log ind på familiens computer.") }));
    }

    private Block[] OpenBlocks()
    {
        using BlockStore store = BlockStore.Open(Path.Combine(_folder, "family.db")) switch
        {
            BlockStore opened => opened,
            Error error => throw new AssertionException(error.Message),
        };
        return store.OpenBlocks() switch
        {
            Block[] blocks => blocks,
            Error error => throw new AssertionException(error.Message),
        };
    }

    private static string ErrorCode(Result<ConnectorStatus[]> result) => result switch
    {
        ConnectorStatus[] => "no error",
        Error error => error.Code,
    };

    private static ConnectorStatus[] States(Result<ConnectorStatus[]> result) => result switch
    {
        ConnectorStatus[] states => states,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A connector that is read live, so it has no sync. Signing in fails the test.</summary>
    private class FakeLiveConnector(string name) : IConnector
    {
        public string Name { get; } = name;

        public bool LoginNeeded { get; init; }

        public Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Result<LoginStatus>>(new LoginStatus(LoginNeeded, $"{Name} status"));

        public Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken) =>
            throw new AssertionException("The app's sync never signs in.");
    }

    /// <summary>A connector that keeps a copy; the test sets how its sync goes, and it counts the syncs.</summary>
    private sealed class FakeConnector(string name) : FakeLiveConnector(name), ISyncingConnector
    {
        public bool SyncFails { get; set; }

        public IReadOnlyList<Error> SyncErrors { get; init; } = [];

        public int SyncCalls { get; private set; }

        /// <summary>When set, a sync waits for it, so a test can act while the sync runs.</summary>
        public TaskCompletionSource? Gate { get; init; }

        public async Task<Result<SyncReport>> SyncAsync(CancellationToken cancellationToken)
        {
            SyncCalls++;
            if (Gate is not null)
            {
                await Gate.Task;
            }

            return SyncFails
                ? new Error("test.sync_failed", $"{Name} is down.")
                : new SyncReport(["synced"], SyncErrors);
        }
    }
}
