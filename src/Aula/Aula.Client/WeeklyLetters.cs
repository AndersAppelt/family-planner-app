using System.Text.Json.Serialization;

namespace Aula.Client;

// Models for MinUddannelse's ugebrev (weekly letters). MinUddannelse names its fields in Danish; the models use English
// names and map them. Only the fields the app uses; MinUddannelse sends a few more.

/// <summary>One week's letters for the requested children.</summary>
public sealed record WeeklyLetters
{
    [JsonPropertyName("personer")]
    public required List<WeeklyLetterChild> Children { get; init; }
}

public sealed record WeeklyLetterChild
{
    /// <summary>MinUddannelse's own id for the child.</summary>
    public required int Id { get; init; }

    [JsonPropertyName("navn")]
    public required string Name { get; init; }

    [JsonPropertyName("uniLogin")]
    public required string UniLogin { get; init; }

    [JsonPropertyName("institutioner")]
    public required List<WeeklyLetterInstitution> Institutions { get; init; }
}

public sealed record WeeklyLetterInstitution
{
    [JsonPropertyName("kode")]
    public required int Code { get; init; }

    [JsonPropertyName("navn")]
    public required string Name { get; init; }

    [JsonPropertyName("ugebreve")]
    public required List<WeeklyLetter> Letters { get; init; }
}

/// <summary>A letter to the parents of a class or group about the week: plans, homework, things to bring.</summary>
public sealed record WeeklyLetter
{
    [JsonPropertyName("uge")]
    public required int Week { get; init; }

    [JsonPropertyName("tilknytningId")]
    public required int GroupId { get; init; }

    /// <summary>The class or group the letter is for, such as "3.A".</summary>
    [JsonPropertyName("tilknytningNavn")]
    public required string GroupName { get; init; }

    /// <summary>The letter itself, as HTML.</summary>
    [JsonPropertyName("indhold")]
    public required string Html { get; init; }
}
