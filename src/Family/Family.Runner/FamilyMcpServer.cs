using Aula.Tools;
using Family.Core;
using Family.Host;
using Family.Workflows;
using KampKlar.Client;
using KampKlar.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Outlook.Client;
using Outlook.Tools;

namespace Family.Runner;

/// <summary>
/// The family MCP server: gives an AI app the family's data as tools and prompts over stdio. The AI app talks to it on
/// stdin and stdout, so nothing else may write to stdout; logs go to stderr. It reads the family.db that sync fills in
/// the data folder, and never contacts Aula. KampKlar's sign-up tools reply on mit.dbu.dk with the saved KampKlar
/// login; Outlook calendars are read live through Microsoft Graph with the saved Outlook sign-in.
/// </summary>
internal static class FamilyMcpServer
{
    // An invalid config.json stops it from starting, so a typo shows; later changes are read on every request.
    internal static async Task<int> RunAsync(string dataFolder) => EnabledConnectors(dataFolder) switch
    {
        Error error => Refuse(error),
        HashSet<string> => await ServeAsync(dataFolder),
    };

    // Refuses to start, so the AI app shows the server as failed with this in its log, instead of hiding a typo.
    internal static int Refuse(Error error)
    {
        Console.Error.WriteLine($"{error.Code}: {error.Message}");
        return 1;
    }

    private static async Task<int> ServeAsync(string dataFolder)
    {
        // No args to the builder: ours are not configuration keys.
        HostApplicationBuilder builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(); // Host alone would mean Family.Host
        _ = builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace); // returns the builder
        _ = builder.Services.AddMcpServer().WithStdioServerTransport().WithFamilyTools(dataFolder); // returns the builder
        await builder.Build().RunAsync();
        return 0;
    }

    /// <summary>The names of the connectors config.json leaves on, the same ones sync uses.</summary>
    internal static Result<HashSet<string>> EnabledConnectors(string dataFolder) =>
        HostConfig.EnabledConnectors(Path.Combine(dataFolder, HostConfig.FileName), FamilyConnectors.All(dataFolder)) switch
        {
            Error error => error,
            IConnector[] connectors => connectors.Select(connector => connector.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
        };

    /// <summary>
    /// Registers every connector's tools and prompts, and offers those of a connector only while config.json leaves it
    /// on, read on every request: a connector switched off in the admin system disappears without a restart. The week
    /// overview stays on whatever is turned off: its text says to leave out a source whose tools aren't there.
    /// </summary>
    internal static IMcpServerBuilder WithFamilyTools(this IMcpServerBuilder builder, string dataFolder)
    {
        string databasePath = Path.Combine(dataFolder, "family.db");
        _ = builder.WithTools(new FamilyNotes(Path.Combine(dataFolder, FamilyNotes.FileName))); // returns the builder
        _ = builder.Services.Configure<McpServerOptions>(options => options.ServerInstructions = FamilyNotes.Instructions); // returns the services
        return builder
            .WithTools(new AulaTools(databasePath))
            .WithTools(new KampKlarTools(databasePath))
            .WithTools(new KampKlarSignUpTools(databasePath, new SessionStore(Path.Combine(dataFolder, ".kampklar-session.json"))))
            .WithOutlookTools(dataFolder)
            .WithPrompts([typeof(FamilyWorkflows), typeof(AulaWorkflows), typeof(KampKlarWorkflows)])
            .WithRequestFilters(filters => LeaveOutConnectorsThatAreOff(filters, dataFolder));
    }

    /// <summary>
    /// Whether a tool or prompt is offered now: one named after a connector (<c>aula_</c>, <c>kampklar_</c>,
    /// <c>outlook_</c>) only while that connector is on, any other always. An invalid config.json turns them all off.
    /// </summary>
    internal static bool Offered(string name, IEnumerable<string> connectors, Result<HashSet<string>> enabled) =>
        connectors.FirstOrDefault(connector => name.StartsWith($"{connector.ToLowerInvariant()}_", StringComparison.Ordinal)) switch
        {
            null => true,
            string connector => enabled switch
            {
                Error => false,
                HashSet<string> names => names.Contains(connector),
            },
        };

    private static void LeaveOutConnectorsThatAreOff(IMcpRequestFilterBuilder filters, string dataFolder)
    {
        string[] connectors = [.. FamilyConnectors.All(dataFolder).Select(connector => connector.Name)];
        bool IsOffered(string name, Result<HashSet<string>> enabled) => Offered(name, connectors, enabled);
        _ = filters // returns the filters
            .AddListToolsFilter(next => async (request, cancellationToken) =>
            {
                ListToolsResult result = await next(request, cancellationToken);
                Result<HashSet<string>> enabled = EnabledConnectors(dataFolder);
                result.Tools = [.. result.Tools.Where(tool => IsOffered(tool.Name, enabled))];
                return result;
            })
            .AddCallToolFilter(next => (request, cancellationToken) =>
                request.Params is { Name: string name } && !IsOffered(name, EnabledConnectors(dataFolder))
                    ? ValueTask.FromResult(new CallToolResult
                    {
                        IsError = true,
                        Content = [new TextContentBlock { Text = $"{name} is not offered: its app is turned off in FamilyPlanner." }],
                    })
                    : next(request, cancellationToken))
            .AddListPromptsFilter(next => async (request, cancellationToken) =>
            {
                ListPromptsResult result = await next(request, cancellationToken);
                Result<HashSet<string>> enabled = EnabledConnectors(dataFolder);
                result.Prompts = [.. result.Prompts.Where(prompt => IsOffered(prompt.Name, enabled))];
                return result;
            })
            // A prompt has no error result: the SDK turns this exception into the error answer the AI app sees.
            .AddGetPromptFilter(next => (request, cancellationToken) =>
                request.Params is { Name: string name } && !IsOffered(name, EnabledConnectors(dataFolder))
                    ? throw new McpException($"{name} is not offered: its app is turned off in FamilyPlanner.")
                    : next(request, cancellationToken));
    }

    // Without an Outlook sign-in the server still starts; the Outlook tools then say how to sign in.
    private static IMcpServerBuilder WithOutlookTools(this IMcpServerBuilder builder, string dataFolder)
    {
        OutlookDataFolder outlookFolder = new(dataFolder);
        Result<OutlookSignIn> outlookSignIn = outlookFolder.ReadClientId() switch
        {
            Error error => error,
            string clientId => new OutlookSignIn(clientId, outlookFolder),
        };
        Result<OutlookClient> outlook = outlookSignIn switch
        {
            Error error => error,
            OutlookSignIn signIn => new OutlookClient(signIn, TimeZoneInfo.Local),
        };
        return builder.WithTools(new OutlookTools(outlook, cancellationToken => SignInToOutlookAsync(outlookSignIn, cancellationToken), TimeZoneInfo.Local));
    }

    private static Task<Result<string>> SignInToOutlookAsync(Result<OutlookSignIn> outlookSignIn, CancellationToken cancellationToken) =>
        outlookSignIn switch
        {
            Error error => Task.FromResult<Result<string>>(error),
            OutlookSignIn signIn => signIn.SignInAsync(cancellationToken),
        };
}
