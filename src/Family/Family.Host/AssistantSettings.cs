using System.Net;
using Family.Core;

namespace Family.Host;

/// <summary>
/// The assistant chat's settings: the chat-completions endpoint the model runs on, and the model, picked from the
/// endpoint's model list (null until one is picked). Only endpoints on this Mac or the home network are accepted,
/// because family data must not reach another network before the gateway replaces names.
/// </summary>
public sealed record AssistantSettings(Uri Endpoint, string? Model)
{
    /// <summary>LM Studio's default server address.</summary>
    public static readonly Uri DefaultEndpoint = new("http://localhost:1234/v1");

    public static AssistantSettings Default { get; } = new(DefaultEndpoint, null);

    /// <summary>
    /// The settings for an endpoint address and a model. Fails with <c>assistant.invalid_endpoint</c> for an address
    /// that isn't an http or https URL and <c>assistant.endpoint_not_allowed</c> for one outside the home network.
    /// </summary>
    public static Result<AssistantSettings> Create(string endpoint, string? model)
    {
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new Error("assistant.invalid_endpoint", $"{endpoint} is not an http or https address, such as {DefaultEndpoint}.");
        }

        if (!OnHomeNetwork(uri))
        {
            return new Error("assistant.endpoint_not_allowed",
                $"{uri.Host} is not on this Mac or the home network. Only local addresses, such as localhost, 192.168.x.x or a .local name, are allowed.");
        }

        return new AssistantSettings(uri, string.IsNullOrWhiteSpace(model) ? null : model.Trim());
    }

    // This Mac, private IPv4 ranges (10/8, 172.16/12, 192.168/16) and mDNS names. Names are not resolved: a .local
    // name only resolves on the home network.
    private static bool OnHomeNetwork(Uri uri)
    {
        if (uri.IsLoopback || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (uri.HostNameType != UriHostNameType.IPv4 || !IPAddress.TryParse(uri.Host, out IPAddress? address))
        {
            return false;
        }

        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168);
    }
}
