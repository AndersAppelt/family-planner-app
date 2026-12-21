using Family.Core;

namespace Family.Host.Tests;

[TestFixture]
public sealed class ConnectorStatesTests
{
    private string _folder = null!;

    private string ConfigPath => Path.Combine(_folder, HostConfig.FileName);

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("connector-states-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public async Task ReadsEachStateFromTheLoginStatus()
    {
        FakeConnector ready = new("Aula");
        FakeConnector signIn = new("Outlook") { LoginNeeded = true };
        FakeConnector failing = new("KampKlar") { StatusFails = true };

        ConnectorStatus[] states = States(await ConnectorStates.ReadAsync(ConfigPath, [ready, signIn, failing], CancellationToken.None));

        Assert.That(states, Is.EqualTo(new[]
        {
            new ConnectorStatus("Aula", ConnectorState.Ready, "Aula status"),
            new ConnectorStatus("Outlook", ConnectorState.NeedsSignIn, "Outlook status"),
            new ConnectorStatus("KampKlar", ConnectorState.Failed, "No network."),
        }));
    }

    [Test]
    public async Task ATurnedOffConnectorIsOffAndItsLoginIsNotChecked()
    {
        File.WriteAllText(ConfigPath, """{ "connectors": { "outlook": false } }""");
        FakeConnector aula = new("Aula");
        FakeConnector outlook = new("Outlook");

        ConnectorStatus[] states = States(await ConnectorStates.ReadAsync(ConfigPath, [aula, outlook], CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(states.Select(state => state.State), Is.EqualTo(new[] { ConnectorState.Ready, ConnectorState.Off }));
            Assert.That(outlook.StatusCalls, Is.Zero);
            Assert.That(aula.StatusCalls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task AnInvalidConfigIsAnError()
    {
        File.WriteAllText(ConfigPath, "{ not json");
        FakeConnector aula = new("Aula");

        Result<ConnectorStatus[]> result = await ConnectorStates.ReadAsync(ConfigPath, [aula], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ErrorCode(result), Is.EqualTo("family.invalid_config"));
            Assert.That(aula.StatusCalls, Is.Zero);
        });
    }

    private static ConnectorStatus[] States(Result<ConnectorStatus[]> result) => result switch
    {
        ConnectorStatus[] states => states,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static string ErrorCode(Result<ConnectorStatus[]> result) => result switch
    {
        ConnectorStatus[] states => $"no error but {states.Length} states",
        Error error => error.Code,
    };

    /// <summary>A connector whose login status is set by the test; it counts the status checks.</summary>
    private sealed class FakeConnector(string name) : IConnector
    {
        public string Name { get; } = name;

        public bool LoginNeeded { get; init; }

        public bool StatusFails { get; init; }

        public int StatusCalls { get; private set; }

        public Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken)
        {
            StatusCalls++;
            return Task.FromResult(StatusFails
                ? new Error("test.status_failed", "No network.")
                : (Result<LoginStatus>)new LoginStatus(LoginNeeded, $"{Name} status"));
        }

        public Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken) =>
            throw new AssertionException("Reading states never signs in.");
    }
}
