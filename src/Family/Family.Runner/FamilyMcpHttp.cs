using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Family.Core;
using Family.Host;
using ModelContextProtocol.Protocol;

namespace Family.Runner;

/// <summary>
/// The family host over HTTP, on this Mac, or on the home network when <c>host.network</c> in config.json says so: the
/// family MCP server at <c>/mcp</c>, for AI apps that connect to a running server instead of starting one, and the
/// family app's screens as a web UI at <c>/</c>. Who may do what is decided by roles and permissions
/// (<see cref="FamilyAuthentication"/>, <see cref="FamilyPermissions"/>): every MCP request must carry the token from
/// config.json, because the tools can sign children up and change calendars; the web UI needs nothing on this Mac,
/// while another device must be paired first (<see cref="DevicePairing"/>) and send its cookie, except for the pairing
/// page and the static files. A request from a web page on another site is refused, and on this Mac so is one for
/// another host name, so a page open in a browser can't reach either through DNS rebinding. The sign-in tools are left
/// out of MCP: they would open a browser on this Mac, not where the AI app runs.
/// </summary>
internal static class FamilyMcpHttp
{
    internal static readonly string Address = $"http://127.0.0.1:{AppInstance.Current.Port}";

    // On the home network: every address of this Mac, IPv4 and IPv6, on the same port.
    internal static readonly string NetworkAddress = $"http://*:{AppInstance.Current.Port}";

    internal const string McpPath = "/mcp";

    /// <summary>
    /// This host's MCP server as its own chat reaches it: on the Mac itself, which the host listens on with the home
    /// network on or off.
    /// </summary>
    internal static readonly string OwnMcpEndpoint = Address + McpPath;

    /// <summary>Where the companion is served, for paired tablets and phones.</summary>
    internal const string CompanionPath = "/app";

    internal const string DeviceCookie = "family-device";

