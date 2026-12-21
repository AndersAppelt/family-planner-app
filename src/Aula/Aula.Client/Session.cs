using System.Text.Json;
using Cookie = System.Net.Cookie;

namespace Aula.Client;

public sealed record SavedCookie(string Name, string Value, string Domain, string Path, double Expires, bool Secure, bool HttpOnly)
{
    public static SavedCookie FromNet(Cookie cookie) =>
        new(cookie.Name, cookie.Value, cookie.Domain, cookie.Path,
            cookie.Expires == DateTime.MinValue ? -1 : new DateTimeOffset(cookie.Expires.ToUniversalTime()).ToUnixTimeSeconds(),
            cookie.Secure, cookie.HttpOnly);

    public Cookie ToNetCookie()
    {
        Cookie cookie = new(Name, Value, string.IsNullOrEmpty(Path) ? "/" : Path, Domain)
        {
            Secure = Secure,
            HttpOnly = HttpOnly,
        };
        if (Expires > 0)
        {
            cookie.Expires = DateTimeOffset.FromUnixTimeSeconds((long)Expires).UtcDateTime;
        }

        return cookie;
    }
}

/// <summary>LoggedInAt is the time of the MitID login - used to measure how long a session lives.</summary>
public sealed record SavedSession(DateTimeOffset LoggedInAt, DateTimeOffset SavedAt, int? ApiVersion, List<SavedCookie> Cookies);

/// <summary>
/// POC only: stores the session as a plain JSON file (readable by your user only).
/// Anyone with this file is logged in to your Aula until the session expires.
/// A real version should keep it in the macOS Keychain.
/// </summary>
public sealed class SessionStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SavedSession? Load()
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try { return JsonSerializer.Deserialize<SavedSession>(File.ReadAllText(path), JsonOptions); }
        catch (JsonException) { return null; }
    }

    public void Save(SavedSession session)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(session, JsonOptions));
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
            catch (IOException) { }
        }
    }
}
