namespace Aula.Client;

// Models for messaging.getThreads. Only the fields the app uses; Aula sends many more.

/// <summary>One page of message threads, newest first.</summary>
public sealed record ThreadsPage
{
    public required int Page { get; init; }
    public required bool MoreMessagesExist { get; init; }
    public required List<MessageThread> Threads { get; init; }
}

public sealed record MessageThread
{
    public required int Id { get; init; }
    public required string Subject { get; init; }
    public required bool Read { get; init; }

    /// <summary>Sensitive threads should only be read in Aula itself.</summary>
    public required bool Sensitive { get; init; }
    public required ThreadMessage LatestMessage { get; init; }

    /// <summary>The children the thread is about; empty when it is about none of them.</summary>
    public required List<ThreadChild> RegardingChildren { get; init; }
}

public sealed record ThreadChild
{
    public required int ProfileId { get; init; }
    public required string DisplayName { get; init; }
}

public sealed record ThreadMessage
{
    public required string Id { get; init; }
    public required DateTimeOffset SendDateTime { get; init; }
    /// <summary>Null on system messages (recipients added or removed, system replies).</summary>
    public required MessageText? Text { get; init; }

    /// <summary>
    /// Null on system messages (recipients added or removed, system replies), and Aula leaves it out of a thread's
    /// latest message.
    /// </summary>
    public MessageSender? Sender { get; init; }

    /// <summary>Null when the message has none, and Aula leaves it out of a thread's latest message.</summary>
    public List<Attachment>? Attachments { get; init; }
}

public sealed record MessageSender
{
    public required string FullName { get; init; }
}

public sealed record MessageText
{
    public required string Html { get; init; }
}