    // HTTP only, so scripts can't read it; strict, so no other site sends it; 400 days, the most browsers keep a cookie.
    // Not Secure: the home network is plain HTTP (docs/features/family-host-service.md).
    internal static readonly CookieOptions DeviceCookieOptions = new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        MaxAge = TimeSpan.FromDays(400),
        IsEssential = true,
    };

    internal static Task<int> RunAsync(string dataFolder) => RunAsync(dataFolder, started: _ => { });

    internal static Task<int> RunAsync(string dataFolder, Action<WebApplication> started) =>
        RunAsync(dataFolder, network => network ? NetworkAddress : Address, started);

    /// <summary>
    /// Runs the host until it is stopped. The home network switch asks for a restart: the server stops and starts again
    /// in this process, reading config.json anew, so it listens where the switch now says. Tests pass the addresses to
    /// listen on and see each server as it starts.
    /// </summary>
    internal static async Task<int> RunAsync(string dataFolder, Func<bool, string> addressFor, Action<WebApplication> started)
    {
        while (true)
        {
            if (await RunOnceAsync(dataFolder, addressFor, started) is int exitCode)
            {
                return exitCode;
            }
        }
    }

    // The exit code, or null when a restart was asked for.
    private static async Task<int?> RunOnceAsync(string dataFolder, Func<bool, string> addressFor, Action<WebApplication> started)
    {
        string configPath = Path.Combine(dataFolder, HostConfig.FileName);
        return (FamilyMcpServer.EnabledConnectors(dataFolder), HostConfig.McpToken(configPath), HostConfig.Network(configPath)) switch
        {
            (Error error, _, _) => FamilyMcpServer.Refuse(error),
            (_, Error error, _) => FamilyMcpServer.Refuse(error),
            (_, _, Error error) => FamilyMcpServer.Refuse(error),
            (HashSet<string>, string token, bool network) =>
                await ServeAsync(Build(dataFolder, token, addressFor(network)), token, network, started),
        };
    }

    private static async Task<int?> ServeAsync(WebApplication app, string token, bool network, Action<WebApplication> started)
    {
        await using (app)
        {
            string where = network ? "on this Mac and the home network" : "on this Mac";
            Console.Error.WriteLine($"Family host at {Address}/ (the web UI) and {Address}{McpPath} (the MCP server), {where}. "
                + $"Send the MCP server the header: Authorization: Bearer {token}");
            // Taken first: RunAsync disposes the services when it ends.
            HostRestart restart = app.Services.GetRequiredService<HostRestart>();
            try
            {
                await app.StartAsync();
                started(app);
                await app.WaitForShutdownAsync();
                return restart.Requested ? null : 0;
            }
            // Kestrel throws this when the port is taken, for example by a server that is already running.
            catch (IOException exception)
            {
                return FamilyMcpServer.Refuse(new Error("family.mcp_http_failed", $"Could not listen on port {AppInstance.Current.Port}: {exception.Message}"));
            }
        }
    }

    /// <summary>The server, listening on <paramref name="address"/> with the tools of the connectors that are on.</summary>
    /// <remarks>
    /// <paramref name="isThisMac"/> says whether a request comes from the Mac itself; by default, from its own address.
    /// Tests pass another rule to try what a paired or unpaired device sees.
    /// </remarks>
    internal static WebApplication Build(string dataFolder, string token, string address, Func<HttpContext, bool>? isThisMac = null)
    {
        ThisMac thisMac = new(isThisMac ?? FromOwnAddress);
        FamilyMembers members = new(Path.Combine(dataFolder, FamilyMembers.FileName));
        DevicePairing pairing = new(Path.Combine(dataFolder, DevicePairing.FileName), TimeProvider.System, members);
        // The application name finds the web UI's static assets manifest, family.staticwebassets.endpoints.json, also when
        // a test host runs this. The content root is the app's own folder, where wwwroot is: Family.app opened from Finder
        // starts in /, and the web UI then found no scripts or styles.
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(FamilyMcpHttp).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });
        _ = builder.WebHost.UseUrls(address); // returns the host builder
        // From a build, the static files are read where they lie (the library's wwwroot, the framework's blazor.web.js);
        // a published build has them in its own wwwroot, and this does nothing.
        _ = builder.WebHost.UseStaticWebAssets(); // returns the host builder
        // Every request would otherwise be logged at Information, and the service's log has no rotation.
        _ = builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning); // returns the logging builder
        _ = builder.Services.AddMcpServer().WithHttpTransport().WithFamilyTools(dataFolder) // returns the builder
            .WithRequestFilters(LeaveOutSignInTools);
        _ = builder.Services.AddRazorComponents().AddInteractiveServerComponents(); // returns the builder
        // The screens' texts, from the .resx files next to them in the request's language (docs/features/ui-translations.md).
        _ = builder.Services.AddLocalization(); // returns the services
        // The pages' open connections would hold a restart for the default 30 seconds; nothing here needs to finish first.
        _ = builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(2)); // returns the services
        _ = builder.Services.AddFamilyAuthentication(); // returns the authentication builder
        _ = builder.Services.AddAuthorizationBuilder().AddFamilyPermissions(); // returns the authorization builder
        // One sync for the host, run on its own schedule and shared with every open page.
        _ = builder.Services.AddSingleton(new AppSync(Path.Combine(dataFolder, HostConfig.FileName), FamilyConnectors.All(dataFolder), TimeProvider.System,
            new Uri(OwnMcpEndpoint))) // returns the services
            .AddHostedService<HostSync>();
        _ = builder.Services.AddSingleton(pairing).AddSingleton(thisMac).AddSingleton(new McpToken(token)).AddSingleton<HostRestart>() // returns the services
            .AddSingleton(new HostNetwork(Path.Combine(dataFolder, HostConfig.FileName), address == NetworkAddress))
            .AddSingleton(members).AddSingleton(new MemberLinks(Path.Combine(dataFolder, MemberLinks.FileName)));

        WebApplication app = builder.Build();
        _ = app.Use(async (context, next) => // returns the app
        {
            if (Refusal(context.Request, thisMac.Is(context)) is int status)
            {
                context.Response.StatusCode = status;
                return;
            }

            await next(context);
        });
        // The screens in the family's language; a page's connection keeps the culture of the request that opened it.
        // Not for the MCP server, whose tools answer the AI app the same in every language.
        string configPath = Path.Combine(dataFolder, HostConfig.FileName);
        _ = app.UseWhen(context => !context.Request.Path.StartsWithSegments(McpPath), web => web.Use(async (context, next) => // returns the app
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(HostConfig.Language(configPath) switch
            {
                string language => language,
                Error => HostConfig.Languages[0], // the screens show the config problem themselves; English meanwhile
            });
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, culture);
            await next(context);
        }));
        _ = app.UseAuthentication(); // returns the app
        _ = app.UseAuthorization(); // returns the app
        _ = app.UseAntiforgery(); // returns the app
        _ = app.MapMcp(McpPath).RequireAuthorization(FamilyPermissions.UseMcp); // returns the endpoint builder
        // The styles and scripts, which the pairing page needs before the device is paired.
        _ = app.MapStaticAssets().AllowAnonymous(); // returns the endpoint builder
        _ = app.MapRazorComponents<Web.App>().AddInteractiveServerRenderMode(); // returns the endpoint builder
        return app;
    }

    /// <summary>
    /// 403 for a request from another site, or null to let it through to the roles (<see cref="FamilyAuthentication"/>).
    /// </summary>
    /// <remarks>
    /// The host name is checked only for requests from this Mac, which need no pairing: a page on another site that
    /// renames itself to 127.0.0.1 still asks for its own name. Another device must be paired or send the token, and a
    /// page on another site can't send either.
    /// </remarks>
    internal static int? Refusal(HttpRequest request, bool fromThisMac) =>
        (fromThisMac && !ForThisMac(request.Host)) || !AllowedOrigin(request, fromThisMac) ? StatusCodes.Status403Forbidden : null;

    private static bool FromOwnAddress(HttpContext context) => context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address);

    // A page on another site that renames itself to this Mac's address (DNS rebinding) still sends its own host name.
    private static bool ForThisMac(HostString host) =>
        host.Host is "127.0.0.1" or "localhost" or "[::1]";

    // AI apps send no Origin; a browser sends one on everything but plain page loads. It must be the host's own page, or
    // on this Mac any page on it (an MCP tool in the browser, say), so a page on any other site is refused.
    private static bool AllowedOrigin(HttpRequest request, bool fromThisMac) =>
        request.Headers.Origin.Count == 0
        || (request.Headers.Origin.Count == 1 && Uri.TryCreate(request.Headers.Origin[0], UriKind.Absolute, out Uri? origin)
            && (string.Equals(origin.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase) || (fromThisMac && origin.IsLoopback)));

    // Hidden from the list, and refused if an AI app calls one anyway. The family app's chat leaves out the same tools.
    private static void LeaveOutSignInTools(IMcpRequestFilterBuilder filters) =>
        _ = filters // returns the filters
            .AddListToolsFilter(next => async (request, cancellationToken) =>
            {
                ListToolsResult result = await next(request, cancellationToken);
                result.Tools = [.. result.Tools.Where(tool => !AssistantTools.SignInTools.Contains(tool.Name))];
                return result;
            })
            .AddCallToolFilter(next => (request, cancellationToken) =>
                request.Params is { Name: string name } && AssistantTools.SignInTools.Contains(name)
                    ? ValueTask.FromResult(new CallToolResult
                    {
                        IsError = true,
                        Content = [new TextContentBlock { Text = $"{name} is not offered over HTTP: it would open a browser on the server's Mac. Sign in there with the family app or the runner." }],
                    })
                    : next(request, cancellationToken));
}

