using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Family.Core;

namespace Aula.Client;

/// <summary>
/// Reads the weekly letters (ugebreve) from MinUddannelse, the supplier behind Aula's widget 0029, with a token from
/// <see cref="AulaClient.GetAulaTokenAsync"/>. Unofficial like Aula's API: the request shape comes from community
/// integrations. Unlike Aula, MinUddannelse answers with the data itself, without a <c>{ status, data }</c> envelope.
/// </summary>
public sealed class MinUddannelseClient : IDisposable
{
    /// <summary>The Aula widget whose token MinUddannelse accepts.</summary>
    public const string WidgetId = "0029";

    private const string ApiRoot = "https://api.minuddannelse.net/aula/";
    private const string Method = "ugebrev";

    private readonly HttpClient _httpClient;
    private readonly JsonSerializerOptions _serializerOptions;

    /// <param name="serializerOptions">How responses are read into models. Defaults to the lenient
    /// <see cref="JsonSerializerOptions.Web"/>; structure tests pass strict options.</param>
    /// <param name="requestGap">Minimum time between the starts of two requests. Defaults to <see cref="AulaClient.DefaultRequestGap"/>.</param>
    public MinUddannelseClient(JsonSerializerOptions? serializerOptions = null, TimeSpan? requestGap = null)
        : this(new SocketsHttpHandler(), serializerOptions, requestGap ?? AulaClient.DefaultRequestGap)
    {
    }

    // Tests pass a fake handler instead of talking to MinUddannelse, and no gap.
    internal MinUddannelseClient(HttpMessageHandler handler, JsonSerializerOptions? serializerOptions = null, TimeSpan requestGap = default)
    {
        _serializerOptions = serializerOptions ?? JsonSerializerOptions.Web;
        _httpClient = new(new ThrottleHandler(requestGap, handler)) { Timeout = TimeSpan.FromSeconds(30) };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Macintosh) AulaPoc/0.1");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    /// <summary>The ISO week MinUddannelse names weeks by, such as "2026-W49".</summary>
    public static string WeekOf(DateOnly day)
    {
        DateTime date = day.ToDateTime(TimeOnly.MinValue);
        return string.Create(CultureInfo.InvariantCulture, $"{ISOWeek.GetYear(date)}-W{ISOWeek.GetWeekOfYear(date):00}");
    }

    /// <summary>
    /// The letters for the week that <paramref name="day"/> falls in, for the given children.
    /// The user ids come from <see cref="ProfileContext.UserId"/> and <see cref="ProfileContextChild.UserId"/>.
    /// </summary>
    public async Task<Result<WeeklyLetters>> GetWeeklyLettersAsync(
        string token, string guardianUserId, IReadOnlyList<string> childUserIds, DateOnly day) =>
        await GetWeeklyLettersJsonAsync(token, guardianUserId, childUserIds, day) switch
        {
            Error error => error,
            JsonElement data => Deserialize(data),
        };

    /// <summary>The raw JSON of <see cref="GetWeeklyLettersAsync"/>, for storing letters as MinUddannelse sent them.</summary>
    public async Task<Result<JsonElement>> GetWeeklyLettersJsonAsync(
        string token, string guardianUserId, IReadOnlyList<string> childUserIds, DateOnly day)
    {
        string url = $"{ApiRoot}{Method}?assuranceLevel=2"
                     + $"&childFilter={Uri.EscapeDataString(string.Join(",", childUserIds))}"
                     + $"&currentWeekNumber={WeekOf(day)}&isMobileApp=false&placement=narrow"
                     + $"&sessionUUID={Uri.EscapeDataString(guardianUserId)}&userProfile=guardian";
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            if ((int)response.StatusCode != 200)
            {
                return new Error("minuddannelse.http_error", $"{Method}: HTTP {(int)response.StatusCode}. {Shorten(body)}");
            }

            return Parse(body);
        }
        catch (HttpRequestException exception)
        {
            return new Error("minuddannelse.network", $"{Method}: could not reach MinUddannelse: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            return new Error("minuddannelse.network", $"{Method}: MinUddannelse did not answer in time.");
        }
    }

    public void Dispose() => _httpClient.Dispose();

    private static Result<JsonElement> Parse(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.Clone()
                : new Error("minuddannelse.unexpected_response", $"{Method}: expected a JSON object. {Shorten(body)}");
        }
        catch (JsonException)
        {
            return new Error("minuddannelse.unexpected_response", $"{Method}: the response is not JSON. {Shorten(body)}");
        }
    }

    /// <summary>Reads a raw <see cref="GetWeeklyLettersJsonAsync"/> response into the models, with this client's options.</summary>
    // A missing required field, a changed type or (with strict options) an unexpected null means MinUddannelse changed.
    public Result<WeeklyLetters> Deserialize(JsonElement data)
    {
        try
        {
            return data.Deserialize<WeeklyLetters>(_serializerOptions) switch
            {
                WeeklyLetters letters => letters,
                null => new Error("minuddannelse.unexpected_response", $"{Method}: the response is null."),
            };
        }
        catch (JsonException exception)
        {
            return new Error("minuddannelse.unexpected_response", $"{Method}: the response does not match {nameof(WeeklyLetters)}. {exception.Message}");
        }
    }

    private static string Shorten(string text) => text.Length > 300 ? text[..300] + "..." : text;
}
