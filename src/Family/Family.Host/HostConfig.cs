using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Family.Core;

namespace Family.Host;

/// <summary>
/// The host's settings in config.json in the data folder: which built-in connectors are turned on, the assistant
/// chat's endpoint and model, the token AI apps send to the MCP server over HTTP, whether the family host is open
/// to the home network, the language of the family's screens, whether each workflow acts on its own or proposes, and
/// whether the app offers beta releases:
/// <code>{ "connectors": { "outlook": false }, "assistant": { "endpoint": "http://localhost:1234/v1", "model": "chat-9b" }, "mcp": { "token": "..." }, "host": { "network": true }, "ui": { "language": "da" }, "workflows": { "kampklar-missing-from-calendar": "propose" }, "updates": { "beta": true } }</code>
/// A connector that isn't named is on, and so is every connector when the file is missing. Writing one section keeps
/// the others, and so does every section and property this build doesn't know, which a newer build may have written.
/// </summary>
public static class HostConfig
{
    public const string FileName = "config.json";

    /// <summary>The languages the family's screens can be shown in; the first is the default.</summary>
    public static readonly string[] Languages = ["en", "da"];

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private const string Act = "act";

    private const string Propose = "propose";

    private sealed record Settings(Dictionary<string, bool>? Connectors, StoredAssistant? Assistant, StoredMcp? Mcp, StoredHost? Host, StoredUi? Ui,
        Dictionary<string, string>? Workflows = null, StoredUpdates? Updates = null)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    private sealed record StoredAssistant(string? Endpoint, string? Model)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    private sealed record StoredMcp(string? Token)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    private sealed record StoredHost(bool? Network)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    private sealed record StoredUi(string? Language)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    private sealed record StoredUpdates(bool? Beta)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    /// <summary>The connectors that config.json leaves on, in their own order.</summary>
    public static Result<IConnector[]> EnabledConnectors(string configPath, IConnector[] connectors) =>
        Read(configPath) switch
        {
            Error error => error,
            Dictionary<string, bool> switches => Enabled(configPath, switches, connectors),
        };

    /// <summary>
    /// Turns one connector on or off in config.json and keeps the other switches; creates the file when it is missing.
    /// Refuses an unknown connector, and a file it can't read rather than writing over it. Returns the connectors left on.
    /// </summary>
    public static Result<IConnector[]> SetEnabled(string configPath, IConnector[] connectors, string name, bool enabled)
    {
        if (!connectors.Any(connector => Same(connector.Name, name)))
        {
            return new Error("family.unknown_connector", $"There is no connector named {name}.");
        }

        return Read(configPath) switch
        {
            Error error => error,
            Dictionary<string, bool> switches => Enabled(configPath, switches, connectors) switch
            {
                Error error => error,
                IConnector[] => Write(configPath, switches, name, enabled, connectors),
            },
        };
    }

