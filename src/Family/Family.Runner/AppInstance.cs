using Velopack.Locators;

namespace Family.Runner;

/// <summary>
/// Which copy of the app this is, so the installed app and a dev build can run on one Mac at the same time. The app
/// Velopack installed is the family's own: its data in ~/.family-planner/ and port 7357, where paired devices and AI
/// apps find it, and the version of its release. A build from a checkout (dotnet run, or publish/family) uses
/// ~/.family-planner-dev/ and port 7358, and calls itself a development build (docs/features/github-releases.md).
/// </summary>
internal sealed record AppInstance(string DataFolder, int Port, string Version)
{
    internal const string DevelopmentBuild = "development build";

    // Velopack sets the locator in VelopackApp.Build().Run(), the first line of Program.cs; it knows no version unless
    // Velopack installed this copy.
    internal static readonly AppInstance Current = For(
        installedVersion: VelopackLocator.IsCurrentSet ? VelopackLocator.Current.CurrentlyInstalledVersion?.ToString() : null,
        home: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static AppInstance For(string? installedVersion, string home) => installedVersion is not null
        ? new AppInstance(Path.Combine(home, ".family-planner"), 7357, installedVersion)
        : new AppInstance(Path.Combine(home, ".family-planner-dev"), 7358, DevelopmentBuild);
}
