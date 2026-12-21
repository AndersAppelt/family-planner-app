using System.Text.Json;
using Family.Core;

namespace Aula.Sync;

/// <summary>Reads stored raw items back into the <c>Aula.Client</c> models, for processing.</summary>
internal static class RawItems
{
    public static Result<List<(string AulaId, T Value)>> Parse<T>(AulaStore store, string kind) where T : notnull =>
        store.Items(kind) switch
        {
            Error error => error,
            List<AulaItem> items => ParseAll<T>(items),
        };

    // The sync stored only items its models could read, so a failure here means the models changed since.
    private static Result<List<(string AulaId, T Value)>> ParseAll<T>(List<AulaItem> items) where T : notnull
    {
        List<(string AulaId, T Value)> values = [];
        foreach (AulaItem item in items)
        {
            try
            {
                T value = JsonSerializer.Deserialize<T>(item.Json, JsonSerializerOptions.Web)
                    ?? throw new JsonException("The item is null.");
                values.Add((item.AulaId, value));
            }
            catch (JsonException exception)
            {
                return new Error("process.unreadable_item", $"Could not read {item.Kind} {item.AulaId}: {exception.Message}");
            }
        }

        return values;
    }
}
