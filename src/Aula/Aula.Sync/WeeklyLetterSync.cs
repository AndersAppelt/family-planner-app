using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Stores each child's weekly letters from MinUddannelse for this week and next, one item per child per week
/// (id "uniLogin:2026-W49"). A run gets one widget token from Aula and makes one MinUddannelse request per week.
/// The user ids come from the guardian's profile context; the runner collects them.
/// </summary>
public sealed class WeeklyLetterSync(
    AulaClient aula, MinUddannelseClient minUddannelse, AulaStore store,
    string guardianUserId, IReadOnlyList<string> childUserIds, TimeProvider? timeProvider = null)
{
    public const string Kind = "weekly_letters";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<SyncCounts>> SyncAsync()
    {
        if (childUserIds.Count == 0)
        {
            return SyncCounts.None;
        }

        DateOnly today = DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);
        return await aula.GetAulaTokenAsync(MinUddannelseClient.WidgetId) switch
        {
            Error error => error,
            string token => await SyncWeekAsync(token, today, SyncCounts.None) switch
            {
                Error error => error,
                SyncCounts counts => await SyncWeekAsync(token, today.AddDays(7), counts),
            },
        };
    }

    private async Task<Result<SyncCounts>> SyncWeekAsync(string token, DateOnly day, SyncCounts counts) =>
        await minUddannelse.GetWeeklyLettersJsonAsync(token, guardianUserId, childUserIds, day) switch
        {
            Error error => error,
            JsonElement data => Save(data, MinUddannelseClient.WeekOf(day), counts),
        };

    private Result<SyncCounts> Save(JsonElement data, string week, SyncCounts counts) =>
        minUddannelse.Deserialize(data) switch
        {
            Error error => error,
            // The model read succeeded, so "personer" is there and in the same order as the typed list.
            WeeklyLetters letters => Save(letters, data.GetProperty("personer"), week, counts),
        };

    private Result<SyncCounts> Save(WeeklyLetters letters, JsonElement rawChildren, string week, SyncCounts counts)
    {
        List<AulaItem> items = letters.Children.Zip(rawChildren.EnumerateArray())
            .Select(pair => new AulaItem(Kind, $"{pair.First.UniLogin}:{week}", pair.Second.GetRawText()))
            .ToList();

        return store.UpsertAll(items) switch
        {
            Error error => error,
            List<UpsertOutcome> outcomes => counts.Add(outcomes),
        };
    }
}