/// <summary>Whether a request comes from the Mac that runs the family host, which never needs pairing.</summary>
internal sealed record ThisMac(Func<HttpContext, bool> Is);

/// <summary>Syncs the family's data every 30 minutes while the host runs, whether or not a page is open.</summary>
internal sealed class HostSync(AppSync sync) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => sync.RunScheduleAsync(stoppingToken);
}

/// <summary>Where the family host listens now, and the config.json that switches it to the home network.</summary>
internal sealed record HostNetwork(string ConfigPath, bool On)
{
    /// <summary>
    /// The addresses other devices reach this Mac at, such as <c>http://192.168.1.20:7357/</c>: its IPv4 addresses on the
    /// networks that are up.
    /// </summary>
    internal static IEnumerable<string> Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Where(unicast => unicast.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(unicast => $"http://{unicast.Address}:{AppInstance.Current.Port}/");

    /// <summary>The link that opens the pairing page with <paramref name="code"/> filled in.</summary>
    internal static string PairingLink(string address, string code) => $"{address}pair?code={Uri.EscapeDataString(code)}";
}

/// <summary>
/// Asks the family host to stop its server and start it again in the same process, so it listens where config.json
/// now says (<see cref="FamilyMcpHttp.RunAsync(string)"/>).
/// </summary>
internal sealed class HostRestart(IHostApplicationLifetime lifetime)
{
    public bool Requested { get; private set; }

    public void Request()
    {
        Requested = true;
        lifetime.StopApplication();
    }
}
