using System.Globalization;
using Family.Core;
using Outlook.Client;

namespace Family.Host;

/// <summary>
/// The family app's sync. It reads each connector's state and syncs the ones that are signed in and keep a local copy;
/// the others keep their state, such as Needs sign-in. It never signs in, so no browser opens: the family starts a
/// sign-in themselves, through <see cref="SignInAsync"/>. It remembers each connector's last successful sync in memory,
/// for as long as the app runs. One operation at a time: a second sync is refused while one runs, and a sync skips a
/// connector that is being signed in to. One instance is shared by the host's schedule (<see cref="RunScheduleAsync(CancellationToken)"/>)
/// and every open page, which learn of each sync through <see cref="SyncStarted"/> and <see cref="Synced"/>. With
/// <paramref name="mcpEndpoint"/>, the host's own family MCP server, workflows that act on their own call their tools there.
/// </summary>
public sealed class AppSync(string configPath, IConnector[] connectors, TimeProvider timeProvider, Uri? mcpEndpoint = null)
{
    /// <summary>How often the app syncs while it runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    /// <summary>How often the schedule checks whether a sync is due.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();

    private readonly Dictionary<string, DateTimeOffset> _lastSynced = [];

    private readonly HashSet<string> _signingIn = [];

    private DateTimeOffset? _lastRun;

    private bool _isSyncing;

    /// <summary>The config.json the connectors are turned on and off in.</summary>
    public string ConfigPath => configPath;

    public IConnector[] Connectors => connectors;

