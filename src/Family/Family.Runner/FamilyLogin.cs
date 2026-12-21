using Family.Core;

namespace Family.Runner;

/// <summary>
/// Logs in to one connector, named as config.json names it. The family host runs this as a separate process
/// (<c>RunnerLogin</c>), so a sign-in can be cancelled.
/// </summary>
internal static class FamilyLogin
{
    public static async Task<Result<string>> LoginAsync(IEnumerable<IConnector> connectors, string name, Action<string> progress, CancellationToken cancellationToken) =>
        connectors.FirstOrDefault(connector => string.Equals(connector.Name, name, StringComparison.OrdinalIgnoreCase)) switch
        {
            null => new Error("family.unknown_connector", $"There is no connector named {name}."),
            IConnector connector => await connector.LoginAsync(progress, cancellationToken),
        };
}
