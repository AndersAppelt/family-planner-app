using Family.Core;
using ModelContextProtocol.Protocol;

namespace Family.Host.Tests;

[TestFixture]
public sealed class AssistantToolsTests
{
    private static readonly ToolAccess Everything = new(Read: true, Change: true);

    private static readonly ToolAccess ReadOnly = new(Read: true, Change: false);

    [TestCase("outlook_sign_in", false)]
    [TestCase("kampklar_log_in", false)]
    [TestCase("aula_list_threads", true)]
    [TestCase("kampklar_sign_up", true)]
    public void Offered_LeavesOutTheSignInTools(string name, bool offered) =>
        Assert.That(AssistantTools.Offered(new Tool { Name = name }, Everything), Is.EqualTo(offered));

    // A child's device may read: it gets the read-only tools, and nothing that changes, or isn't marked.
    [TestCase(true, true)]
    [TestCase(false, false)]
    [TestCase(null, false)]
    public void Offered_ReadOnlyAccess_GetsOnlyTheReadOnlyTools(bool? readOnly, bool offered) =>
        Assert.That(AssistantTools.Offered(new Tool { Name = "tool", Annotations = new ToolAnnotations { ReadOnlyHint = readOnly } }, ReadOnly),
            Is.EqualTo(offered));

    [Test]
    public void Offered_NoAccess_GetsNothing() =>
        Assert.That(AssistantTools.Offered(new Tool { Name = "tool", Annotations = new ToolAnnotations { ReadOnlyHint = true } }, new ToolAccess(Read: false, Change: false)),
            Is.False);

    // The family server's own annotations, from its [McpServerTool] attributes.
    [TestCase(true, null, false, false, TestName = "Read-only, as every list and read tool")]
    [TestCase(false, false, false, false, TestName = "Not destructive and closed world, as outlook_add_event and family_remember")]
    [TestCase(false, true, false, true, TestName = "Destructive, as outlook_remove_event and family_forget")]
    [TestCase(false, true, true, true, TestName = "Destructive and open world, as kampklar_sign_up")]
    [TestCase(false, false, true, true, TestName = "Open world only")]
    [TestCase(null, null, null, true, TestName = "Unmarked hints are MCP's defaults, so it asks")]
    public void NeedsApproval_FollowsTheAnnotations(bool? readOnly, bool? destructive, bool? openWorld, bool needsApproval) =>
        Assert.That(AssistantTools.NeedsApproval(new Tool
        {
            Name = "tool",
            Annotations = new ToolAnnotations { ReadOnlyHint = readOnly, DestructiveHint = destructive, OpenWorldHint = openWorld },
        }), Is.EqualTo(needsApproval));

    [Test]
    public void NeedsApproval_NoAnnotations_Asks() =>
        Assert.That(AssistantTools.NeedsApproval(new Tool { Name = "tool" }), Is.True);

    [Test]
    public async Task Connect_NothingListening_IsAnError()
    {
        // Port 1 on this machine: nothing listens there.
        Result<AssistantTools> result = await AssistantTools.ConnectAsync(new Uri("http://127.0.0.1:1/mcp"), "token", Everything, CancellationToken.None);

        Assert.That(await CodeAsync(result), Is.EqualTo("assistant.server_failed"));
    }

    private static async Task<string> CodeAsync(Result<AssistantTools> result) => result switch
    {
        AssistantTools tools => await StoppedAsync(tools),
        Error error => error.Code,
    };

    private static async Task<string> StoppedAsync(AssistantTools tools)
    {
        await tools.DisposeAsync();
        return "connected";
    }
}
