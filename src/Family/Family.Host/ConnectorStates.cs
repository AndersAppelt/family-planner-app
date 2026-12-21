using Family.Core;

namespace Family.Host;

/// <summary>What a connector needs from the family right now. Signing in and Syncing come with those steps.</summary>
public enum ConnectorState
{
    Off,
    NeedsSignIn,
    Ready,
    Failed,
}

/// <summary>
/// One connector's state, with a line to show the family (the error's message when it failed), and when the app last
/// synced it successfully: null before the first sync, and always for a connector that is read live.
/// </summary>
public sealed record ConnectorStatus(string Name, ConnectorState State, string Message, DateTimeOffset? LastSynced = null);

/// <summary>Reads each connector's state: Off from config.json, otherwise from its saved login, without a browser.</summary>
public static class ConnectorStates
{
    public static async Task<Result<ConnectorStatus[]>> ReadAsync(string configPath, IConnector[] connectors, CancellationToken cancellationToken) =>
        HostConfig.EnabledConnectors(configPath, connectors) switch
        {
            Error error => error,
            IConnector[] enabled => await ReadAllAsync(connectors, enabled, cancellationToken),
        };

    private static async Task<ConnectorStatus[]> ReadAllAsync(IConnector[] connectors, IConnector[] enabled, CancellationToken cancellationToken)
    {
        List<ConnectorStatus> states = [];
        foreach (IConnector connector in connectors)
        {
            states.Add(enabled.Contains(connector)
                ? await ReadOneAsync(connector, cancellationToken)
                : new ConnectorStatus(connector.Name, ConnectorState.Off, "Turned off."));
        }

        return [.. states];
    }

    private static async Task<ConnectorStatus> ReadOneAsync(IConnector connector, CancellationToken cancellationToken) =>
        await connector.StatusAsync(cancellationToken) switch
        {
            Error error => new ConnectorStatus(connector.Name, ConnectorState.Failed, error.Message),
            LoginStatus { LoginNeeded: true } status => new ConnectorStatus(connector.Name, ConnectorState.NeedsSignIn, status.Message),
            LoginStatus status => new ConnectorStatus(connector.Name, ConnectorState.Ready, status.Message),
        };
}
