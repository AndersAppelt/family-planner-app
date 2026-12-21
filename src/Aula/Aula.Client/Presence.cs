namespace Aula.Client;

// Models for presence.getDailyOverview. Only the fields the app uses; Aula sends many more.
// The response data is a list with one overview per child.

/// <summary>Today's presence for one child: whether they are checked in, and the planned and actual times.</summary>
public sealed record DailyOverview
{
    public required DailyOverviewProfile InstitutionProfile { get; init; }
    public required int Status { get; init; }
}

/// <summary>The child the overview is for.</summary>
public sealed record DailyOverviewProfile
{
    public required int Id { get; init; }
}
