namespace Aula.Client;

// Models for messaging.getMessagesForThread. Only the fields the app uses; Aula sends many more.

/// <summary>One page of the messages in a thread.</summary>
public sealed record MessagesPage
{
    public required bool MoreMessagesExist { get; init; }
    public required List<ThreadMessage> Messages { get; init; }
}
