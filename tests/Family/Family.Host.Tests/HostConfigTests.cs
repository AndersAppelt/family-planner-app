using System.Text.Json;
using Family.Core;

namespace Family.Host.Tests;

[TestFixture]
public sealed class HostConfigTests
{
    private static readonly IConnector[] Connectors = [new NamedConnector("Aula"), new NamedConnector("Outlook"), new NamedConnector("KampKlar")];

    private string _folder = null!;

    private string ConfigPath => Path.Combine(_folder, HostConfig.FileName);

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("host-config-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void NoFile_LeavesEveryConnectorOn() =>
        Assert.That(Names(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Is.EqualTo(new[] { "Aula", "Outlook", "KampKlar" }));

    [TestCase("{}")]
    [TestCase("""{ "connectors": {} }""")]
    [TestCase("""{ "connectors": { "aula": true } }""")]
    public void NothingTurnedOff_LeavesEveryConnectorOn(string json)
    {
        File.WriteAllText(ConfigPath, json);

        Assert.That(Names(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Is.EqualTo(new[] { "Aula", "Outlook", "KampKlar" }));
    }

    [Test]
    public void ConnectorTurnedOff_IsLeftOutWhateverTheCase()
    {
        File.WriteAllText(ConfigPath, """{ "connectors": { "outlook": false, "KAMPKLAR": true } }""");

        Assert.That(Names(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Is.EqualTo(new[] { "Aula", "KampKlar" }));
    }

    [Test]
    public void UnknownConnector_IsAnErrorNamingIt()
    {
        File.WriteAllText(ConfigPath, """{ "connectors": { "outlok": false } }""");

        Assert.That(ErrorMessage(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Does.StartWith("family.invalid_config: ").And.Contains("outlok"));
    }

    [TestCase("{ not json")]
    [TestCase("""{ "connectors": { "aula": "no" } }""")]
    public void InvalidFile_IsAnError(string json)
    {
        File.WriteAllText(ConfigPath, json);

        Assert.That(ErrorMessage(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Does.StartWith("family.invalid_config: "));
    }

    [Test]
    public void SetEnabled_NoFile_CreatesItAndTheOthersStayOn()
    {
        string configPath = Path.Combine(_folder, "new-folder", HostConfig.FileName);

        string[] enabled = Names(HostConfig.SetEnabled(configPath, Connectors, "Outlook", false));

        Assert.Multiple(() =>
        {
            Assert.That(enabled, Is.EqualTo(new[] { "Aula", "KampKlar" }));
            Assert.That(Names(HostConfig.EnabledConnectors(configPath, Connectors)), Is.EqualTo(new[] { "Aula", "KampKlar" }));
            Assert.That(File.ReadAllText(configPath), Does.Contain("\"outlook\": false"));
        });
    }

    [Test]
    public void SetEnabled_KeepsTheOtherSwitchesAndTurnsBackOn()
    {
        File.WriteAllText(ConfigPath, """{ "connectors": { "Outlook": false, "kampklar": false } }""");

        _ = Names(HostConfig.SetEnabled(ConfigPath, Connectors, "aula", false)); // turn a third one off
        string[] enabled = Names(HostConfig.SetEnabled(ConfigPath, Connectors, "outlook", true));

        Assert.That(Names(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Is.EqualTo(enabled).And.EqualTo(new[] { "Outlook" }));
    }

    [Test]
    public void SetEnabled_UnknownConnector_IsAnErrorAndWritesNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ErrorMessage(HostConfig.SetEnabled(ConfigPath, Connectors, "Facebook", false)), Does.StartWith("family.unknown_connector: "));
            Assert.That(File.Exists(ConfigPath), Is.False);
        });
    }

    [TestCase("{ not json")]
    [TestCase("""{ "connectors": { "outlok": false } }""")]
    public void SetEnabled_InvalidFile_IsAnErrorAndLeavesTheFile(string json)
    {
        File.WriteAllText(ConfigPath, json);

        Assert.Multiple(() =>
        {
            Assert.That(ErrorMessage(HostConfig.SetEnabled(ConfigPath, Connectors, "Aula", false)), Does.StartWith("family.invalid_config: "));
            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo(json));
        });
    }

    [Test]
    public void Assistant_NoFile_IsTheDefaultEndpointWithoutAModel() =>
        Assert.That(Settings(HostConfig.Assistant(ConfigPath)), Is.EqualTo(AssistantSettings.Default));

    [Test]
    public void Assistant_SavedModel_IsReadBack()
    {
        _ = Settings(HostConfig.SetAssistant(ConfigPath, "http://192.168.1.20:1234/v1", "chat-9b")); // saves it

        Assert.That(Settings(HostConfig.Assistant(ConfigPath)),
            Is.EqualTo(new AssistantSettings(new Uri("http://192.168.1.20:1234/v1"), "chat-9b")));
    }

    [Test]
    public void Assistant_ModelWithoutEndpoint_UsesTheDefaultEndpoint()
    {
        File.WriteAllText(ConfigPath, """{ "assistant": { "model": "chat-9b" } }""");

        Assert.That(Settings(HostConfig.Assistant(ConfigPath)), Is.EqualTo(AssistantSettings.Default with { Model = "chat-9b" }));
    }

    [Test]
    public void Assistant_RemoteEndpointInTheFile_IsAnError()
    {
        File.WriteAllText(ConfigPath, """{ "assistant": { "endpoint": "https://api.example.com/v1" } }""");

        Assert.That(AssistantError(HostConfig.Assistant(ConfigPath)), Does.StartWith("assistant.endpoint_not_allowed: "));
    }

    [Test]
    public void SetAssistant_RemoteEndpoint_IsAnErrorAndWritesNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AssistantError(HostConfig.SetAssistant(ConfigPath, "https://api.example.com/v1", null)),
                Does.StartWith("assistant.endpoint_not_allowed: "));
            Assert.That(File.Exists(ConfigPath), Is.False);
        });
    }

    [Test]
    public void SetAssistant_KeepsTheConnectorSwitches()
    {
        _ = Names(HostConfig.SetEnabled(ConfigPath, Connectors, "Outlook", false)); // turn one off

        _ = Settings(HostConfig.SetAssistant(ConfigPath, "http://localhost:1234/v1", "chat-9b")); // saves it

        Assert.That(Names(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Is.EqualTo(new[] { "Aula", "KampKlar" }));
    }

    [Test]
    public void SetEnabled_KeepsTheAssistantSettings()
    {
        _ = Settings(HostConfig.SetAssistant(ConfigPath, "http://localhost:1234/v1", "chat-9b")); // saves it

        _ = Names(HostConfig.SetEnabled(ConfigPath, Connectors, "Outlook", false)); // turn one off

        Assert.That(Settings(HostConfig.Assistant(ConfigPath)).Model, Is.EqualTo("chat-9b"));
    }

    [Test]
    public void McpToken_NoFile_IsMadeOnceAndKept()
    {
        string first = Token(HostConfig.McpToken(ConfigPath));

        Assert.Multiple(() =>
        {
            Assert.That(first, Has.Length.GreaterThanOrEqualTo(40));
            Assert.That(Token(HostConfig.McpToken(ConfigPath)), Is.EqualTo(first));
        });
    }

    [Test]
    public void McpToken_KeepsTheOtherSettings_AndTheyKeepIt()
    {
        File.WriteAllText(ConfigPath, """{ "connectors": { "outlook": false }, "assistant": { "model": "a-model" } }""");

        string token = Token(HostConfig.McpToken(ConfigPath));
        _ = Names(HostConfig.SetEnabled(ConfigPath, Connectors, "Aula", false));
        _ = Settings(HostConfig.SetAssistant(ConfigPath, "http://localhost:1234/v1", "another-model"));

        Assert.Multiple(() =>
        {
            Assert.That(Token(HostConfig.McpToken(ConfigPath)), Is.EqualTo(token));
            Assert.That(Names(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Is.EqualTo(new[] { "KampKlar" }));
            Assert.That(Settings(HostConfig.Assistant(ConfigPath)).Model, Is.EqualTo("another-model"));
        });
    }

    // Releases up to 0.0.7 read a GitHub token from an "updates" section; a config.json that still has one reads as before.
    [Test]
    public void AnOldUpdatesSection_IsIgnored()
    {
        File.WriteAllText(ConfigPath, """{ "host": { "network": true }, "updates": { "token": "github_pat_example" } }""");

        Assert.That(Network(HostConfig.Network(ConfigPath)), Is.True);
    }

    // Several builds share one data folder, so a save keeps what a newer build wrote.
    [Test]
    public void Saving_KeepsUnknownSectionsAndProperties()
    {
        File.WriteAllText(ConfigPath, """
            { "workflows": { "a-workflow": "propose" }, "assistant": { "model": "a-model", "temperature": 0.5 },
              "mcp": { "scopes": ["read"] }, "host": { "port": 9000 }, "ui": { "theme": "dark" }, "updates": { "token": "old" } }
            """);

        _ = Names(HostConfig.SetEnabled(ConfigPath, Connectors, "Aula", false));
        _ = Settings(HostConfig.SetAssistant(ConfigPath, "http://localhost:1234/v1", "another-model"));
        _ = Token(HostConfig.McpToken(ConfigPath));
        _ = Network(HostConfig.SetNetwork(ConfigPath, true));
        _ = Language(HostConfig.SetLanguage(ConfigPath, "da"));
        _ = Network(HostConfig.SetBetas(ConfigPath, true));

        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        JsonElement root = saved.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(root.GetProperty("workflows").GetProperty("a-workflow").GetString(), Is.EqualTo("propose"));
            Assert.That(root.GetProperty("assistant").GetProperty("temperature").GetDouble(), Is.EqualTo(0.5));
            Assert.That(root.GetProperty("mcp").GetProperty("scopes")[0].GetString(), Is.EqualTo("read"));
            Assert.That(root.GetProperty("host").GetProperty("port").GetInt32(), Is.EqualTo(9000));
            Assert.That(root.GetProperty("ui").GetProperty("theme").GetString(), Is.EqualTo("dark"));
            Assert.That(root.GetProperty("updates").GetProperty("token").GetString(), Is.EqualTo("old"));
        });
    }

    [Test]
    public void McpToken_InvalidFile_IsAnErrorAndLeavesTheFile()
    {
        File.WriteAllText(ConfigPath, "{ not json");

        Assert.Multiple(() =>
        {
            Assert.That(TokenError(HostConfig.McpToken(ConfigPath)), Does.StartWith("family.invalid_config:"));
            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo("{ not json"));
        });
    }

    [Test]
    public void Network_NoFile_IsOff() =>
        Assert.That(Network(HostConfig.Network(ConfigPath)), Is.False);

    [Test]
    public void SetNetwork_IsReadBack_AndKeepsTheOtherSettings()
    {
        File.WriteAllText(ConfigPath, """{ "connectors": { "outlook": false }, "assistant": { "model": "a-model" } }""");
        string token = Token(HostConfig.McpToken(ConfigPath));

        bool on = Network(HostConfig.SetNetwork(ConfigPath, true));

        Assert.Multiple(() =>
        {
            Assert.That(on, Is.True);
            Assert.That(Network(HostConfig.Network(ConfigPath)), Is.True);
            Assert.That(Token(HostConfig.McpToken(ConfigPath)), Is.EqualTo(token));
            Assert.That(Names(HostConfig.EnabledConnectors(ConfigPath, Connectors)), Is.EqualTo(new[] { "Aula", "KampKlar" }));
            Assert.That(Settings(HostConfig.Assistant(ConfigPath)).Model, Is.EqualTo("a-model"));
        });
    }

    [Test]
    public void SetEnabled_KeepsTheNetworkSetting()
    {
        _ = Network(HostConfig.SetNetwork(ConfigPath, true));

        _ = Names(HostConfig.SetEnabled(ConfigPath, Connectors, "Aula", false));

        Assert.That(Network(HostConfig.Network(ConfigPath)), Is.True);
    }

    [Test]
    public void Betas_NoFile_AreOff() =>
        Assert.That(Network(HostConfig.Betas(ConfigPath)), Is.False);

    [Test]
    public void SetBetas_IsReadBack_AndKeepsTheOtherSettings()
    {
        _ = Network(HostConfig.SetNetwork(ConfigPath, true));

        bool betas = Network(HostConfig.SetBetas(ConfigPath, true));

        Assert.Multiple(() =>
        {
            Assert.That(betas, Is.True);
            Assert.That(Network(HostConfig.Betas(ConfigPath)), Is.True);
            Assert.That(Network(HostConfig.Network(ConfigPath)), Is.True);
        });
    }

    [Test]
    public void SetBetas_InvalidFile_IsAnErrorAndLeavesTheFile()
    {
        File.WriteAllText(ConfigPath, "{ not json");

        Assert.Multiple(() =>
        {
            Assert.That(HostConfig.SetBetas(ConfigPath, true) switch
            {
                bool betas => $"no error but {betas}",
                Error error => error.Code,
            }, Is.EqualTo("family.invalid_config"));
            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo("{ not json"));
        });
    }

    [Test]
    public void Acts_NoSetting_IsOn() =>
        Assert.That(Network(HostConfig.Acts(ConfigPath, "kampklar-missing-from-calendar")), Is.True);

    [Test]
    public void SetActs_IsReadBackPerWorkflow_AndKeepsTheOtherSettings()
    {
        _ = Network(HostConfig.SetNetwork(ConfigPath, true));

        bool acts = Network(HostConfig.SetActs(ConfigPath, "kampklar-missing-from-calendar", false));

        Assert.Multiple(() =>
        {
            Assert.That(acts, Is.False);
            Assert.That(Network(HostConfig.Acts(ConfigPath, "kampklar-missing-from-calendar")), Is.False);
            Assert.That(Network(HostConfig.Acts(ConfigPath, "another-workflow")), Is.True);
            Assert.That(Network(HostConfig.Network(ConfigPath)), Is.True);
            Assert.That(File.ReadAllText(ConfigPath), Does.Contain("\"propose\""));
        });
    }

    [Test]
    public void Acts_UnknownValue_IsAnError()
    {
        File.WriteAllText(ConfigPath, """{ "workflows": { "kampklar-missing-from-calendar": "maybe" } }""");

        Assert.That(HostConfig.Acts(ConfigPath, "kampklar-missing-from-calendar") switch
        {
            bool acts => $"no error but {acts}",
            Error error => error.Code,
        }, Is.EqualTo("family.invalid_config"));
    }

    [Test]
    public void SetNetwork_InvalidFile_IsAnErrorAndLeavesTheFile()
    {
        File.WriteAllText(ConfigPath, "{ not json");

        Assert.Multiple(() =>
        {
            Assert.That(HostConfig.SetNetwork(ConfigPath, true) switch
            {
                bool network => $"no error but {network}",
                Error error => error.Code,
            }, Is.EqualTo("family.invalid_config"));
            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo("{ not json"));
        });
    }

    [Test]
    public void Language_NoFile_IsEnglish() =>
        Assert.That(Language(HostConfig.Language(ConfigPath)), Is.EqualTo("en"));

    [Test]
    public void SetLanguage_IsReadBack_AndKeepsTheOtherSettings()
    {
        _ = Network(HostConfig.SetNetwork(ConfigPath, true));

        string language = Language(HostConfig.SetLanguage(ConfigPath, "da"));

        Assert.Multiple(() =>
        {
            Assert.That(language, Is.EqualTo("da"));
            Assert.That(Language(HostConfig.Language(ConfigPath)), Is.EqualTo("da"));
            Assert.That(Network(HostConfig.Network(ConfigPath)), Is.True);
        });
    }

    [Test]
    public void SetLanguage_UnknownLanguage_IsAnErrorAndWritesNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LanguageError(HostConfig.SetLanguage(ConfigPath, "sv")), Does.StartWith("family.unknown_language: "));
            Assert.That(File.Exists(ConfigPath), Is.False);
        });
    }

    [Test]
    public void Language_UnknownInTheFile_IsAnError()
    {
        File.WriteAllText(ConfigPath, """{ "ui": { "language": "sv" } }""");

        Assert.That(LanguageError(HostConfig.Language(ConfigPath)), Does.StartWith("family.invalid_config: "));
    }

    [Test]
    public void SetAssistant_InvalidFile_IsAnErrorAndLeavesTheFile()
    {
        File.WriteAllText(ConfigPath, "{ not json");

        Assert.Multiple(() =>
        {
            Assert.That(AssistantError(HostConfig.SetAssistant(ConfigPath, "http://localhost:1234/v1", null)), Does.StartWith("family.invalid_config: "));
            Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo("{ not json"));
        });
    }

    private static AssistantSettings Settings(Result<AssistantSettings> result) => result switch
    {
        AssistantSettings settings => settings,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string AssistantError(Result<AssistantSettings> result) => result switch
    {
        AssistantSettings settings => $"no error but {settings}",
        Error error => $"{error.Code}: {error.Message}",
    };

    private static bool Network(Result<bool> result) => result switch
    {
        bool network => network,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string Language(Result<string> result) => result switch
    {
        string language => language,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string LanguageError(Result<string> result) => result switch
    {
        string language => $"no error but {language}",
        Error error => $"{error.Code}: {error.Message}",
    };

    private static string Token(Result<string> result) => result switch
    {
        string token => token,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string TokenError(Result<string> result) => result switch
    {
        string token => $"no error but the token {token}",
        Error error => $"{error.Code}: {error.Message}",
    };

    private static string[] Names(Result<IConnector[]> result) => result switch
    {
        IConnector[] connectors => [.. connectors.Select(connector => connector.Name)],
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string ErrorMessage(Result<IConnector[]> result) => result switch
    {
        IConnector[] connectors => $"no error but {connectors.Length} connectors",
        Error error => $"{error.Code}: {error.Message}",
    };

    private sealed record NamedConnector(string Name) : IConnector
    {
        public Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken) => throw new AssertionException("Not called.");

        public Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken) => throw new AssertionException("Not called.");
    }
}
