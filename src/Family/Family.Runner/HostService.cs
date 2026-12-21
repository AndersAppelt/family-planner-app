using Family.Core;

namespace Family.Runner;

/// <summary>
/// The launchd agent that earlier builds installed on macOS to run the family host at login. The host now runs only when
/// it is started (<c>family host</c>), so <c>publish</c> removes the agent (docs/features/admin-and-companion.md).
/// </summary>
internal static class HostService
{
    internal const string Label = "family-planner.host";

    private static readonly string Library = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library");

    private static readonly string AgentPath = Path.Combine(Library, "LaunchAgents", $"{Label}.plist");

    // The agent's log, which holds the MCP token the host printed at start.
    private static readonly string LogPath = Path.Combine(Library, "Logs", "FamilyPlanner", "family-host.log");

    /// <summary>
    /// Stops and removes the agent and its log, if earlier builds installed them. Returns what it did, for the publish
    /// message: nothing when there was no agent.
    /// </summary>
    internal static Task<Result<string>> RemoveAsync() =>
        OperatingSystem.IsMacOS()
            ? RemoveAsync(AgentPath, LogPath, agent => Checkout.RunAsync("launchctl", Path.GetTempPath(), "unload", agent))
            : Task.FromResult<Result<string>>("");

    internal static async Task<Result<string>> RemoveAsync(string agentPath, string logPath, Func<string, Task<Result<int>>> unload)
    {
        if (!File.Exists(agentPath))
        {
            return "";
        }

        // Best effort: an agent that isn't running fails to unload, and publish stops leftover servers by their path anyway.
        _ = await unload(agentPath);
        try
        {
            File.Delete(agentPath);
            File.Delete(logPath); // no error when it is gone
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("family.service_remove_failed", $"Could not remove {agentPath}: {exception.Message}");
        }

        return "Removed the launchd agent that started the family host at login. ";
    }
}
