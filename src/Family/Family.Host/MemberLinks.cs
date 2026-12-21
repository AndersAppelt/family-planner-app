using System.Text.Json;
using Family.Core;

namespace Family.Host;

/// <summary>
/// A confirmed link between a family member and someone, or a calendar, in one of the family's apps
/// (docs/features/member-links.md). <paramref name="App"/> is the connector's name, <paramref name="AppId"/> the
/// <see cref="AppPerson.Id"/> the app's items refer to, and <paramref name="Name"/> the name as shown when confirmed.
/// </summary>
public sealed record MemberLink(string MemberId, string App, string AppId, string Name);

/// <summary>
/// The confirmed links, many to many: a member can have several, and one app person or calendar can be linked to
/// several members. Kept in a file in the data folder next to the members. One instance per process, so two pages
/// changing links at once don't overwrite each other.
/// </summary>
public sealed class MemberLinks(string linksPath)
{
    public const string FileName = "member-links.json";

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerOptions.Web) { WriteIndented = true };

    private readonly Lock _lock = new();

    /// <summary>Every confirmed link, in the order they were confirmed.</summary>
    public Result<MemberLink[]> Links()
    {
        lock (_lock)
        {
            return Read();
        }
    }

    /// <summary>
    /// Confirms <paramref name="link"/>. The same member, app and app id once more only updates the name shown.
    /// Returns the links.
    /// </summary>
    public Result<MemberLink[]> Link(MemberLink link)
    {
        if (new[] { link.MemberId, link.App, link.AppId, link.Name }.Any(string.IsNullOrWhiteSpace))
        {
            return new Error("family.invalid_link", "A link needs a member, an app, the app's id and a name.");
        }

        lock (_lock)
        {
            return Read() switch
            {
                Error error => error,
                MemberLink[] links when links.Any(existing => SameLink(existing, link)) =>
                    Write([.. links.Select(existing => SameLink(existing, link) ? link : existing)]),
                MemberLink[] links => Write([.. links, link]),
            };
        }
    }

    /// <summary>Removes one link; a link that isn't there is no error. Returns the links left.</summary>
    public Result<MemberLink[]> Unlink(string memberId, string app, string appId)
    {
        lock (_lock)
        {
            return Read() switch
            {
                Error error => error,
                MemberLink[] links => Write([.. links.Where(link => !(link.MemberId == memberId && link.App == app && link.AppId == appId))]),
            };
        }
    }

    /// <summary>Removes every link of the member <paramref name="memberId"/>, as when they leave the family. Returns the links left.</summary>
    public Result<MemberLink[]> UnlinkMember(string memberId)
    {
        lock (_lock)
        {
            return Read() switch
            {
                Error error => error,
                MemberLink[] links => Write([.. links.Where(link => link.MemberId != memberId)]),
            };
        }
    }

    private static bool SameLink(MemberLink first, MemberLink second) =>
        first.MemberId == second.MemberId && first.App == second.App && first.AppId == second.AppId;

    private Result<MemberLink[]> Read()
    {
        if (!File.Exists(linksPath))
        {
            return Array.Empty<MemberLink>();
        }

        try
        {
            return JsonSerializer.Deserialize<MemberLink[]>(File.ReadAllText(linksPath), JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Error("family.invalid_links", $"Could not read {linksPath}: {exception.Message}");
        }
    }

    private Result<MemberLink[]> Write(MemberLink[] links)
    {
        string temporaryPath = linksPath + ".tmp";
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(linksPath))!); // returns the folder
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(links, Indented));
            File.Move(temporaryPath, linksPath, overwrite: true); // in one step, so a reader never sees half a file
            return links;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("family.links_write_failed", $"Could not write {linksPath}: {exception.Message}");
        }
    }
}
