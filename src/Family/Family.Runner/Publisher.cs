using System.ComponentModel;
using System.Diagnostics;
using Family.Core;

namespace Family.Runner;

/// <summary>Publishes the family host from this checkout and says how to register it with an AI app.</summary>
internal static class Publisher
{
    public static async Task<Result<string>> PublishAsync() => Checkout.Find() switch
    {
        Error error => error,
        string checkout => await PublishFromAsync(checkout, Path.Combine(checkout, "publish", "family"), Path.Combine(checkout, "publish", "family-mcp")),
    };

    // The launchd agent of earlier builds goes first, so it neither runs the old build nor starts the new one.
    private static async Task<Result<string>> PublishFromAsync(string checkout, string output, string oldOutput) =>
        await HostService.RemoveAsync() switch
        {
            Error error => error,
            string removed => await PublishBuildAsync(checkout, output, oldOutput, removed),
        };

    private static async Task<Result<string>> PublishBuildAsync(string checkout, string output, string oldOutput, string removed)
    {
        string executable = Path.Combine(output, Executable("family"));
        StopServers("family", executable);
        StopServers("Family.McpServer", Path.Combine(oldOutput, Executable("Family.McpServer")));

        Console.WriteLine($"== Publishing to {output}");
        return await Checkout.RunAsync("dotnet", checkout, "publish", Path.Combine(checkout, "src", "Family", "Family.Runner"), "--nologo", "-v", "quiet", "-c", "Release", "-o", output) switch
        {
            Error error => error,
            int code when code != 0 => new Error("family.publish_failed", $"dotnet publish exited with {code}."),
            int => Published(executable, oldOutput, removed),
        };
    }

    private static string Published(string executable, string oldOutput, string removed) =>
        $"Published {executable}. {RemoveOldOutput(oldOutput)}{removed}Start the family host with: {executable} host "
        + $"(the web UI at {FamilyMcpHttp.Address}/, the MCP server at {FamilyMcpHttp.Address}{FamilyMcpHttp.McpPath}). The first time, register it with your AI app as a local stdio "
        + "MCP server named family that runs this command with the argument mcp (see docs/guides/connect-ai-app.md). "
        + "If it is registered already, reload the AI app's MCP servers so it starts the new build.";

    private static string Executable(string name) => OperatingSystem.IsWindows() ? $"{name}.exe" : name;

    // The old server's folder goes, so a registration that still runs it fails loudly instead of running an old build.
    private static string RemoveOldOutput(string oldOutput)
    {
        if (!Directory.Exists(oldOutput))
        {
            return "";
        }

        try
        {
            Directory.Delete(oldOutput, recursive: true);
            return $"Removed the old server in {oldOutput}: register the new command instead. ";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: the new build is published either way.
            return $"Could not remove the old server in {oldOutput} ({exception.Message}); delete it by hand. ";
        }
    }

    // shortcut: servers started as "dotnet Family.McpServer.dll" by the old bash script aren't found; they stop at the next reconnect.
    private static void StopServers(string processName, string executable)
    {
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (Process process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, executable, comparison))
                    {
                        process.Kill();
                        _ = process.WaitForExit(TimeSpan.FromSeconds(10));
                        Console.WriteLine($"== Stopped server {process.Id} of the old build");
                    }
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
                {
                    // Another user's process, or it exited meanwhile: not ours to stop.
                }
            }
        }
    }
}
