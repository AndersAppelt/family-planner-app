namespace Family.Core;

/// <summary>An expected failure: a stable machine-readable code and a message for logs or the user.</summary>
public sealed record Error(string Code, string Message);

/// <summary>
/// Either a value or an <see cref="Error"/>. Return either one directly; callers handle both with an exhaustive switch:
/// <code>
/// string text = result switch
/// {
///     Profile profile => profile.Name,
///     Error error => error.Message,
/// };
/// </code>
/// </summary>
public union Result<T>(T, Error);
