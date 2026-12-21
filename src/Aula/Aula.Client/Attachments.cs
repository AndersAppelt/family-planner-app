namespace Aula.Client;

// Models for the attachments on messages and posts. Only the fields the app uses; Aula sends many more.

/// <summary>
/// A file, photo or video attached to a message or post. Only a file attachment has <see cref="File"/>; Aula's
/// gallery photos and videos come as media instead.
/// </summary>
public sealed record Attachment
{
    public required long Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Null on photos, videos and links.</summary>
    public required AttachmentFile? File { get; init; }
}

/// <summary>
/// The stored file behind an attachment. <see cref="Url"/> is a signed download link that expires, so download it
/// soon after the message or post was fetched.
/// </summary>
public sealed record AttachmentFile
{
    public required long Id { get; init; }
    public required string Name { get; init; }
    public required Uri Url { get; init; }
}
