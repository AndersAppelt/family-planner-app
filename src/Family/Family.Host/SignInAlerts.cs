using Family.Core;

namespace Family.Host;

/// <summary>
/// The first producer of blocks (docs/features/workflows-mvp.md): an open alert for each connector that needs a sign-in,
/// closed again once a sync finds it signed in.
/// </summary>
public static class SignInAlerts
{
    public const string Workflow = "sign-in";

    public static Block[] From(IEnumerable<ConnectorStatus> states) =>
        [.. states.Where(status => status.State == ConnectorState.NeedsSignIn)
            .Select(status => new Block(Workflow, status.Name.ToLowerInvariant(), BlockType.Alert, BlockState.Open,
                BlockTexts.Get("NeedsSignIn", status.Name), BlockTexts.Get("SignInOnComputer")))];

    /// <summary>Saves the alerts for <paramref name="states"/> in the family's database file.</summary>
    public static Result<int> Write(string databasePath, IEnumerable<ConnectorStatus> states, TimeProvider timeProvider) =>
        BlockStore.Save(databasePath, Workflow, From(states), timeProvider);
}
