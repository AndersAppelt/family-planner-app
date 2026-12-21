using Family.Core;

namespace Family.Runner.Tests;

[TestFixture]
public sealed class FamilySyncTests
{
    private static readonly SyncReport Synced = new(["synced"], []);

    [Test]
    public async Task SyncsWithoutLoginWhenLoggedIn()
    {
        FakeConnector school = new("School", Synced);

        bool synced = await FamilySync.SyncAllAsync([school], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(synced, Is.True);
            Assert.That(school.Calls, Is.EqualTo(new[] { "status", "sync" }));
        });
    }

    [Test]
    public async Task LogsInThenSyncsWhenTheLoginIsGone()
    {
        FakeConnector school = new("School", Synced) { LoginNeeded = true };

        bool synced = await FamilySync.SyncAllAsync([school], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(synced, Is.True);
            Assert.That(school.Calls, Is.EqualTo(new[] { "status", "login", "sync" }));
        });
    }

    [Test]
    public async Task SkipsTheSyncWhenLoginFailsButGoesOn()
    {
        FakeConnector school = new("School", Synced) { LoginNeeded = true, LoginFails = true };
        FakeConnector next = new("Next", Synced);

        bool synced = await FamilySync.SyncAllAsync([school, next], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(synced, Is.False);
            Assert.That(school.Calls, Is.EqualTo(new[] { "status", "login" }));
            Assert.That(next.Calls, Is.EqualTo(new[] { "status", "sync" }));
        });
    }

    [Test]
    public async Task SkipsTheConnectorWhenStatusFailsButGoesOn()
    {
        FakeConnector school = new("School", Synced) { StatusFails = true };
        FakeConnector next = new("Next", Synced);

        bool synced = await FamilySync.SyncAllAsync([school, next], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(synced, Is.False);
            Assert.That(school.Calls, Is.EqualTo(new[] { "status" }));
            Assert.That(next.Calls, Is.EqualTo(new[] { "status", "sync" }));
        });
    }

    [Test]
    public async Task FailsWhenPartOfASyncFailsButGoesOn()
    {
        FakeConnector partly = new("Partly", new SyncReport(["Child one: 3 activities"], [new Error("test.failed", "Child two: no page")]));
        FakeConnector next = new("Next", Synced);

        bool synced = await FamilySync.SyncAllAsync([partly, next], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(synced, Is.False);
            Assert.That(partly.Calls, Is.EqualTo(new[] { "status", "sync" }));
            Assert.That(next.Calls, Is.EqualTo(new[] { "status", "sync" }));
        });
    }

    [Test]
    public async Task DoesNotSyncAConnectorThatIsReadLive()
    {
        FakeLiveConnector live = new("Live");

        bool synced = await FamilySync.SyncAllAsync([live], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(synced, Is.True);
            Assert.That(live.Calls, Is.EqualTo(new[] { "status" }));
        });
    }

    [Test]
    public async Task PublishesFromACheckout()
    {
        bool published = false;

        Result<string> result = await FamilySync.PublishStepAsync("/checkout", () =>
        {
            published = true;
            return Task.FromResult<Result<string>>("Published.");
        });

        Assert.Multiple(() =>
        {
            Assert.That(published, Is.True);
            Assert.That(result, Is.EqualTo((Result<string>)"Published."));
        });
    }

    [Test]
    public async Task SkipsPublishingWithoutACheckout()
    {
        bool published = false;

        Result<string> result = await FamilySync.PublishStepAsync(new Error("family.checkout_not_found", "No checkout."), () =>
        {
            published = true;
            return Task.FromResult<Result<string>>("Published.");
        });

        Assert.Multiple(() =>
        {
            Assert.That(published, Is.False);
            Assert.That(result, Is.EqualTo((Result<string>)"Not run from a source checkout, so there is nothing to publish."));
        });
    }

    /// <summary>A connector that is read live, so it has no sync; it records its calls.</summary>
    private record FakeLiveConnector(string Name) : IConnector
    {
        public List<string> Calls { get; } = [];

        public bool LoginNeeded { get; init; }

        public bool StatusFails { get; init; }

        public bool LoginFails { get; init; }

        public Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken) =>
            Recorded("status", StatusFails ? new Error("test.status_failed", "No network.") : (Result<LoginStatus>)new LoginStatus(LoginNeeded, "status"));

        public Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken) =>
            Recorded("login", LoginFails ? new Error("test.login_failed", "Closed the browser.") : (Result<string>)"logged in");

        protected Task<Result<T>> Recorded<T>(string call, Result<T> result) where T : notnull
        {
            Calls.Add(call);
            return Task.FromResult(result);
        }
    }

    /// <summary>A connector that syncs with the given report and records its calls.</summary>
    private sealed record FakeConnector(string Name, SyncReport Sync) : FakeLiveConnector(Name), ISyncingConnector
    {
        public Task<Result<SyncReport>> SyncAsync(CancellationToken cancellationToken) => Recorded<SyncReport>("sync", Sync);
    }
}
