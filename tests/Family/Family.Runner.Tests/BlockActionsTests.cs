using Family.Core;
using Family.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;

namespace Family.Runner.Tests;

// Approving runs the proposal's tool on the family host's own MCP server, here family_remember, which writes to the test folder.
[TestFixture]
public sealed class BlockActionsTests
{
    private const string Token = "the-token";

    private static readonly BlockAction Remember = new("Remember it", "family_remember", "{\"note\":\"Training moved to Thursdays.\"}");

    private string _folder = null!;

    private string DatabasePath => Path.Combine(_folder, "family.db");

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("block-actions-tests").FullName;

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools(); // pooled connections keep family.db open
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task Approving_RunsTheToolOnce_AndLeavesAReceipt()
    {
        await using WebApplication app = await StartAsync();
        Block proposal = Propose(Remember);

        Result<string> first = await BlockActions.ApproveAsync(DatabasePath, Endpoint(app), Token, proposal, Remember, TimeProvider.System, CancellationToken.None);
        Result<string> second = await BlockActions.ApproveAsync(DatabasePath, Endpoint(app), Token, proposal, Remember, TimeProvider.System, CancellationToken.None);

        Block[] open = OpenBlocks();
        Assert.Multiple(() =>
        {
            Assert.That(Text(first), Does.Contain("Training moved to Thursdays."));
            Assert.That(Code(second), Is.EqualTo("blocks.changed"));
            Assert.That(open.Select(block => (block.Workflow, block.Key, block.Type, block.Title, block.At)), Is.EqualTo(new[]
            {
                (BlockActions.ReceiptsWorkflow, "test:note", BlockType.Receipt, "Remember it: A note to keep", proposal.At),
            }));
        });
    }

    [Test]
    public async Task AToolTheServerDoesNotOffer_FailsAndOpensTheCardAgain()
    {
        await using WebApplication app = await StartAsync();
        BlockAction missing = new("Do it", "no_such_tool", "{}");
        Block proposal = Propose(missing);

        Result<string> ran = await BlockActions.ApproveAsync(DatabasePath, Endpoint(app), Token, proposal, missing, TimeProvider.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Code(ran), Is.EqualTo("blocks.unknown_tool"));
            Assert.That(OpenBlocks().Select(block => block.Key), Is.EqualTo(new[] { "note" }));
        });
    }

    [Test]
    public async Task AToolThatReportsAnError_Fails()
    {
        await using WebApplication app = await StartAsync();

        Result<string> ran = await BlockActions.RunAsync(Endpoint(app), Token, new BlockAction("Forget", "family_forget", "{\"number\":7}"), CancellationToken.None);

        Assert.That(Code(ran), Is.EqualTo("blocks.action_failed"));
    }

    [TestCase("[1, 2]")]
    [TestCase("not json")]
    public async Task ArgumentsThatAreNotAJsonObject_AreRefusedBeforeConnecting(string arguments)
    {
        Result<string> ran = await BlockActions.RunAsync(new Uri("http://127.0.0.1:1/mcp"), Token, new BlockAction("Do it", "family_remember", arguments),
            CancellationToken.None);

        Assert.That(Code(ran), Is.EqualTo("blocks.invalid_arguments"));
    }

    private Block Propose(BlockAction action)
    {
        Block proposal = new("test", "note", BlockType.Proposal, BlockState.Open, "A note to keep", "Proposed by a test.",
            new DateTimeOffset(2026, 12, 18, 16, 0, 0, TimeSpan.Zero), [action]);
        _ = Value(BlockStore.Save(DatabasePath, "test", [proposal], TimeProvider.System)); // none closed
        return proposal;
    }

    // Without the sign-in alerts the host's own sync leaves at start, as nobody is signed in here.
    private Block[] OpenBlocks()
    {
        using BlockStore store = Value(BlockStore.Open(DatabasePath));
        return [.. Value(store.OpenBlocks()).Where(block => block.Workflow != SignInAlerts.Workflow)];
    }

    // Port 0: the system picks a free one.
    private async Task<WebApplication> StartAsync()
    {
        WebApplication app = FamilyMcpHttp.Build(_folder, Token, "http://127.0.0.1:0");
        await app.StartAsync();
        return app;
    }

    private static Uri Endpoint(WebApplication app) => new(new Uri(app.Urls.Single()), "/mcp");

    private static string Text(Result<string> result) => result switch
    {
        string text => text,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string Code(Result<string> result) => result switch
    {
        string text => $"no error: {text}",
        Error error => error.Code,
    };

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };
}
