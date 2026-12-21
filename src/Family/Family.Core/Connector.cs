namespace Family.Core;

/// <summary>Whether a connector's saved login still works, with a line to show the user.</summary>
public sealed record LoginStatus(bool LoginNeeded, string Message);

/// <summary>What a sync did: one line per part that synced, and an error per part that failed.</summary>
public sealed record SyncReport(IReadOnlyList<string> Lines, IReadOnlyList<Error> Errors);

/// <summary>A built-in connector to one of the family's apps, such as Aula or KampKlar.</summary>
public interface IConnector
{
    string Name { get; }

    /// <summary>Checks the saved login without a browser. An <see cref="Error"/> means something else went wrong.</summary>
    Task<Result<LoginStatus>> StatusAsync(CancellationToken cancellationToken);

    /// <summary>Opens a browser for the user to log in, waits, and saves the login. Returns a line to show the user.</summary>
    Task<Result<string>> LoginAsync(Action<string> progress, CancellationToken cancellationToken);
}

/// <summary>
/// Someone in one of the family's apps, or a calendar, that a family member can be linked to
/// (docs/features/member-links.md). <paramref name="Id"/> is what the app's items refer to them by.
/// </summary>
public sealed record AppPerson(string Id, string Name);

/// <summary>A connector that knows the people, or calendars, a family member can be linked to.</summary>
public interface IPeopleConnector : IConnector
{
    /// <summary>The people the app knows, by name.</summary>
    Task<Result<IReadOnlyList<AppPerson>>> PeopleAsync(CancellationToken cancellationToken);
}

/// <summary>A connector that keeps a local copy of the app's data in the family's database.</summary>
public interface ISyncingConnector : IConnector
{
    Task<Result<SyncReport>> SyncAsync(CancellationToken cancellationToken);
}
