using System.ComponentModel;
using System.Diagnostics;

namespace Family.Runner;

/// <summary>
/// What opening Family.app does: <c>family</c> without arguments. If the host already runs, it only opens the admin
/// system in the browser. Otherwise it runs the host with its output in host.log in the data folder, because an app
/// opened from Finder has no terminal, and opens the admin system once the host listens
/// (docs/features/github-releases.md).
/// </summary>
internal static class AppStart
{
    internal const string LogFileName = "host.log";

    /// <summary>The argument the updater restarts the app with: the admin page that asked for the update is open already.</summary>
    internal const string NoBrowser = "--no-browser";

    public static async Task<int> RunAsync(string dataFolder, bool openBrowser = true)
    {
        string adminSystem = FamilyMcpHttp.Address + "/";
        using (HttpClient client = new() { Timeout = TimeSpan.FromSeconds(2) })
        {
            if (await IsRunningAsync(client, new Uri(adminSystem)))
            {
                if (openBrowser)
                {
                    OpenBrowser(adminSystem);
                }

                return 0;
            }
        }

        _ = Directory.CreateDirectory(dataFolder);
        // shortcut: the log starts over at every start, so it never grows; keep older runs when they are ever needed.
        using StreamWriter log = new(Path.Combine(dataFolder, LogFileName), append: false) { AutoFlush = true };
        TextWriter output = TextWriter.Synchronized(log);
        Console.SetOut(output);
        Console.SetError(output);

        bool opened = false;
        return await FamilyMcpHttp.RunAsync(dataFolder, started: _ =>
        {
            // Once: the home network switch restarts the server in this process.
            if (openBrowser && !opened)
            {
                opened = true;
                OpenBrowser(adminSystem);
            }
        });
    }

    /// <summary>Whether something answers at <paramref name="address"/>: the host, started earlier.</summary>
    internal static async Task<bool> IsRunningAsync(HttpClient client, Uri address)
    {
        try
        {
            using HttpResponseMessage response = await client.GetAsync(address);
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private static void OpenBrowser(string address)
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception exception)
        {
            // Best effort: the host runs either way, and the address is in the log.
            Console.Error.WriteLine($"Could not open {address} in the browser: {exception.Message}");
        }
    }
}
