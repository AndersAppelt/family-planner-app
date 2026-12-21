using System.ComponentModel;
using System.Diagnostics;
using Family.Core;

namespace Family.Host;

/// <summary>
/// Logs in to one connector by running the runner's <c>login</c> command as a separate process, for the family host's
/// Sign in button. Cancelling stops the process and the browser it opened, which the connectors' browser logins can't do
/// themselves: they take no cancellation.
/// </summary>
public static class RunnerLogin
{
    public static async Task<Result<string>> RunAsync(string runnerPath, string connectorName, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new(runnerPath, ["login", connectorName])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("Process.Start returned no process.");
        }
        catch (Win32Exception exception)
        {
            return new Error("family.runner_missing", $"Can't start {runnerPath}: {exception.Message}");
        }

        using (process)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            Task<string> errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return new Error("family.login_cancelled", "The sign-in was cancelled.");
            }

            if (process.ExitCode == 0)
            {
                return LastLine(await output).Replace("== Done. ", "", StringComparison.Ordinal);
            }

            string said = await errors;
            return new Error("family.login_failed", LastLine(said.Trim().Length > 0 ? said : await output));
        }
    }

    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "The runner said nothing.";
}
