using System.Text.Json;
using System.Text.RegularExpressions;
using Family.Core;

namespace Family.Host;

/// <summary>
/// A person in the family (docs/features/family-members.md). <paramref name="Colour"/> is <c>#RRGGBB</c> and marks the
/// member's events; <paramref name="Birthday"/> is null until the family fills it in.
/// </summary>
public sealed record FamilyMember(string Id, string Name, DateOnly? Birthday, DeviceRole Role, string Colour);

/// <summary>
/// The family's members, kept in a file in the data folder next to the paired devices. One instance per process, so
/// two pages changing members at once don't overwrite each other.
/// </summary>
public sealed partial class FamilyMembers(string membersPath)
{
    public const string FileName = "members.json";

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerOptions.Web) { WriteIndented = true };

    private readonly Lock _lock = new();

    /// <summary>The members, in the order they were added.</summary>
    public Result<FamilyMember[]> Members()
    {
        lock (_lock)
        {
            return Read();
        }
    }

    /// <summary>Adds a member and returns them with their new id.</summary>
    public Result<FamilyMember> Add(string name, DateOnly? birthday, DeviceRole role, string colour)
    {
        lock (_lock)
        {
            return Valid(new FamilyMember(Guid.NewGuid().ToString("N"), name, birthday, role, colour)) switch
            {
                Error error => error,
                FamilyMember member => Read() switch
                {
                    Error error => error,
                    FamilyMember[] members => Write([.. members, member]) switch
                    {
                        Error error => error,
                        FamilyMember[] => member,
                    },
                },
            };
        }
    }

    /// <summary>Replaces the member with <paramref name="member"/>'s id by it. Returns the members.</summary>
    public Result<FamilyMember[]> Change(FamilyMember member)
    {
        lock (_lock)
        {
            return Valid(member) switch
            {
                Error error => error,
                FamilyMember valid => Read() switch
                {
                    Error error => error,
                    FamilyMember[] members when members.All(existing => existing.Id != valid.Id) =>
                        new Error("family.unknown_member", "That member is no longer in the family."),
                    FamilyMember[] members => Write([.. members.Select(existing => existing.Id == valid.Id ? valid : existing)]),
                },
            };
        }
    }

    /// <summary>Removes a member. Returns the members left.</summary>
    public Result<FamilyMember[]> Remove(string id)
    {
        lock (_lock)
        {
            return Read() switch
            {
                Error error => error,
                FamilyMember[] members => Write([.. members.Where(member => member.Id != id)]),
            };
        }
    }

    private static Result<FamilyMember> Valid(FamilyMember member)
    {
        string name = member.Name.Trim();
        if (name.Length is 0 or > 60)
        {
            return new Error("family.invalid_member_name", "Give the member a name of at most 60 characters.");
        }

        if (!ColourPattern().IsMatch(member.Colour))
        {
            return new Error("family.invalid_member_colour", "The colour must be written as #RRGGBB.");
        }

        return member with { Name = name };
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColourPattern();

    private Result<FamilyMember[]> Read()
    {
        if (!File.Exists(membersPath))
        {
            return Array.Empty<FamilyMember>();
        }

        try
        {
            return JsonSerializer.Deserialize<FamilyMember[]>(File.ReadAllText(membersPath), JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Error("family.invalid_members", $"Could not read {membersPath}: {exception.Message}");
        }
    }

    private Result<FamilyMember[]> Write(FamilyMember[] members)
    {
        string temporaryPath = membersPath + ".tmp";
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(membersPath))!); // returns the folder
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(members, Indented));
            File.Move(temporaryPath, membersPath, overwrite: true); // in one step, so a reader never sees half a file
            return members;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("family.members_write_failed", $"Could not write {membersPath}: {exception.Message}");
        }
    }
}
