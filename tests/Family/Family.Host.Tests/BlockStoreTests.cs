using Family.Core;
using Microsoft.Data.Sqlite;

namespace Family.Host.Tests;

[TestFixture]
public sealed class BlockStoreTests
{
    private string _folder = null!;

    private string DatabasePath => Path.Combine(_folder, "family.db");

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("block-store-tests").FullName;

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools(); // pooled connections keep the file open
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public void ReplacingUpdatesByKeyAndClosesWhatNoLongerHolds()
    {
        using BlockStore store = Open();
        _ = Value(store.Replace("sign-in", [Alert("aula", "Aula needs a sign-in"), Alert("kampklar", "KampKlar needs a sign-in")])); // none closed

        int closed = Value(store.Replace("sign-in", [Alert("aula", "Aula still needs a sign-in")]));

        Assert.Multiple(() =>
        {
            Assert.That(closed, Is.EqualTo(1));
            Assert.That(Value(store.OpenBlocks()), Is.EqualTo(new[] { Alert("aula", "Aula still needs a sign-in") }));
        });
    }

    [Test]
    public void AClosedBlockOpensAgainWithTheSameKey()
    {
        using BlockStore store = Open();
        _ = Value(store.Replace("sign-in", [Alert("aula", "Aula needs a sign-in")])); // opens it
        _ = Value(store.Replace("sign-in", [])); // closes it

        _ = Value(store.Replace("sign-in", [Alert("aula", "Aula needs a sign-in")])); // none closed

        Assert.That(Value(store.OpenBlocks()), Is.EqualTo(new[] { Alert("aula", "Aula needs a sign-in") }));
    }

    [Test]
    public void ADismissedBlockIsNeitherReopenedNorClosed()
    {
        using BlockStore store = Open();
        _ = Value(store.Replace("sign-in", [Alert("aula", "Aula needs a sign-in")])); // opens it

        bool dismissed = Value(store.Dismiss("sign-in", "aula"));
        _ = Value(store.Replace("sign-in", [Alert("aula", "Aula needs a sign-in")])); // leaves it dismissed
        int closed = Value(store.Replace("sign-in", []));

        Assert.Multiple(() =>
        {
            Assert.That(dismissed, Is.True);
            Assert.That(closed, Is.Zero);
            Assert.That(Value(store.OpenBlocks()), Is.Empty);
            Assert.That(Value(store.Dismiss("sign-in", "aula")), Is.False);
        });
    }

    [Test]
    public void ActionsAreKeptWithTheBlock()
    {
        using BlockStore store = Open();
        BlockAction[] actions = [new("Sign up", "kampklar_sign_up", "{\"activityId\":42}")];
        _ = Value(store.Replace("sign-in", [Alert("aula", "With actions") with { Type = BlockType.Proposal, Actions = actions }])); // none closed

        Block block = Value(store.OpenBlocks()).Single();

        Assert.Multiple(() =>
        {
            Assert.That(block.Type, Is.EqualTo(BlockType.Proposal));
            Assert.That(block.Actions, Is.EqualTo(actions));
        });
    }

