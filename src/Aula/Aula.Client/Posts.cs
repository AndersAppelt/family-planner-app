namespace Aula.Client;

// Models for posts.getAllPosts. Only the fields the app uses; Aula sends many more.

/// <summary>One page of posts, newest first.</summary>
public sealed record PostsPage
{
    public required bool HasMorePosts { get; init; }
    public required List<Post> Posts { get; init; }
}

/// <summary>A post on the school's or group's wall, such as a newsletter or an announcement.</summary>
public sealed record Post
{
    public required int Id { get; init; }
    public required string Title { get; init; }
    public required PostContent Content { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required PostProfile OwnerProfile { get; init; }

    /// <summary>The profiles the post is about; the children have <see cref="PostProfile.Role"/> "child".</summary>
    public required List<PostProfile> RelatedProfiles { get; init; }

    public required List<Attachment> Attachments { get; init; }
}

public sealed record PostProfile
{
    public required int ProfileId { get; init; }
    public required string FullName { get; init; }
    public required string Role { get; init; }
}

public sealed record PostContent
{
    public required string Html { get; init; }
}
