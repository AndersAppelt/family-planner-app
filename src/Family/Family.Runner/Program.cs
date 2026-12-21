// Sets the family MCP server up on this machine, on macOS and Windows.
// Usage:  dotnet run --project src/Family/Family.Runner
//         dotnet run --project src/Family/Family.Runner -- sync
//         dotnet run --project src/Family/Family.Runner -- publish
//         dotnet run --project src/Family/Family.Runner -- host [--data <folder>]
//         dotnet run --project src/Family/Family.Runner -- mcp [--data <folder>]
//         dotnet run --project src/Family/Family.Runner -- login <connector>
//         dotnet run --project src/Family/Family.Runner -- --version
//
// (none)   What opening Family.app does (see AppStart): opens the admin system in the browser, and first starts the host,
//          with its output in host.log in the data folder, unless it already runs.
//          With --no-browser, as the updater restarts it, it starts the host without opening the browser.
// sync     Brings the family's data up to date, for a person at the computer. For each connector it checks the login,
//          logs in again only when the login is gone (a browser opens and waits for you), then syncs the connectors
//          that keep a local copy: Aula (sync, then process) and KampKlar. Outlook is read live, so it only needs a
//          valid login. The connectors run in this process.
//          One connector failing doesn't stop the others; the exit code is 1 if anything failed.
//          Last, from a source checkout, it runs publish, so the AI app doesn't keep using an old build (an old build
//          refuses a family.db with a newer schema). The installed app has nothing to publish and skips it.
// publish  Removes the launchd agent earlier builds installed, and stops running servers of the published build, so
//          nothing keeps running old code (on Windows a running exe can't be overwritten either). Then publishes this program (Release), as the executable family, to
//          publish/family/ in this checkout (git-ignored), removes the old server's publish/family-mcp/, and prints the
//          command to register with an AI app (docs/guides/connect-ai-app.md). The path stays the same, so registering
//          is needed once per machine; afterwards reload the AI app's MCP servers. Run it from the checkout (dotnet run),
//          not from the publish folder, which it replaces.
// host     Runs the family host until it is stopped (see FamilyMcpHttp): the admin system's web UI, the companion and
//          the family MCP server over Streamable HTTP, on this computer and, when switched on, the home network. Every
//          MCP request needs the token config.json keeps; it is printed at start. Nothing starts it at login.
// mcp      Runs the family MCP server over stdio, for an AI app to start (see FamilyMcpServer). It reads the data
//          folder unless --data says otherwise (see AppInstance: ~/.family-planner/ installed, ~/.family-planner-dev/
//          from a checkout). Nothing else is written to stdout.
// login    Logs in to one connector (aula, outlook or kampklar): a browser opens and waits for you. The family host runs
//          this for its "Sign in" button, as its own process, so Cancel can stop the browser.
// --version  Prints the version of the installed app, or "development build" for a build from a checkout (AppInstance).

using Family.Core;
using Family.Host;
using Family.Runner;
using Velopack;

// First, before anything else runs: Velopack's installer and updater start the app with their own arguments, and this
// handles them and exits. Otherwise it returns at once and writes nothing to stdout (docs/features/github-releases.md).
VelopackApp.Build().Run();

const string Usage = "Usage: Family.Runner [sync | publish | host [--data <folder>] | mcp [--data <folder>] | login <connector> | --version]";
string dataFolder = AppInstance.Current.DataFolder;

return args switch
{
    [] => await AppStart.RunAsync(dataFolder),
    [AppStart.NoBrowser] => await AppStart.RunAsync(dataFolder, openBrowser: false),
    ["sync"] => Report(await FamilySync.SyncAsync()),
    ["publish"] => Report(await Publisher.PublishAsync()),
    ["mcp"] => await FamilyMcpServer.RunAsync(dataFolder),
    ["mcp", "--data", string folder] => await FamilyMcpServer.RunAsync(folder),
    ["host"] => await FamilyMcpHttp.RunAsync(dataFolder),
    ["host", "--data", string folder] => await FamilyMcpHttp.RunAsync(folder),
    ["login", string name] => Report(await FamilyLogin.LoginAsync(FamilyConnectors.All(dataFolder), name, Console.WriteLine, CancellationToken.None)),
    ["--version"] => Print(AppInstance.Current.Version),
    _ => Fail(Usage),
};

static int Report(Result<string> result) => result switch
{
    string message => Done(message),
    Error error => Fail($"{error.Code}: {error.Message}"),
};

static int Done(string message)
{
    Console.WriteLine($"== Done. {message}");
    return 0;
}

static int Print(string message)
{
    Console.WriteLine(message);
    return 0;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
