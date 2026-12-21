using System.Net;
using System.Text.Json;
using Family.Core;

namespace KampKlar.Client;

/// <summary>A cookie from mit.dbu.dk. <see cref="Expires"/> is in Unix seconds; -1 means it ends with the browser session.</summary>
public sealed record SessionCookie(string Name, string Value, string Domain, string Path, double Expires, bool Secure, bool HttpOnly)
{
    internal static SessionCookie FromNet(Cookie cookie) =>
        new(cookie.Name, cookie.Value, cookie.Domain, cookie.Path,
            cookie.Expires == DateTime.MinValue ? -1 : new DateTimeOffset(cookie.Expires.ToUniversalTime()).ToUnixTimeSeconds(),
            cookie.Secure, cookie.HttpOnly);

    internal Cookie ToNet()
    {
        Cookie cookie = new(Name, Value, string.IsNullOrEmpty(Path) ? "/" : Path, Domain) { Secure = Secure, HttpOnly = HttpOnly };
        if (Expires > 0)
        {
            cookie.Expires = DateTimeOffset.FromUnixTimeSeconds((long)Expires).UtcDateTime;
        }

        return cookie;
    }
}

/// <summary>A Mit DBU login. <see cref="LoggedInAt"/> is when the user logged in, to learn how long a session lives.</summary>
public sealed record KampKlarSession(DateTimeOffset LoggedInAt, List<SessionCookie> Cookies);

/// <summary>
/// Keeps the session as a JSON file readable by the user only. Anyone with the file is logged in to the children's
/// football until the session ends; it never holds the password.
/// </summary>
public sealed class SessionStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public string Path => path;

    public Result<KampKlarSession> Load()
    {
        if (!File.Exists(path))
        {
            return new Error("kampklar.no_session", $"No saved KampKlar session in {path}. Run login first.");
        }

        try
        {
            return JsonSerializer.Deserialize<KampKlarSession>(File.ReadAllText(path), JsonOptions) is KampKlarSession session
                ? session
                : new Error("kampklar.no_session", $"The saved KampKlar session in {path} is empty. Run login again.");
        }
        catch (JsonException exception)
        {
            return new Error("kampklar.no_session", $"The saved KampKlar session in {path} can't be read ({exception.Message}). Run login again.");
        }
    }

    public Result<KampKlarSession> Save(KampKlarSession session)
    {
        try
        {
            // Created readable by the user only, before the cookies are written into it.
            using (FileStream file = OperatingSystem.IsWindows()
                ? new FileStream(path, FileMode.Create)
                : new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.Create,
                    Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                }))
            {
                JsonSerializer.Serialize(file, session, JsonOptions);
            }

            return session;
        }
        catch (IOException exception)
        {
            return new Error("kampklar.session_not_saved", $"Could not save the KampKlar session to {path}: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            return new Error("kampklar.session_not_saved", $"Could not save the KampKlar session to {path}: {exception.Message}");
        }
    }
}