    [Test]
    public void ABlockTableFromVersionOneGetsActions()
    {
        using (SqliteConnection connection = new($"Data Source={DatabasePath}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE block_schema (version INTEGER NOT NULL);
                CREATE TABLE blocks (workflow TEXT NOT NULL, key TEXT NOT NULL, type TEXT NOT NULL, state TEXT NOT NULL,
                    title TEXT NOT NULL, text TEXT NOT NULL, at TEXT, updated_at TEXT NOT NULL, PRIMARY KEY (workflow, key));
                INSERT INTO block_schema (version) VALUES (1);
                INSERT INTO blocks VALUES ('sign-in', 'aula', 'alert', 'open', 'Aula needs a sign-in', 'Sign in.', NULL, '2026-12-16T08:00:00.0000000+00:00');
                """;
            _ = command.ExecuteNonQuery(); // the rows written
        }

        using BlockStore store = Open();

        Assert.That(Value(store.OpenBlocks()).Single().Actions, Is.Null);
    }

    [Test]
    public void ClaimingMarksTheBlockDoneOnce_AndReplacingLeavesItDone()
    {
        using BlockStore store = Open();
        BlockAction signUp = new("Sign up", "kampklar_sign_up", "{\"activityId\":42}");
        Block proposal = Alert("aula", "Proposal") with { Type = BlockType.Proposal, Actions = [signUp] };
        _ = Value(store.Replace("sign-in", [proposal])); // opens it

        bool first = Value(store.Claim("sign-in", "aula", signUp));
        bool second = Value(store.Claim("sign-in", "aula", signUp));
        _ = Value(store.Replace("sign-in", [proposal])); // leaves it done

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.True);
            Assert.That(second, Is.False);
            Assert.That(Value(store.OpenBlocks()), Is.Empty);
            Assert.That(Value(store.DoneKeys("sign-in")), Is.EqualTo(new[] { "aula" }));
            Assert.That(Value(store.DoneKeys("another-workflow")), Is.Empty);
        });
    }

    [Test]
    public void AnActionTheBlockNoLongerOffersCannotBeClaimed()
    {
        using BlockStore store = Open();
        _ = Value(store.Replace("sign-in", [Alert("aula", "Proposal") with
        {
            Type = BlockType.Proposal,
            Actions = [new BlockAction("Sign off", "kampklar_sign_off", "{\"activityId\":42}")],
        }])); // opens it

        Assert.That(Value(store.Claim("sign-in", "aula", new BlockAction("Sign up", "kampklar_sign_up", "{\"activityId\":42}"))), Is.False);
    }

    [Test]
    public void AReopenedBlockIsOpenAgain()
    {
        using BlockStore store = Open();
        BlockAction signUp = new("Sign up", "kampklar_sign_up", "{\"activityId\":42}");
        _ = Value(store.Replace("sign-in", [Alert("aula", "Proposal") with { Type = BlockType.Proposal, Actions = [signUp] }])); // opens it
        _ = Value(store.Claim("sign-in", "aula", signUp)); // marks it done

        bool reopened = Value(store.Reopen("sign-in", "aula"));

        Assert.Multiple(() =>
        {
            Assert.That(reopened, Is.True);
            Assert.That(Value(store.OpenBlocks()).Select(block => block.Key), Is.EqualTo(new[] { "aula" }));
        });
    }

    [Test]
    public void AddingClosesNothing()
    {
        using BlockStore store = Open();
        _ = Value(store.Replace("sign-in", [Alert("aula", "Aula needs a sign-in")])); // opens it

        _ = Value(store.Add(Alert("kampklar", "KampKlar needs a sign-in"))); // adds it

        Assert.That(Value(store.OpenBlocks()).Select(block => block.Key), Is.EquivalentTo(new[] { "aula", "kampklar" }));
    }

    [Test]
    public void ReplacingLeavesOtherWorkflowsAlone()
    {
        using BlockStore store = Open();
        _ = Value(store.Replace("other", [Alert("aula", "From another workflow") with { Workflow = "other" }])); // opens it

        _ = Value(store.Replace("sign-in", [])); // none closed

        Assert.That(Value(store.OpenBlocks()).Select(block => block.Workflow), Is.EqualTo(new[] { "other" }));
    }

    [Test]
    public void OpenBlocksAreSoonestFirstAndThoseWithoutATimeLast()
    {
        using BlockStore store = Open();
        DateTimeOffset morning = new(2026, 12, 16, 8, 0, 0, TimeSpan.Zero);
        _ = Value(store.Replace("sign-in", [
            Alert("none", "No time"),
            Alert("later", "Later") with { At = morning.AddHours(2) },
            Alert("soon", "Soon") with { At = morning },
        ])); // none closed

        Assert.That(Value(store.OpenBlocks()).Select(block => block.Key), Is.EqualTo(new[] { "soon", "later", "none" }));
    }

    [Test]
    public void ReceiptsAreLatestDoneFirstAndLeaveAfterSevenDays()
    {
        DateTimeOffset now = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);
        AddReceipt("too-old", now.AddDays(-7).AddMinutes(-1), at: now.AddDays(1));
        AddReceipt("first", now.AddDays(-6), at: now.AddDays(1));
        AddReceipt("latest", now.AddDays(-1), at: now.AddDays(9));
        using BlockStore store = Open(now);
        _ = Value(store.Replace("sign-in", [Alert("soon", "Soon") with { At = now.AddDays(20) }])); // none closed

        Assert.That(Value(store.OpenBlocks()).Select(block => block.Key), Is.EqualTo(new[] { "soon", "latest", "first" }));
    }

    [Test]
    public void ANewerSchemaIsRefused()
    {
        using (BlockStore store = Open())
        {
            // opening created the schema
        }

        using (SqliteConnection connection = new($"Data Source={DatabasePath}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO block_schema (version) VALUES (99)";
            _ = command.ExecuteNonQuery(); // one row
        }

        string code = BlockStore.Open(DatabasePath) switch
        {
            BlockStore store => Disposed(store),
            Error error => error.Code,
        };

        Assert.That(code, Is.EqualTo("blocks.newer_schema"));
    }

    private static string Disposed(BlockStore store)
    {
        store.Dispose();
        return "opened";
    }

    private static Block Alert(string key, string title) =>
        new("sign-in", key, BlockType.Alert, BlockState.Open, title, "Sign in on the family computer.");

    private void AddReceipt(string key, DateTimeOffset doneAt, DateTimeOffset at)
    {
        using BlockStore store = Open(doneAt);
        _ = Value(store.Add(new Block("receipts", key, BlockType.Receipt, BlockState.Open, key, "Added.", at))); // adds it
    }

    private BlockStore Open(DateTimeOffset? now = null) => BlockStore.Open(DatabasePath, now is DateTimeOffset time ? new FixedTime(time) : null) switch
    {
        BlockStore store => store,
        Error error => throw new AssertionException(error.Message),
    };

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException(error.Message),
    };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
