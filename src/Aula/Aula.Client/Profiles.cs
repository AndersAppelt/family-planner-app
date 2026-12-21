namespace Aula.Client;

// Models for profiles.getProfilesByLogin. Only the fields the app uses; Aula sends many more.

/// <summary>The data of a profiles.getProfilesByLogin response.</summary>
public sealed record ProfilesByLogin
{
    public required List<Profile> Profiles { get; init; }
}

/// <summary>A logged-in user's profile, such as the parent's guardian profile.</summary>
public sealed record Profile
{
    public required int ProfileId { get; init; }
    public required string DisplayName { get; init; }
    public required List<Child> Children { get; init; }
}

public sealed record Child
{
    /// <summary>The child's institution profile ID, which other endpoints take.</summary>
    public required int Id { get; init; }
    public required string Name { get; init; }
    public required InstitutionProfile InstitutionProfile { get; init; }
}

public sealed record InstitutionProfile
{
    public required string InstitutionCode { get; init; }
    public required string InstitutionName { get; init; }
}
