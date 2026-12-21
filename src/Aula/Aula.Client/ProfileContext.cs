namespace Aula.Client;

// Models for profiles.getProfileContext. Only the fields the app uses; Aula sends many more.

/// <summary>The logged-in user's context in a portal role, with the institutions they belong to.</summary>
public sealed record ProfileContext
{
    public required int Id { get; init; }
    public required string PortalRole { get; init; }

    /// <summary>The user's login id (a text id, not a number), which MinUddannelse takes as <c>sessionUUID</c>.</summary>
    public required string UserId { get; init; }

    /// <summary>The user's own profile, with their name.</summary>
    public required ProfileContextInstitutionProfile InstitutionProfile { get; init; }

    public required List<ProfileContextInstitution> Institutions { get; init; }
}

/// <summary>The logged-in user as a person: the profile id threads and posts name people by, and their name.</summary>
public sealed record ProfileContextInstitutionProfile
{
    public required int ProfileId { get; init; }
    public required string FullName { get; init; }
}

public sealed record ProfileContextInstitution
{
    /// <summary>The user's institution profile ID at this institution, which other endpoints take.</summary>
    public required int InstitutionProfileId { get; init; }
    public required string InstitutionCode { get; init; }
    public required string Name { get; init; }
    public required List<ProfileContextChild> Children { get; init; }
}

/// <summary>A child of the user at an institution.</summary>
public sealed record ProfileContextChild
{
    /// <summary>The child's institution profile ID, as in <see cref="Child.Id"/>.</summary>
    public required int Id { get; init; }

    /// <summary>The child's profile id, a different number from <see cref="Id"/>; threads and posts name children by it.</summary>
    public required int ProfileId { get; init; }

    public required string Name { get; init; }

    /// <summary>The child's login id (a text id, not a number), which MinUddannelse takes in <c>childFilter</c>.</summary>
    public required string UserId { get; init; }
}
