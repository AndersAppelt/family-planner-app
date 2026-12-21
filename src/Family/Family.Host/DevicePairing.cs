using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Family.Core;

namespace Family.Host;

/// <summary>
/// What a family member, or a shared device, may do (docs/features/admin-and-companion.md,
/// docs/features/family-members.md).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DeviceRole>))]
public enum DeviceRole
{
    Parent,
    Child,
}

/// <summary>
/// A device paired with the family host; only a hash of its cookie is kept. A device that belongs to a member
/// (<paramref name="MemberId"/>) gets that member's role; a shared one, with no member, has <paramref name="Role"/>.
/// Devices paired before members existed have no member in the file and stay shared with the role they had, and those
/// paired before roles existed are a parent's.
/// </summary>
public sealed record PairedDevice(string Id, string Name, DateTimeOffset PairedAt, string TokenHash, DeviceRole Role = DeviceRole.Parent, string? MemberId = null);

/// <summary>
/// The code another device enters to pair, shown on the Mac, and whose the device will be: the member's, or shared
/// with <paramref name="Role"/> when <paramref name="MemberId"/> is null.
/// </summary>
public sealed record PairingCode(string Code, DateTimeOffset ExpiresAt, DeviceRole Role, string? MemberId = null);

/// <summary>
/// Pairs other devices with the family host. The Mac shows a 6-digit code that lasts 10 minutes and works once; five
/// wrong tries discard it. A device that enters it gets a token for its cookie. The paired devices are kept in a file
/// in the data folder, with a hash of each token, so a copy of the file signs nobody in. One instance per process: the
/// code lives in memory.
/// </summary>
public sealed class DevicePairing(string devicesPath, TimeProvider time, FamilyMembers members)
{
    public const string FileName = "devices.json";

    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    private const int AllowedWrongTries = 5;

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerOptions.Web) { WriteIndented = true };

    private readonly Lock _lock = new();

    private PairingCode? _code;

    private int _wrongTries;

    /// <summary>
    /// A new code, replacing the one before, for a device of the member <paramref name="memberId"/>, or for a shared
    /// device with <paramref name="role"/> when it is null.
    /// </summary>
    public PairingCode NewCode(DeviceRole role, string? memberId = null)
    {
        lock (_lock)
        {
            _code = new PairingCode(RandomNumberGenerator.GetInt32(1_000_000).ToString("D6"), time.GetUtcNow() + CodeLifetime, role, memberId);
            _wrongTries = 0;
            return _code;
        }
    }

    /// <summary>The code to show, or null when there is none or it has expired or been used.</summary>
    public PairingCode? CurrentCode()
    {
        lock (_lock)
        {
            return Current();
        }
    }

    /// <summary>
    /// Pairs a device named <paramref name="name"/> when <paramref name="code"/> is the current code, and returns the
    /// token for its cookie. The code then can't be used again.
    /// </summary>
    public Result<string> Pair(string code, string name)
    {
        string trimmedName = name.Trim();
        if (trimmedName.Length is 0 or > 60)
        {
            return new Error("family.invalid_device_name", "Give the device a name of at most 60 characters.");
        }

        lock (_lock)
        {
            if (Current() is not PairingCode current)
            {
                return new Error("family.no_pairing_code", "There is no pairing code. Show a new one on the Mac.");
            }

            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code.Trim()), Encoding.UTF8.GetBytes(current.Code)))
            {
                _wrongTries++;
                if (_wrongTries >= AllowedWrongTries)
                {
                    _code = null; // guessing stops here: the Mac must show a new code
                }

                return new Error("family.wrong_pairing_code", "That is not the code the Mac shows.");
            }

            string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            PairedDevice device = new(Guid.NewGuid().ToString("N"), trimmedName, time.GetUtcNow(), Hash(token), current.Role, current.MemberId);
            return Read() switch
            {
                Error error => error,
                PairedDevice[] devices => Write([.. devices, device]) switch
                {
                    Error error => error,
                    PairedDevice[] => UseCode(token),
                },
            };
        }
    }

    /// <summary>
    /// The role of the paired device <paramref name="token"/>, from a cookie, belongs to: its member's, or its own when
    /// shared. Null when there is no such device, or its member is gone or can't be read.
    /// </summary>
    public DeviceRole? RoleOf(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        byte[] hash = Encoding.UTF8.GetBytes(Hash(token));
        // shortcut: reads the file on every request; cache it if the family pairs more than a handful of devices.
        return Read() switch
        {
            PairedDevice[] devices => devices.FirstOrDefault(device => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(device.TokenHash), hash)) switch
            {
                null => null,
                { MemberId: null } shared => shared.Role,
                { MemberId: string memberId } => RoleOfMember(memberId),
            },
            Error => null, // an unreadable file signs nobody in
        };
    }

    private DeviceRole? RoleOfMember(string memberId) => members.Members() switch
    {
        FamilyMember[] all => all.FirstOrDefault(member => member.Id == memberId)?.Role,
        Error => null, // an unreadable members file signs their devices out, never in with a guessed role
    };

    /// <summary>The paired devices, oldest first.</summary>
    public Result<PairedDevice[]> Devices()
    {
        lock (_lock)
        {
            return Read();
        }
    }

    /// <summary>Removes a device, so its cookie no longer signs in. Returns the devices left.</summary>
    public Result<PairedDevice[]> Remove(string id)
    {
        lock (_lock)
        {
            return Read() switch
            {
                Error error => error,
                PairedDevice[] devices => Write([.. devices.Where(device => device.Id != id)]),
            };
        }
    }

    /// <summary>
    /// Gives a device to the member <paramref name="memberId"/>, or shares it with <paramref name="role"/> when it is
    /// null, from its next request on. Returns the devices.
    /// </summary>
    public Result<PairedDevice[]> SetOwner(string id, DeviceRole role, string? memberId)
    {
        lock (_lock)
        {
            return Read() switch
            {
                Error error => error,
                PairedDevice[] devices => Write([.. devices.Select(device => device.Id == id ? device with { Role = role, MemberId = memberId } : device)]),
            };
        }
    }

    /// <summary>Removes the devices that belong to the member <paramref name="memberId"/>. Returns the devices left.</summary>
    public Result<PairedDevice[]> RemoveDevicesOf(string memberId)
    {
        lock (_lock)
        {
            return Read() switch
            {
                Error error => error,
                PairedDevice[] devices => Write([.. devices.Where(device => device.MemberId != memberId)]),
            };
        }
    }

    private PairingCode? Current() => _code is not null && time.GetUtcNow() < _code.ExpiresAt ? _code : null;

    private string UseCode(string token)
    {
        _code = null;
        return token;
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private Result<PairedDevice[]> Read()
    {
        if (!File.Exists(devicesPath))
        {
            return Array.Empty<PairedDevice>();
        }

        try
        {
            return JsonSerializer.Deserialize<PairedDevice[]>(File.ReadAllText(devicesPath), JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Error("family.invalid_devices", $"Could not read {devicesPath}: {exception.Message}");
        }
    }

    private Result<PairedDevice[]> Write(PairedDevice[] devices)
    {
        string temporaryPath = devicesPath + ".tmp";
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(devicesPath))!); // returns the folder
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(devices, Indented));
            File.Move(temporaryPath, devicesPath, overwrite: true); // in one step, so a request never reads half a file
            return devices;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("family.devices_write_failed", $"Could not write {devicesPath}: {exception.Message}");
        }
    }
}
