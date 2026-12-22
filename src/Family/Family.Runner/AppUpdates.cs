using Family.Core;
using Family.Host;
using Velopack;
using Velopack.Exceptions;
using Velopack.Sources;

namespace Family.Runner;

/// <summary>
/// What GitHub says: the newer release, or null when the installed one is the latest (and always for a dev build), with
/// the manager that installs it.
/// </summary>
internal sealed record UpdateCheck(UpdateManager? Manager, UpdateInfo? Update)
{
    public string? NewerVersion => Update?.TargetFullRelease.Version.ToString();
}

/// <summary>
/// Looks for a newer release of the installed app in the public releases repository, without a token, and installs it.
/// A dev build never looks: Velopack didn't install it, so it can't update it (docs/features/github-releases.md,
/// docs/features/public-releases.md). Beta releases count only when config.json turns them on
/// (docs/features/beta-releases.md).
/// </summary>
internal static class AppUpdates
{
    internal const string Repository = "https://github.com/AndersAppelt/family-planner-app";

    public static async Task<Result<UpdateCheck>> CheckAsync(string configPath) =>
        AppInstance.Current.Version == AppInstance.DevelopmentBuild
            ? new UpdateCheck(null, null)
            : Source(configPath) switch
            {
                Error error => error,
                GithubSource source => await CheckAsync(new UpdateManager(source)),
            };

    internal static Result<GithubSource> Source(string configPath) =>
        HostConfig.Betas(configPath) switch
        {
            Error error => error,
            bool betas => new GithubSource(Repository, accessToken: null, prerelease: betas),
        };

    internal static async Task<Result<UpdateCheck>> CheckAsync(UpdateManager manager)
    {
        try
        {
            return new UpdateCheck(manager, await manager.CheckForUpdatesAsync());
        }
        // No network, or GitHub refusing (such as its limit on reads without a token).
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return new Error("family.update_check_failed", $"Could not look for a new version on GitHub: {exception.Message}");
        }
    }

    /// <summary>
    /// Downloads the newer release and hands it to Velopack's updater, which waits for this process to end, replaces the
    /// app and opens it again without opening the browser (the admin page that asked reconnects). The caller stops the
    /// host next. Returns the new version.
    /// </summary>
    internal static async Task<Result<string>> DownloadAndApplyOnExitAsync(UpdateManager manager, UpdateInfo update, CancellationToken cancellationToken)
    {
        string version = update.TargetFullRelease.Version.ToString();
        try
        {
            await manager.DownloadUpdatesAsync(update, _ => { }, cancellationToken);
            manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: true, restart: true, [AppStart.NoBrowser]);
            return version;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException or ChecksumFailedException)
        {
            return new Error("family.update_failed", $"Could not update to version {version}: {exception.Message}");
        }
    }

    /// <summary>What the admin system's header says about a newer release, or null when there is nothing to say.</summary>
    internal static string? Notice(Result<UpdateCheck> check) => check switch
    {
        UpdateCheck { NewerVersion: string version } => $"Version {version} is available",
        UpdateCheck => null,
        Error error => error.Message,
    };

    /// <summary>What the header says once the Update button has done its part.</summary>
    internal static string InstallNotice(Result<string> installed) => installed switch
    {
        string version => $"Updating to version {version}. Reload this page in a moment, then reload the family server in your AI app.",
        Error error => error.Message,
    };
}
