using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Family.Host;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Family.Runner;

/// <summary>Who is asking the family host: each request gets one role (docs/features/admin-and-companion.md).</summary>
internal static class FamilyRoles
{
    /// <summary>The computer that runs the host.</summary>
    internal const string Admin = "admin";

    /// <summary>A parent's device, paired with the host.</summary>
    internal const string Parent = "parent";

    /// <summary>A child's device, paired with the host. It may read the family's data, not change anything.</summary>
    internal const string Child = "child";

    /// <summary>An AI app that sends the MCP token.</summary>
    internal const string AiApp = "ai_app";
}

/// <summary>
/// What a request may do. Pages, endpoints and tools ask for a permission, never for a role; which roles have it is
/// decided here, in <see cref="AddFamilyPermissions"/>.
/// </summary>
internal static class FamilyPermissions
{
    /// <summary>Change how the host runs: the home network, the paired devices.</summary>
    internal const string ManageHost = "manage_host";

    /// <summary>Open the admin system's screens on the host computer: the connections, sync and the assistant.</summary>
    internal const string UseScreens = "use_screens";

    /// <summary>Open the companion, the family's app on a paired tablet or phone.</summary>
    internal const string UseCompanion = "use_companion";

    /// <summary>Chat with the assistant, with the tools the other permissions allow.</summary>
    internal const string UseAssistant = "use_assistant";

    /// <summary>Use the tools that only read the family's data, such as the school's messages and the calendars.</summary>
    internal const string ReadData = "read_data";

    /// <summary>
    /// Use the tools that change something, at home or outside it: the family notes, sign-ups, calendar events.
    /// </summary>
    internal const string ChangeData = "change_data";

    /// <summary>Use the family MCP server.</summary>
    internal const string UseMcp = "use_mcp";

    internal static AuthorizationBuilder AddFamilyPermissions(this AuthorizationBuilder authorization)
    {
        return authorization
            .AddPolicy(ManageHost, policy => policy.RequireRole(FamilyRoles.Admin))
            .AddPolicy(UseScreens, policy => policy.RequireRole(FamilyRoles.Admin))
            .AddPolicy(UseCompanion, policy => policy.RequireRole(FamilyRoles.Parent, FamilyRoles.Child))
            .AddPolicy(UseAssistant, policy => policy.RequireRole(FamilyRoles.Admin, FamilyRoles.Parent, FamilyRoles.Child))
            .AddPolicy(ReadData, policy => policy.RequireRole(FamilyRoles.Admin, FamilyRoles.Parent, FamilyRoles.Child, FamilyRoles.AiApp))
            .AddPolicy(ChangeData, policy => policy.RequireRole(FamilyRoles.Admin, FamilyRoles.Parent, FamilyRoles.AiApp))
            // Only the token counts for MCP, also on the host computer, so a page open in its browser can't use the tools.
            .AddPolicy(UseMcp, policy => policy.AddAuthenticationSchemes(FamilyAuthentication.TokenScheme).RequireRole(FamilyRoles.AiApp))
            // Anything without a permission of its own, above all the live connection pages run in (/_blazor), needs a
            // device the host knows. Each page asks for its own permission; the pairing page and static files are open.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireRole(FamilyRoles.Admin, FamilyRoles.Parent, FamilyRoles.Child).Build());
    }
}

/// <summary>The two ways a request says who it is: the device it comes from, or the MCP token.</summary>
internal static class FamilyAuthentication
{
    /// <summary>The host computer itself, or a paired device's cookie. Without either, a page sends it to pairing.</summary>
    internal const string DeviceScheme = "device";

    /// <summary>The MCP token in <c>Authorization: Bearer</c>. Without it, a request gets 401.</summary>
    internal const string TokenScheme = "token";

    internal static AuthenticationBuilder AddFamilyAuthentication(this IServiceCollection services) =>
        services.AddAuthentication(DeviceScheme)
            .AddScheme<AuthenticationSchemeOptions, DeviceAuthentication>(DeviceScheme, configureOptions: null)
            .AddScheme<AuthenticationSchemeOptions, TokenAuthentication>(TokenScheme, configureOptions: null);

    /// <summary>
    /// The role of a request from a device: the host computer is Admin, a paired device has the role it was given.
    /// </summary>
    internal static string? DeviceRole(bool fromThisMac, string? deviceCookie, DevicePairing pairing) =>
        fromThisMac ? FamilyRoles.Admin : Role(pairing.RoleOf(deviceCookie));

    private static string? Role(DeviceRole? role) => role switch
    {
        null => null,
        Family.Host.DeviceRole.Parent => FamilyRoles.Parent,
        Family.Host.DeviceRole.Child => FamilyRoles.Child,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown device role."),
    };

    /// <summary>The role of a request that sends <paramref name="authorization"/>: AI app with the MCP token.</summary>
    internal static string? TokenRole(string authorization, McpToken token) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(authorization), Encoding.UTF8.GetBytes($"Bearer {token.Value}"))
            ? FamilyRoles.AiApp
            : null;

    internal static AuthenticateResult Authenticate(string? role, string scheme) =>
        role is null
            ? AuthenticateResult.NoResult()
            : AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], scheme)), scheme));
}

/// <summary>The token AI apps send to the MCP server, from config.json.</summary>
internal sealed record McpToken(string Value);

internal sealed class DeviceAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ThisMac thisMac, DevicePairing pairing)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(FamilyAuthentication.Authenticate(
            FamilyAuthentication.DeviceRole(thisMac.Is(Context), Request.Cookies[FamilyMcpHttp.DeviceCookie], pairing), Scheme.Name));

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Redirect("/pair");
        return Task.CompletedTask;
    }

    // A paired device that opens the admin system's start page is sent to the companion; anything else it, or the host
    // computer, may not open gets a plain refusal.
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        if (Request.Path == "/" && !thisMac.Is(Context))
        {
            Response.Redirect(FamilyMcpHttp.CompanionPath);
            return Task.CompletedTask;
        }

        Response.StatusCode = StatusCodes.Status403Forbidden;
        Response.ContentType = "text/plain; charset=utf-8";
        return Response.WriteAsync(thisMac.Is(Context)
            ? "The companion is for paired tablets and phones. Open it on one of them."
            : "This device may not open this page.");
    }
}

internal sealed class TokenAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, McpToken token)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(FamilyAuthentication.Authenticate(
            FamilyAuthentication.TokenRole(Request.Headers.Authorization.ToString(), token), Scheme.Name));
}
