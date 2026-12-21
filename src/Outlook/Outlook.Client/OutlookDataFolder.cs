using System.Reflection;
using System.Text.Json;
using Family.Core;

namespace Outlook.Client;

/// <summary>
/// The Outlook files in the family's data folder: the app's client ID, and MSAL's token cache.
/// The token cache signs anyone who has it in to the family's calendars, so it is written readable by the user only.
/// Without outlook.json the client ID built into a release (-p:OutlookClientId) is used.
/// </summary>
public sealed class OutlookDataFolder(string path, string? builtInClientId)
{
    public OutlookDataFolder(string path)
        : this(path, BuiltInClientId)
    {
    }

    private static string? BuiltInClientId =>
        typeof(OutlookDataFolder).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "OutlookClientId")?.Value;

    private sealed record Settings(string ClientId);

    public string TokenCachePath => Path.Combine(path, ".outlook-token-cache.json");

    public string SettingsPath => Path.Combine(path, "outlook.json");

    public byte[]? ReadTokenCache() => File.Exists(TokenCachePath) ? File.ReadAllBytes(TokenCachePath) : null;

    public void WriteTokenCache(byte[] cache) => WritePrivate(TokenCachePath, cache);

    public Result<string> ReadClientId()
    {
        if (!File.Exists(SettingsPath))
        {
            return Guid.TryParse(builtInClientId, out Guid _)
                ? builtInClientId
                : new Error("outlook.not_configured", $"No Outlook app in {SettingsPath}. Run the runner's login --client-id <id> first.");
        }

        try
        {
            Settings? settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath));
            return settings is { ClientId: string clientId } && Guid.TryParse(clientId, out Guid _)
                ? clientId
                : new Error("outlook.invalid_settings", $"{SettingsPath} has no valid client ID. Run login --client-id <id> again.");
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Error("outlook.invalid_settings", $"Could not read {SettingsPath}: {exception.Message}");
        }
    }

    public Result<string> WriteClientId(string clientId)
    {
        if (!Guid.TryParse(clientId, out Guid _))
        {
            return new Error("outlook.invalid_client_id", $"'{clientId}' is not a client ID; copy the Application (client) ID from the app registration.");
        }

        try
        {
            WritePrivate(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(new Settings(clientId)));
            return clientId;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("outlook.save_failed", $"Could not save {SettingsPath}: {exception.Message}");
        }
    }

    private void WritePrivate(string file, byte[] content)
    {
        FileStreamOptions options = new() { Mode = FileMode.Create, Access = FileAccess.Write };
        if (OperatingSystem.IsWindows())
        {
            _ = Directory.CreateDirectory(path);
        }
        else
        {
            _ = Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using FileStream stream = new(file, options);
        stream.Write(content);
    }
}
