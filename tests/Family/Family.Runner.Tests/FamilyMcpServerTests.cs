using System.Reflection;
using Aula.Tools;
using Family.Core;
using Family.Host;
using Family.Workflows;
using KampKlar.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Outlook.Tools;

namespace Family.Runner.Tests;

[TestFixture]
public sealed class FamilyMcpServerTests
{
    private static readonly Dictionary<string, Type[]> ToolsOf = new()
    {
        ["Aula"] = [typeof(AulaTools)],
        ["KampKlar"] = [typeof(KampKlarTools), typeof(KampKlarSignUpTools)],
        ["Outlook"] = [typeof(OutlookTools)],
    };

    private static readonly Dictionary<string, Type[]> PromptsOf = new()
    {
        ["Aula"] = [typeof(AulaWorkflows)],
        ["KampKlar"] = [typeof(KampKlarWorkflows)],
        ["Outlook"] = [],
    };

    private string _folder = null!;

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("family-mcp-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    // Registered once whatever is switched on; which are offered is decided per request (Offered).
    [Test]
    public void RegistersEveryToolAndPrompt()
    {
        using ServiceProvider services = Server();

        Assert.Multiple(() =>
        {
            Assert.That(Tools(services), Is.EquivalentTo(Declared<McpServerToolAttribute>(ToolsOf.Values.SelectMany(types => types).Append(typeof(FamilyNotes)))).And.Not.Empty);
            Assert.That(Prompts(services), Is.EquivalentTo(Declared<McpServerPromptAttribute>(
                PromptsOf.Values.SelectMany(types => types).Append(typeof(FamilyWorkflows)))).And.Not.Empty);
        });
    }

    // Every tool and prompt of a connector carries its name, so switching it off hides exactly those.
    [TestCase("Aula")]
    [TestCase("KampKlar")]
    [TestCase("Outlook")]
    public void Offered_ConnectorOff_LeavesOutItsToolsAndPromptsButKeepsTheOthers(string off)
    {
        HashSet<string> on = [.. ToolsOf.Keys.Where(name => name != off)];
        string[] all = [.. Declared<McpServerToolAttribute>(ToolsOf.Values.SelectMany(types => types).Append(typeof(FamilyNotes))),
            .. Declared<McpServerPromptAttribute>(PromptsOf.Values.SelectMany(types => types).Append(typeof(FamilyWorkflows)))];
        string[] ofOff = [.. Declared<McpServerToolAttribute>(ToolsOf[off]), .. Declared<McpServerPromptAttribute>(PromptsOf[off])];

        string[] offered = [.. all.Where(name => FamilyMcpServer.Offered(name, ToolsOf.Keys, on))];

        Assert.Multiple(() =>
        {
            Assert.That(offered, Is.EquivalentTo(all.Except(ofOff)));
            Assert.That(offered, Does.Contain("week_overview").And.Contain("family_list_notes"));
        });
    }

    // A broken config.json while the server runs hides every connector, the way it stops the server from starting.
    [Test]
    public void Offered_InvalidConfig_OffersOnlyTheFamilyOnes()
    {
        Result<HashSet<string>> invalid = new Error("family.invalid_config", "broken");

        Assert.Multiple(() =>
        {
            Assert.That(FamilyMcpServer.Offered("aula_list_posts", ToolsOf.Keys, invalid), Is.False);
            Assert.That(FamilyMcpServer.Offered("family_list_notes", ToolsOf.Keys, invalid), Is.True);
        });
    }

    // Questions asked outside a workflow should use the family's notes too.
    [Test]
    public void Instructions_PointAtTheFamilyNotes()
    {
        using ServiceProvider services = Server();

        Assert.That(services.GetRequiredService<IOptions<McpServerOptions>>().Value.ServerInstructions,
            Does.Contain("family_list_notes").And.Contain("family_remember"));
    }

    [Test]
    public void EnabledConnectors_ReadsTheSameConfigAsSync()
    {
        File.WriteAllText(Path.Combine(_folder, HostConfig.FileName), """{ "connectors": { "outlook": false } }""");

        Assert.That(Names(FamilyMcpServer.EnabledConnectors(_folder)), Is.EquivalentTo(new[] { "Aula", "KampKlar" }));
    }

    [Test]
    public async Task Run_InvalidConfig_RefusesToStart()
    {
        File.WriteAllText(Path.Combine(_folder, HostConfig.FileName), """{ "connectors": { "outlok": false } }""");

        Assert.That(await FamilyMcpServer.RunAsync(_folder), Is.EqualTo(1));
    }

    // Without an Outlook app or any data the server still sets up; the tools say what is missing when called.
    private ServiceProvider Server()
    {
        ServiceCollection services = new();
        _ = services.AddMcpServer().WithFamilyTools(_folder);
        return services.BuildServiceProvider();
    }

    private static IEnumerable<string> Tools(ServiceProvider services) => services.GetServices<McpServerTool>().Select(tool => tool.ProtocolTool.Name);

    private static IEnumerable<string> Prompts(ServiceProvider services) => services.GetServices<McpServerPrompt>().Select(prompt => prompt.ProtocolPrompt.Name);

    private static string[] Names(Result<HashSet<string>> result) => result switch
    {
        HashSet<string> names => [.. names],
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string[] Declared<TAttribute>(IEnumerable<Type> types) where TAttribute : Attribute =>
    [
        .. types.SelectMany(type => type.GetMethods())
            .Select(method => method.GetCustomAttribute<TAttribute>() switch
            {
                McpServerToolAttribute tool => tool.Name,
                McpServerPromptAttribute prompt => prompt.Name,
                _ => null,
            })
            .OfType<string>(),
    ];
}
