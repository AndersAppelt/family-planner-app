using Family.Core;
using Family.Host;

namespace Family.Runner;

/// <summary>
/// Brings the family's data up to date for a person at the computer. For each connector that config.json leaves on
/// (all of them without the file), it checks the saved login, logs in again only when the login is gone (a browser
/// opens and waits for the user), then syncs the connectors that keep a local copy. One connector failing doesn't stop
/// the others. Last, from a source checkout, it publishes the MCP server, so the AI app doesn't keep using an old build.
/// </summary>
internal static class FamilySync
{
    public static async Task<Result<string>> SyncAsync()
    {
        string dataFolder = AppInstance.Current.DataFolder;
        return HostConfig.EnabledConnectors(Path.Combine(dataFolder, HostConfig.FileName), FamilyConnectors.All(dataFolder)) switch
        {
            Error error => error,
            IConnector[] enabled => await SyncAndPublishAsync(enabled),
        };
    }

    private static async Task<Result<string>> SyncAndPublishAsync(IConnector[] enabled)
    {
        bool synced = await SyncAllAsync(enabled, CancellationToken.None);
        return await PublishStepAsync(Checkout.Find(), Publisher.PublishAsync) switch
        {
            Error error => error,
            string message when synced => message,
            string message => new Error("family.sync_failed", $"{message} But some connectors failed; see above."),
        };
    }

    /// <summary>
    /// Publishes only from a source checkout. The installed app has none, and nothing to publish: its AI app
    /// registration runs the installed app itself (docs/features/github-releases.md).
    /// </summary>
    internal static async Task<Result<string>> PublishStepAsync(Result<string> checkout, Func<Task<Result<string>>> publish) =>
        checkout switch
        {
            Error => "Not run from a source checkout, so there is nothing to publish.",
            string => await publish(),
        };

    internal static async Task<bool> SyncAllAsync(IEnumerable<IConnector> connectors, CancellationToken cancellationToken)
    {
        bool allSynced = true;
        foreach (IConnector connector in connectors)
        {
            Console.WriteLine($"== {connector.Name}");
            allSynced &= await SyncOneAsync(connector, cancellationToken);
        }

        return allSynced;
    }

    private static async Task<bool> SyncOneAsync(IConnector connector, CancellationToken cancellationToken)
    {
        if (!await EnsureLoginAsync(connector, cancellationToken))
        {
            return false;
        }

        return connector switch
        {
            ISyncingConnector syncing => Reported(connector, await syncing.SyncAsync(cancellationToken)),
            IConnector => true, // read live: a valid login is all it needs
        };
    }

    private static async Task<bool> EnsureLoginAsync(IConnector connector, CancellationToken cancellationToken) =>
        await connector.StatusAsync(cancellationToken) switch
        {
            Error error => Skipped(connector, $"{error.Code}: {error.Message}"),
            LoginStatus { LoginNeeded: false } status => Said(status.Message),
            LoginStatus status => await LoginAsync(connector, status, cancellationToken),
        };

    private static async Task<bool> LoginAsync(IConnector connector, LoginStatus status, CancellationToken cancellationToken)
    {
        Console.WriteLine(status.Message);
        Console.WriteLine($"== {connector.Name}: login needed, opening the browser");
        return await connector.LoginAsync(Console.WriteLine, cancellationToken) switch
        {
            Error error => Skipped(connector, $"{error.Code}: {error.Message}"),
            string message => Said(message),
        };
    }

    private static bool Reported(IConnector connector, Result<SyncReport> result) => result switch
    {
        Error error => Skipped(connector, $"{error.Code}: {error.Message}"),
        SyncReport report => Reported(report),
    };

    private static bool Reported(SyncReport report)
    {
        foreach (string line in report.Lines)
        {
            Console.WriteLine(line);
        }

        foreach (Error error in report.Errors)
        {
            Console.WriteLine($"{error.Code}: {error.Message}");
        }

        return report.Errors.Count == 0;
    }

    private static bool Said(string message)
    {
        Console.WriteLine(message);
        return true;
    }

    private static bool Skipped(IConnector connector, string reason)
    {
        Console.WriteLine($"== {connector.Name}: skipped, {reason}");
        return false;
    }
}