    /// <summary>The family's database file, next to config.json in the data folder.</summary>
    public string DatabasePath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "family.db");

    /// <summary>A sync started, by the schedule or by someone's Sync now. Raised on the thread that started it.</summary>
    public event Action? SyncStarted;

    /// <summary>A sync ended, with what <see cref="SyncAsync"/> returned. Raised on the thread that ran it.</summary>
    public event Action<Result<ConnectorStatus[]>>? Synced;

    public bool IsSyncing
    {
        get
        {
            lock (_gate)
            {
                return _isSyncing;
            }
        }
    }

    /// <summary>When the next scheduled sync is due; null before the first one.</summary>
    public DateTimeOffset? NextSync
    {
        get
        {
            lock (_gate)
            {
                return _lastRun + Interval;
            }
        }
    }

    /// <summary>True when the app should sync now: it never has, or the last sync started an interval ago.</summary>
    public bool IsDue => NextSync is not DateTimeOffset next || timeProvider.GetUtcNow() >= next;

    /// <summary>Each connector's state, as <see cref="ConnectorStates"/> reads it, with its last successful sync.</summary>
    public async Task<Result<ConnectorStatus[]>> ReadAsync(CancellationToken cancellationToken) =>
        await ConnectorStates.ReadAsync(configPath, connectors, cancellationToken) switch
        {
            Error error => error,
            ConnectorStatus[] states => states.Select(state => state with { LastSynced = LastSynced(state.Name) }).ToArray(),
        };

    public async Task<Result<ConnectorStatus[]>> SyncAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_isSyncing)
            {
                return new Error("family.sync_running", "A sync is already running.");
            }

            (_isSyncing, _lastRun) = (true, timeProvider.GetUtcNow());
        }

        SyncStarted?.Invoke();
        Result<ConnectorStatus[]> result;
        try
        {
            result = await ConnectorStates.ReadAsync(configPath, connectors, cancellationToken) switch
            {
                Error error => error,
                ConnectorStatus[] states => await SyncAllAsync(states, cancellationToken),
            };
        }
        finally
        {
            lock (_gate)
            {
                _isSyncing = false;
            }
        }

        await RunWorkflowsAsync(result, cancellationToken);
        Synced?.Invoke(result);
        return result;
    }

    /// <summary>
    /// Syncs now, then whenever a sync is due (every <see cref="Interval"/>), checking every <see cref="CheckInterval"/>,
    /// until <paramref name="cancellationToken"/> stops it. Results go to <see cref="Synced"/>.
    /// </summary>
    public async Task RunScheduleAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(CheckInterval, timeProvider);
        await RunScheduleAsync(timer.WaitForNextTickAsync, cancellationToken);
    }

    /// <summary>The schedule, with <paramref name="nextCheck"/> waiting for each check, so a test can step the clock.</summary>
    internal async Task RunScheduleAsync(Func<CancellationToken, ValueTask<bool>> nextCheck, CancellationToken cancellationToken)
    {
        try
        {
            do
            {
                if (IsDue)
                {
                    _ = await SyncAsync(cancellationToken); // reported through Synced
                }
            }
            while (await nextCheck(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // the host is stopping
        }
    }

    /// <summary>Runs a sign-in to one connector, which a sync skips until it ends.</summary>
    public async Task<Result<string>> SignInAsync(string name, Func<CancellationToken, Task<Result<string>>> signIn, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _ = _signingIn.Add(name); // a second sign-in to the same connector is not offered
        }

        try
        {
            return await signIn(cancellationToken);
        }
        finally
        {
            lock (_gate)
            {
                _ = _signingIn.Remove(name); // it was added above
            }
        }
    }

    // The MVP's workflows (docs/features/workflows-mvp.md), before Synced, so pages that re-read the blocks then see
    // this sync's.
    private async Task RunWorkflowsAsync(Result<ConnectorStatus[]> result, CancellationToken cancellationToken)
    {
        switch (result)
        {
            case ConnectorStatus[] states:
                // The blocks are written in the family's language; an async method's culture ends with it.
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(
                    HostConfig.Language(configPath) switch
                    {
                        string language => language,
                        Error => HostConfig.Languages[0], // an invalid config.json shows on the admin screen
                    });
                // best effort: Today keeps the last alerts, and the header still names the connector
                _ = SignInAlerts.Write(DatabasePath, states, timeProvider);
                // best effort: Today keeps the last items, and KampKlar's tools still list what needs an answer
                _ = KampKlarNeedsAnswer.Write(DatabasePath, states, timeProvider);
                // best effort: Today keeps the last proposals, and the next sync tries again
                _ = await KampKlarMissingFromCalendar.WriteAsync(DatabasePath, states, ReadAssistantCalendarAsync,
                    Approver(KampKlarMissingFromCalendar.Workflow), timeProvider, cancellationToken);
                break;
            case Error:
                break; // the states weren't read, so the blocks stay as they were
        }
    }

    // Null, so the workflow only proposes, when it is set to propose, config.json can't be read or there's no endpoint.
    private Func<Block, BlockAction, CancellationToken, Task<Result<string>>>? Approver(string workflow) =>
        (mcpEndpoint, HostConfig.Acts(configPath, workflow), HostConfig.McpToken(configPath)) switch
        {
            (Uri endpoint, true, string token) => (block, action, cancellationToken) =>
                BlockActions.ApproveAsync(DatabasePath, endpoint, token, block, action, timeProvider, cancellationToken),
            (null, _, _) or (_, false, _) or (_, Error, _) or (_, _, Error) => null,
        };

    private Task<Result<List<CalendarEvent>>> ReadAssistantCalendarAsync(DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken) =>
        connectors.OfType<OutlookConnector>().FirstOrDefault() is OutlookConnector outlook
            ? outlook.AssistantEventsAsync(start, end, cancellationToken)
            : Task.FromResult<Result<List<CalendarEvent>>>(new Error("family.no_outlook", "The host has no Outlook connector."));

    private async Task<ConnectorStatus[]> SyncAllAsync(ConnectorStatus[] states, CancellationToken cancellationToken)
    {
        // ReadAsync keeps the connectors' order, so states[index] belongs to connectors[index].
        ConnectorStatus[] synced = new ConnectorStatus[states.Length];
        for (int index = 0; index < states.Length; index++)
        {
            synced[index] = await SyncOneAsync(connectors[index], states[index], cancellationToken);
        }

        return synced;
    }

    private async Task<ConnectorStatus> SyncOneAsync(IConnector connector, ConnectorStatus state, CancellationToken cancellationToken)
    {
        if (state.State == ConnectorState.Ready && connector is ISyncingConnector syncing && !IsSigningIn(state.Name))
        {
            return Recorded(state, await syncing.SyncAsync(cancellationToken));
        }

        return state with { LastSynced = LastSynced(state.Name) };
    }

    private ConnectorStatus Recorded(ConnectorStatus state, Result<SyncReport> result) => result switch
    {
        Error error => Failed(state, error.Message),
        SyncReport { Errors.Count: > 0 } report => Failed(state, string.Join(" ", report.Errors.Select(error => error.Message))),
        SyncReport => Succeeded(state),
    };

    private ConnectorStatus Failed(ConnectorStatus state, string message) =>
        state with { State = ConnectorState.Failed, Message = message, LastSynced = LastSynced(state.Name) };

    private ConnectorStatus Succeeded(ConnectorStatus state)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            _lastSynced[state.Name] = now;
        }

        return state with { Message = "Synced.", LastSynced = now };
    }

    private bool IsSigningIn(string name)
    {
        lock (_gate)
        {
            return _signingIn.Contains(name);
        }
    }

    private DateTimeOffset? LastSynced(string name)
    {
        lock (_gate)
        {
            return _lastSynced.TryGetValue(name, out DateTimeOffset lastSynced) ? lastSynced : null;
        }
    }
}