    /// <summary>The assistant chat's settings; the default endpoint and no model when config.json doesn't set them.</summary>
    public static Result<AssistantSettings> Assistant(string configPath) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings { Assistant: null } => AssistantSettings.Default,
            Settings { Assistant: StoredAssistant stored } => AssistantSettings.Create(
                stored.Endpoint ?? AssistantSettings.DefaultEndpoint.ToString(), stored.Model),
        };

    /// <summary>
    /// Saves the assistant chat's endpoint and model and keeps the connector switches; creates the file when it is
    /// missing. Refuses an endpoint outside the home network, and a file it can't read rather than writing over it.
    /// </summary>
    public static Result<AssistantSettings> SetAssistant(string configPath, string endpoint, string? model) =>
        (AssistantSettings.Create(endpoint, model), ReadSettings(configPath)) switch
        {
            (Error error, _) => error,
            (_, Error error) => error,
            (AssistantSettings assistant, Settings settings) =>
                WriteSettings(configPath, settings with { Assistant = new StoredAssistant(assistant.Endpoint.ToString(), assistant.Model) { Unknown = settings.Assistant?.Unknown } }) switch
                {
                    Error error => error,
                    Settings => assistant,
                },
        };

    /// <summary>
    /// The token an AI app must send to the MCP server over HTTP. Made and saved in config.json the first time, keeping
    /// the other settings; refuses a file it can't read rather than writing over it.
    /// </summary>
    public static Result<string> McpToken(string configPath) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings { Mcp.Token: string token } => token,
            Settings settings => NewMcpToken(configPath, settings),
        };

    /// <summary>Whether the family host is open to the home network; off when config.json doesn't say.</summary>
    public static Result<bool> Network(string configPath) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => settings.Host?.Network ?? false,
        };

    /// <summary>
    /// Opens the family host to the home network or closes it again, keeping the other settings; refuses a file it can't
    /// read rather than writing over it. The host listens on the new addresses after it restarts.
    /// </summary>
    public static Result<bool> SetNetwork(string configPath, bool network) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => WriteSettings(configPath, settings with { Host = new StoredHost(network) { Unknown = settings.Host?.Unknown } }) switch
            {
                Error error => error,
                Settings => network,
            },
        };

    /// <summary>The language of the family's screens, such as "da"; English when config.json doesn't say.</summary>
    public static Result<string> Language(string configPath) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings { Ui.Language: string language } when !Languages.Contains(language) =>
                new Error("family.invalid_config", $"{configPath} names an unknown language: {language}. Known: {string.Join(", ", Languages)}."),
            Settings settings => settings.Ui?.Language ?? Languages[0],
        };

    /// <summary>
    /// Saves the language of the family's screens, keeping the other settings; refuses an unknown language, and a file
    /// it can't read rather than writing over it.
    /// </summary>
    public static Result<string> SetLanguage(string configPath, string language)
    {
        if (!Languages.Contains(language))
        {
            return new Error("family.unknown_language", $"There is no language named {language}. Known: {string.Join(", ", Languages)}.");
        }

        return ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => WriteSettings(configPath, settings with { Ui = new StoredUi(language) { Unknown = settings.Ui?.Unknown } }) switch
            {
                Error error => error,
                Settings => language,
            },
        };
    }

    /// <summary>
    /// Whether <paramref name="workflow"/> acts on its own (true) or only proposes; it acts when config.json doesn't say
    /// (docs/features/workflow-calendar-act.md). A value other than act or propose is an invalid file.
    /// </summary>
    public static Result<bool> Acts(string configPath, string workflow) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => (settings.Workflows ?? []).GetValueOrDefault(workflow, Act) switch
            {
                Act => true,
                Propose => false,
                string other => new Error("family.invalid_config", $"{configPath} sets workflow {workflow} to \"{other}\"; use \"act\" or \"propose\"."),
            },
        };

    /// <summary>Lets <paramref name="workflow"/> act on its own or only propose, keeping the other settings.</summary>
    public static Result<bool> SetActs(string configPath, string workflow, bool acts) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => WriteSettings(configPath,
                settings with { Workflows = new Dictionary<string, string>(settings.Workflows ?? []) { [workflow] = acts ? Act : Propose } }) switch
            {
                Error error => error,
                Settings => acts,
            },
        };

    /// <summary>Whether the app offers beta releases too (docs/features/beta-releases.md); off when config.json doesn't say.</summary>
    public static Result<bool> Betas(string configPath) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => settings.Updates?.Beta ?? false,
        };

    /// <summary>
    /// Turns beta releases on or off, keeping the other settings; refuses a file it can't read rather than writing over it.
    /// </summary>
    public static Result<bool> SetBetas(string configPath, bool betas) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => WriteSettings(configPath, settings with { Updates = new StoredUpdates(betas) { Unknown = settings.Updates?.Unknown } }) switch
            {
                Error error => error,
                Settings => betas,
            },
        };

    private static Result<string> NewMcpToken(string configPath, Settings settings)
    {
        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return WriteSettings(configPath, settings with { Mcp = new StoredMcp(token) { Unknown = settings.Mcp?.Unknown } }) switch
        {
            Error error => error,
            Settings => token,
        };
    }

    private static Result<IConnector[]> Write(string configPath, Dictionary<string, bool> switches, string name, bool enabled, IConnector[] connectors)
    {
        switches[name.ToLowerInvariant()] = enabled; // case-insensitive: a name already in the file keeps its spelling
        return ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => WriteSettings(configPath, settings with { Connectors = switches }) switch
            {
                Error error => error,
                Settings => Enabled(configPath, switches, connectors),
            },
        };
    }

    private static Result<Settings> WriteSettings(string configPath, Settings settings)
    {
        string temporaryPath = configPath + ".tmp";
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(configPath))!); // returns the folder
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, Indented));
            // Replace in one step, so the runner and the MCP server never read a half-written file.
            File.Move(temporaryPath, configPath, overwrite: true);
            return settings;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("family.config_write_failed", $"Could not write {configPath}: {exception.Message}");
        }
    }

    private static Result<Dictionary<string, bool>> Read(string configPath) =>
        ReadSettings(configPath) switch
        {
            Error error => error,
            Settings settings => new Dictionary<string, bool>(settings.Connectors ?? [], StringComparer.OrdinalIgnoreCase),
        };

    private static Result<Settings> ReadSettings(string configPath)
    {
        if (!File.Exists(configPath))
        {
            return new Settings(null, null, null, null, null);
        }

        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(configPath), JsonSerializerOptions.Web) ?? new Settings(null, null, null, null, null);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Error("family.invalid_config", $"Could not read {configPath}: {exception.Message}");
        }
    }

    private static Result<IConnector[]> Enabled(string configPath, Dictionary<string, bool> switches, IConnector[] connectors)
    {
        // A misspelt name would otherwise be ignored and leave the connector on without a word.
        string[] unknown = [.. switches.Keys.Where(name => !connectors.Any(connector => Same(connector.Name, name)))];
        if (unknown.Length > 0)
        {
            return new Error("family.invalid_config",
                $"{configPath} names unknown connectors: {string.Join(", ", unknown)}. Known: {string.Join(", ", connectors.Select(connector => connector.Name))}.");
        }

        return connectors.Where(connector => switches.GetValueOrDefault(connector.Name, true)).ToArray();
    }

    private static bool Same(string name, string other) => string.Equals(name, other, StringComparison.OrdinalIgnoreCase);
}
