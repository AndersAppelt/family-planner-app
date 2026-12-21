using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Family.Core;
using Family.Host;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Family.Runner.Tests;

[TestFixture]
public sealed class FamilyMcpHttpTests
{
    private const string Token = "the-token";

    private string _folder = null!;

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("family-mcp-http-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [TestCase("/mcp", "https://example.com", 403)]
    [TestCase("/mcp", "null", 403)]
    [TestCase("/mcp", "http://localhost:3000", null)]
    [TestCase("/mcp", "http://127.0.0.1", null)]
    [TestCase("/mcp", null, null)]
    [TestCase("/", null, null)]
    [TestCase("/_blazor", "http://127.0.0.1:7357", null)]
    [TestCase("/_blazor", "https://example.com", 403)]
    public void Refusal_NothingFromAnotherSite(string path, string? origin, int? expected)
    {
        DefaultHttpContext context = Request(path, "127.0.0.1:7357");
        if (origin is not null)
        {
            context.Request.Headers.Origin = origin;
        }

        Assert.That(FamilyMcpHttp.Refusal(context.Request, fromThisMac: true), Is.EqualTo(expected));
    }

    // DNS rebinding: a page on another site whose name now points at this Mac still asks for its own host name.
    [TestCase("127.0.0.1:7357", null)]
    [TestCase("localhost:7357", null)]
    [TestCase("[::1]:7357", null)]
    [TestCase("evil.example:7357", 403)]
    [TestCase("", 403)]
    public void Refusal_FromThisMac_AnotherHostName_IsRefused(string host, int? expected) =>
        Assert.That(FamilyMcpHttp.Refusal(Request("/", host).Request, fromThisMac: true), Is.EqualTo(expected));

    // Another device on the home network reaches the Mac by its address or name; pairing or the token keeps others out.
    [TestCase("/", "192.168.1.20:7357", null, null)]
    [TestCase("/_blazor", "192.168.1.20:7357", "http://192.168.1.20:7357", null)]
    [TestCase("/_blazor", "my-mac.local:7357", "http://MY-MAC.local:7357", null)]
    [TestCase("/_blazor", "192.168.1.20:7357", "http://evil.example", 403)]
    [TestCase("/_blazor", "192.168.1.20:7357", "http://localhost:3000", 403)]
    [TestCase("/mcp", "192.168.1.20:7357", null, null)]
    public void Refusal_FromAnotherDevice_AnyHostNameButOnlyItsOwnPages(string path, string host, string? origin, int? expected)
    {
        DefaultHttpContext context = Request(path, host);
        if (origin is not null)
        {
            context.Request.Headers.Origin = origin;
        }

        Assert.That(FamilyMcpHttp.Refusal(context.Request, fromThisMac: false), Is.EqualTo(expected));
    }

    // The network switch restarts the server inside the process: it listens where config.json now says, the old
    // address is let go, and the host still stops cleanly afterwards.
    [Test]
    public async Task Restart_ListensOnTheNewAddresses()
    {
        string thisMacOnly = $"http://127.0.0.1:{FreePort()}";
        string homeNetwork = $"http://127.0.0.1:{FreePort()}";
        System.Collections.Concurrent.ConcurrentQueue<WebApplication> servers = new();
        Task<int> host = FamilyMcpHttp.RunAsync(_folder, network => network ? homeNetwork : thisMacOnly, servers.Enqueue);
        await UntilAsync(() => servers.Count == 1);
        using HttpClient http = new();
        using HttpResponseMessage before = await http.GetAsync($"{thisMacOnly}/pair");

        Assert.That(HostConfig.SetNetwork(Path.Combine(_folder, HostConfig.FileName), true) switch
        {
            bool network => network,
            Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
        }, Is.True);
        servers.First().Services.GetRequiredService<HostRestart>().Request();
        await UntilAsync(() => servers.Count == 2);
        using HttpResponseMessage after = await http.GetAsync($"{homeNetwork}/pair");
        Exception? old = Assert.CatchAsync(async () => await http.GetAsync($"{thisMacOnly}/pair"));
        servers.Last().Lifetime.StopApplication();
        int exitCode = await host.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(old, Is.InstanceOf<HttpRequestException>());
            Assert.That(exitCode, Is.Zero);
        });
    }

    private static int FreePort()
    {
        System.Net.Sockets.TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (DateTime giveUp = DateTime.UtcNow.AddSeconds(10); !condition(); await Task.Delay(50))
        {
            if (DateTime.UtcNow > giveUp)
            {
                Assert.Fail("Timed out waiting for the host.");
            }
        }
    }

    [Test]
    public async Task Server_WebPage_ServesThePageAndItsStyles()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient http = new() { BaseAddress = new Uri(app.Urls.Single()) };

        string page = await http.GetStringAsync("/");
        // A missing file is served as an empty 200, so check the contents.
        string styles = await http.GetStringAsync("/_content/Family.Components/app.css");
        string script = await http.GetStringAsync("/_framework/blazor.web.js");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("<title>FamilyPlanner</title>").And.Contain("_framework/blazor.web.js"));
            Assert.That(styles, Does.Contain("#blazor-error-ui"));
            Assert.That(script, Is.Not.Empty);
        });
    }

    // Also on the host computer, and also for a paired device: only the token opens MCP.
    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(false, true)]
    public async Task Server_WithoutTheToken_IsRefused(bool fromThisMac, bool paired)
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => fromThisMac);
        DevicePairing pairing = app.Services.GetRequiredService<DevicePairing>();
        using HttpClient http = new();
        using HttpRequestMessage request = new(HttpMethod.Post, Endpoint(app))
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (paired)
        {
            request.Headers.Add("Cookie", $"{FamilyMcpHttp.DeviceCookie}={DeviceToken(pairing.Pair(pairing.NewCode(DeviceRole.Parent).Code, "Kitchen iPad"))}");
        }

        using HttpResponseMessage response = await http.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    // Family.app opened from Finder starts in /; a published app's web files are in wwwroot in the app's own folder.
    [Test]
    public async Task WebUi_ItsFilesAreFoundFromTheAppsFolder_NotTheCurrentOne()
    {
        await using WebApplication app = await StartAsync();

        Assert.That(app.Environment.ContentRootPath.TrimEnd('/'), Is.EqualTo(AppContext.BaseDirectory.TrimEnd('/')));
    }

    // Over HTTP the sign-in tools would open a browser on the server's Mac, not where the AI app runs.
    [Test]
    public async Task Server_WithTheToken_ListsTheToolsWithoutTheSignInTools()
    {
        await using WebApplication app = await StartAsync();
        await using McpClient client = await ConnectAsync(app);

        string[] tools = [.. (await client.ListToolsAsync()).Select(tool => tool.Name)];

        Assert.That(tools, Does.Contain("family_list_notes").And.Contain("kampklar_sign_up")
            .And.Not.Contain("outlook_sign_in").And.Not.Contain("kampklar_log_in"));
    }

    // Switched off in the admin system while the host runs: gone from the next list, and refused if called anyway.
    [Test]
    public async Task Server_ConnectorSwitchedOff_IsLeftOutWithoutARestart()
    {
        await using WebApplication app = await StartAsync();
        await using McpClient client = await ConnectAsync(app);
        string[] before = [.. (await client.ListToolsAsync()).Select(tool => tool.Name)];

        File.WriteAllText(Path.Combine(_folder, HostConfig.FileName), """{ "connectors": { "kampklar": false } }""");
        string[] after = [.. (await client.ListToolsAsync()).Select(tool => tool.Name)];
        string[] prompts = [.. (await client.ListPromptsAsync()).Select(prompt => prompt.Name)];
        CallToolResult called = await client.CallToolAsync("kampklar_list_activities");

        Assert.Multiple(() =>
        {
            Assert.That(before, Does.Contain("kampklar_list_activities"));
            Assert.That(after, Has.None.StartsWith("kampklar_").And.Contain("aula_list_posts"));
            Assert.That(prompts, Does.Not.Contain("kampklar_calendar").And.Contain("week_overview"));
            Assert.That(called.IsError, Is.True);
            Assert.That(called.Content.OfType<TextContentBlock>().Single().Text, Does.Contain("turned off"));
        });
    }

    // The chat is a client of the host's own MCP server, with the AI apps' token.
    [Test]
    public async Task AssistantTools_ConnectsToTheHostsOwnServer()
    {
        await using WebApplication app = await StartAsync();

        Result<AssistantTools> connected = await AssistantTools.ConnectAsync(Endpoint(app), Token, new ToolAccess(Read: true, Change: true), CancellationToken.None);

        switch (connected)
        {
            case AssistantTools tools:
                await using (tools)
                {
                    Assert.That(tools.Tools.Select(tool => tool.Tool.Name), Does.Contain("family_list_notes").And.Contain("kampklar_sign_up"));
                }

                break;
            case Error error:
                Assert.Fail($"{error.Code}: {error.Message}");
                break;
        }
    }

    // The family server's real tools, as a child's device's chat gets them: every read tool and no tool that changes.
    [Test]
    public async Task AssistantTools_ReadOnlyAccess_GetsTheReadToolsOfTheRealServer()
    {
        await using WebApplication app = await StartAsync();

        Result<AssistantTools> connected = await AssistantTools.ConnectAsync(Endpoint(app), Token, new ToolAccess(Read: true, Change: false), CancellationToken.None);

        switch (connected)
        {
            case AssistantTools tools:
                await using (tools)
                {
                    Assert.That(tools.Tools.Select(tool => tool.Tool.Name),
                        Does.Contain("aula_list_posts").And.Contain("kampklar_list_activities").And.Contain("outlook_list_events").And.Contain("family_list_notes")
                            .And.Not.Contain("kampklar_sign_up").And.Not.Contain("outlook_add_event").And.Not.Contain("family_remember")
                            .And.Not.Contain("family_forget"));
                }

                break;
            case Error error:
                Assert.Fail($"{error.Code}: {error.Message}");
                break;
        }
    }

    [Test]
    public async Task AssistantTools_WrongToken_IsAnError()
    {
        await using WebApplication app = await StartAsync();

        Result<AssistantTools> connected = await AssistantTools.ConnectAsync(Endpoint(app), "not-the-token", new ToolAccess(Read: true, Change: true), CancellationToken.None);

        Assert.That(connected switch
        {
            AssistantTools => "connected",
            Error error => error.Code,
        }, Is.EqualTo("assistant.server_failed"));
    }

    [TestCase("outlook_sign_in")]
    [TestCase("kampklar_log_in")]
    public async Task Server_CalledSignInTool_IsRefusedWithoutOpeningABrowser(string name)
    {
        await using WebApplication app = await StartAsync();
        await using McpClient client = await ConnectAsync(app);

        CallToolResult result = await client.CallToolAsync(name);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(result.Content.OfType<TextContentBlock>().Single().Text, Does.Contain("not offered over HTTP"));
        });
    }

    private static async Task<McpClient> ConnectAsync(WebApplication app) =>
        await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = Endpoint(app),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {Token}" },
        }));

    [TestCase(true, DeviceRole.Parent, "admin")]
    [TestCase(true, null, "admin")]
    [TestCase(false, DeviceRole.Parent, "parent")]
    [TestCase(false, DeviceRole.Child, "child")]
    [TestCase(false, null, null)]
    public void DeviceRole_TheHostComputerIsAdmin_APairedDeviceHasItsRole(bool fromThisMac, DeviceRole? paired, string? expected)
    {
        DevicePairing pairing = new(Path.Combine(_folder, DevicePairing.FileName), TimeProvider.System, new FamilyMembers(Path.Combine(_folder, FamilyMembers.FileName)));
        string? cookie = paired is DeviceRole role ? DeviceToken(pairing.Pair(pairing.NewCode(role).Code, "Kitchen iPad")) : "not-a-device";

        Assert.That(FamilyAuthentication.DeviceRole(fromThisMac, cookie, pairing), Is.EqualTo(expected));
    }

    [TestCase("Bearer the-token", "ai_app")]
    [TestCase("Bearer wrong", null)]
    [TestCase("the-token", null)]
    [TestCase("", null)]
    public void TokenRole_OnlyTheBearerTokenIsAnAiApp(string authorization, string? expected) =>
        Assert.That(FamilyAuthentication.TokenRole(authorization, new McpToken(Token)), Is.EqualTo(expected));

    [TestCase("admin", "manage_host", true)]
    [TestCase("admin", "use_screens", true)]
    [TestCase("admin", "use_companion", false)]
    [TestCase("admin", "use_assistant", true)]
    [TestCase("admin", "read_data", true)]
    [TestCase("admin", "change_data", true)]
    [TestCase("admin", "use_mcp", false)]
    [TestCase("parent", "manage_host", false)]
    [TestCase("parent", "use_screens", false)]
    [TestCase("parent", "use_companion", true)]
    [TestCase("parent", "use_assistant", true)]
    [TestCase("parent", "read_data", true)]
    [TestCase("parent", "change_data", true)]
    [TestCase("parent", "use_mcp", false)]
    [TestCase("ai_app", "manage_host", false)]
    [TestCase("ai_app", "use_screens", false)]
    [TestCase("ai_app", "use_companion", false)]
    [TestCase("ai_app", "use_assistant", false)]
    [TestCase("ai_app", "read_data", true)]
    [TestCase("ai_app", "change_data", true)]
    [TestCase("ai_app", "use_mcp", true)]
    [TestCase("child", "manage_host", false)]
    [TestCase("child", "use_screens", false)]
    [TestCase("child", "use_companion", true)]
    [TestCase("child", "use_assistant", true)]
    [TestCase("child", "read_data", true)]
    [TestCase("child", "change_data", false)]
    [TestCase("child", "use_mcp", false)]
    public async Task Permissions_EachRoleHasOnlyItsOwn(string role, string permission, bool expected)
    {
        await using WebApplication app = await StartAsync();
        IAuthorizationService authorization = app.Services.GetRequiredService<IAuthorizationService>();
        AuthenticateResult authenticated = FamilyAuthentication.Authenticate(role, "test");

        AuthorizationResult result = await authorization.AuthorizeAsync(authenticated.Principal!, permission);

        Assert.That(result.Succeeded, Is.EqualTo(expected));
    }

    // An unpaired device gets the pairing page and the files it needs; anything else sends it to pairing.
    [TestCase("/", HttpStatusCode.Redirect)]
    [TestCase("/_blazor/negotiate?negotiateVersion=1", HttpStatusCode.Redirect)]
    [TestCase("/pair", HttpStatusCode.OK)]
    [TestCase("/_framework/blazor.web.js", HttpStatusCode.OK)]
    [TestCase("/_content/Family.Components/app.css", HttpStatusCode.OK)]
    public async Task Server_UnpairedDevice_ReachesOnlyThePairingPageAndItsFiles(string path, HttpStatusCode expected)
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => false);
        using HttpClient device = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()) };

        using HttpResponseMessage response = path == "/_blazor/negotiate?negotiateVersion=1"
            ? await device.PostAsync(path, content: null)
            : await device.GetAsync(path);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(expected));
            if (expected == HttpStatusCode.Redirect)
            {
                Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo("/pair"));
            }
        });
    }

    [Test]
    public async Task Server_UnpairedDevice_GetsThePagesStyles()
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => false);
        using HttpClient device = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()) };
        string styles = Regex.Match(await device.GetStringAsync("/pair"), "href=\"(family\\.[^\"]+\\.styles\\.css)\"").Groups[1].Value;

        using HttpResponseMessage response = await device.GetAsync(styles);

        Assert.Multiple(() =>
        {
            Assert.That(styles, Is.Not.Empty);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task OtherDevice_IsSentToPairing_PairsWithTheCode_ThenSeesTheCompanion()
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => false);
        DevicePairing pairing = app.Services.GetRequiredService<DevicePairing>();
        using HttpClient device = new(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() })
        {
            BaseAddress = new Uri(app.Urls.Single()),
        };

        using HttpResponseMessage unpaired = await device.GetAsync("/");
        string form = await device.GetStringAsync("/pair");
        using HttpResponseMessage paired = await device.PostAsync("/pair", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "pair",
            ["__RequestVerificationToken"] = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value,
            ["Code"] = pairing.NewCode(DeviceRole.Parent).Code,
            ["Name"] = "Kitchen iPad",
        }));
        using HttpResponseMessage page = await device.GetAsync("/app");

        Assert.Multiple(() =>
        {
            Assert.That(unpaired.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(unpaired.Headers.Location?.OriginalString, Is.EqualTo("/pair"));
            Assert.That(form, Does.Contain("Pair this device"));
            Assert.That(paired.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(paired.Headers.Location?.OriginalString, Does.EndWith("/app"));
            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Devices(pairing.Devices()).Select(device => device.Name), Is.EqualTo(new[] { "Kitchen iPad" }));
        });
    }

    // A paired device that opens the admin system's start page is sent to the companion, which it may open. The chat
    // starts live (not prerendered), so the device gets the marker Blazor starts it from.
    [TestCase(DeviceRole.Parent)]
    [TestCase(DeviceRole.Child)]
    public async Task PairedDevice_IsSentFromTheAdminScreensToTheCompanionsChat(DeviceRole role)
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => false);
        DevicePairing pairing = app.Services.GetRequiredService<DevicePairing>();
        using HttpClient device = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()) };
        device.DefaultRequestHeaders.Add("Cookie", $"{FamilyMcpHttp.DeviceCookie}={DeviceToken(pairing.Pair(pairing.NewCode(role).Code, "Tablet"))}");

        using HttpResponseMessage start = await device.GetAsync("/");
        using HttpResponseMessage companion = await device.GetAsync("/app");
        string page = await companion.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(start.Headers.Location?.OriginalString, Is.EqualTo("/app"));
            Assert.That(companion.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(page, Does.Contain("<!--Blazor:{\"type\":\"server\""));
        });
    }

    // The companion's chat runs in Blazor's live connection, which has no permission of its own.
    [TestCase(DeviceRole.Parent, HttpStatusCode.OK)]
    [TestCase(null, HttpStatusCode.Redirect)]
    public async Task PairedDevice_MayOpenTheLiveConnectionPagesRunIn(DeviceRole? paired, HttpStatusCode expected)
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => false);
        DevicePairing pairing = app.Services.GetRequiredService<DevicePairing>();
        using HttpClient device = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()) };
        if (paired is DeviceRole role)
        {
            device.DefaultRequestHeaders.Add("Cookie", $"{FamilyMcpHttp.DeviceCookie}={DeviceToken(pairing.Pair(pairing.NewCode(role).Code, "Tablet"))}");
        }

        using HttpResponseMessage negotiate = await device.PostAsync("/_blazor/negotiate?negotiateVersion=1", null);

        Assert.That(negotiate.StatusCode, Is.EqualTo(expected));
    }

    [Test]
    public async Task HostComputer_IsToldTheCompanionIsForOtherDevices()
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => true);
        using HttpClient mac = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()) };

        using HttpResponseMessage companion = await mac.GetAsync("/app");
        string said = await companion.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(companion.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(said, Does.Contain("The companion is for paired tablets and phones."));
        });
    }

    [Test]
    public void PairingLink_OpensThePairingPageWithTheCode() =>
        Assert.That(HostNetwork.PairingLink("http://192.168.1.20:7357/", "012345"), Is.EqualTo("http://192.168.1.20:7357/pair?code=012345"));

    // The QR code's link fills in the code; whatever the link says is only ever text in the form.
    [TestCase("012345", "value=\"012345\"")]
    [TestCase("\"><script>alert(1)</script>", "value=\"&quot;&gt;&lt;script&gt;alert(1)&lt;/script&gt;\"")]
    public async Task PairPage_FillsInTheCodeFromTheLink(string code, string expected)
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => false);
        using HttpClient device = new() { BaseAddress = new Uri(app.Urls.Single()) };

        string form = await device.GetStringAsync($"/pair?code={Uri.EscapeDataString(code)}");

        Assert.Multiple(() =>
        {
            Assert.That(form, Does.Contain(expected));
            Assert.That(form, Does.Not.Contain("<script>alert"));
        });
    }

    [Test]
    public async Task OtherDevice_WrongCode_StaysUnpaired()
    {
        await using WebApplication app = await StartAsync(isThisMac: _ => false);
        string code = app.Services.GetRequiredService<DevicePairing>().NewCode(DeviceRole.Parent).Code;
        using HttpClient device = new(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() })
        {
            BaseAddress = new Uri(app.Urls.Single()),
        };

        string form = await device.GetStringAsync("/pair");
        using HttpResponseMessage wrong = await device.PostAsync("/pair", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "pair",
            ["__RequestVerificationToken"] = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value,
            ["Code"] = code == "000000" ? "111111" : "000000",
            ["Name"] = "Kitchen iPad",
        }));
        string answer = await wrong.Content.ReadAsStringAsync();
        using HttpResponseMessage page = await device.GetAsync("/");

        Assert.Multiple(() =>
        {
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(answer, Does.Contain("That is not the code the Mac shows."));
            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        });
    }

    // Port 0: the system picks a free one.
    private async Task<WebApplication> StartAsync(Func<HttpContext, bool>? isThisMac = null)
    {
        WebApplication app = FamilyMcpHttp.Build(_folder, Token, "http://127.0.0.1:0", isThisMac);
        await app.StartAsync();
        return app;
    }

    private static Uri Endpoint(WebApplication app) => new(new Uri(app.Urls.Single()), "/mcp");

    private static DefaultHttpContext Request(string path, string host)
    {
        DefaultHttpContext context = new();
        context.Request.Path = path;
        context.Request.Host = new HostString(host);
        return context;
    }

    private static string DeviceToken(Result<string> result) => result switch
    {
        string token => token,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static PairedDevice[] Devices(Result<PairedDevice[]> result) => result switch
    {
        PairedDevice[] devices => devices,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };
}
