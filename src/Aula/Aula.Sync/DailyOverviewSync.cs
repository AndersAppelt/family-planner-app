using System.Globalization;
using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Stores today's daily overview for each child, one item per child per day (id "childId:yyyy-MM-dd").
/// Later runs on the same day update that day's item, so it keeps the day's latest state; earlier days stay as they were.
/// </summary>
public sealed class DailyOverviewSync(AulaClient client, AulaStore store, IReadOnlyList<int> childIds, TimeProvider? timeProvider = null)
{
    public const string Kind = "daily_overview";

    private const string Method = "presence.getDailyOverview";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<SyncCounts>> SyncAsync()
    {
        if (childIds.Count == 0)
        {
            return SyncCounts.None;
        }

        return await client.GetDailyOverviewJsonAsync(childIds) switch
        {
            Error error => error,
            JsonElement data => Save(data),
        };
    }

    private Result<SyncCounts> Save(JsonElement data) =>
        client.Deserialize<List<DailyOverview>>(data, Method) switch
        {
            Error error => error,
            // The model read succeeded, so data is a list in the same order as the typed one.
            List<DailyOverview> overviews => Save(overviews, data),
        };

    private Result<SyncCounts> Save(List<DailyOverview> overviews, JsonElement rawOverviews)
    {
        string today = _timeProvider.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        List<AulaItem> items = overviews.Zip(rawOverviews.EnumerateArray())
            .Select(pair => new AulaItem(Kind, $"{pair.First.InstitutionProfile.Id.ToString(CultureInfo.InvariantCulture)}:{today}", pair.Second.GetRawText()))
            .ToList();

        return store.UpsertAll(items) switch
        {
            Error error => error,
            List<UpsertOutcome> outcomes => SyncCounts.None.Add(outcomes),
        };
    }
}
