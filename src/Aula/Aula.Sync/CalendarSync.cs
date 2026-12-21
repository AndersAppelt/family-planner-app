using System.Globalization;
using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Copies the calendar events from 30 days back to 30 days ahead for the given institution profiles (the guardian's
/// and the children's) into the store, one item per event. Aula answers at most 31 days per request, so the window is
/// fetched as two requests. Stored events that start in the window but Aula no longer returns are marked deleted.
/// </summary>
public sealed class CalendarSync(AulaClient client, AulaStore store, IReadOnlyList<int> institutionProfileIds, TimeProvider? timeProvider = null)
{
    public const string Kind = "calendar_event";
    public const int WindowDays = 30;

    private const string Method = "calendar.getEventsByProfileIdsAndResourceIds";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<SyncCounts>> SyncAsync()
    {
        if (institutionProfileIds.Count == 0)
        {
            return SyncCounts.None;
        }

        DateOnly today = DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);
        DateOnly from = today.AddDays(-WindowDays);
        DateOnly to = today.AddDays(WindowDays);
        return await FetchAsync(from, today.AddDays(-1)) switch
        {
            Error error => error,
            List<(CalendarEvent Event, string Json)> past => await FetchAsync(today, to) switch
            {
                Error error => error,
                List<(CalendarEvent Event, string Json)> coming => Save([.. past, .. coming], from, to),
            },
        };
    }

    private async Task<Result<List<(CalendarEvent Event, string Json)>>> FetchAsync(DateOnly from, DateOnly to) =>
        await client.GetCalendarEventsJsonAsync(institutionProfileIds, from, to) switch
        {
            Error error => error,
            JsonElement data => client.Deserialize<List<CalendarEvent>>(data, Method) switch
            {
                Error error => error,
                // The model read succeeded, so data is a list in the same order as the typed one.
                List<CalendarEvent> events => events.Zip(data.EnumerateArray().Select(raw => raw.GetRawText())).ToList(),
            },
        };

    private Result<SyncCounts> Save(List<(CalendarEvent Event, string Json)> events, DateOnly from, DateOnly to)
    {
        // An event the two requests both return is stored once.
        List<AulaItem> items = [.. events
            .Select(pair => new AulaItem(Kind, pair.Event.Id.ToString(CultureInfo.InvariantCulture), pair.Json))
            .DistinctBy(item => item.AulaId)];
        return store.UpsertAll(items) switch
        {
            Error error => error,
            List<UpsertOutcome> outcomes => MarkGone([.. items.Select(item => item.AulaId)], from, to) switch
            {
                Error error => error,
                int deleted => SyncCounts.None.Add(outcomes) with { Deleted = deleted },
            },
        };
    }

    // Only events that start in the window: Aula may still have the others, we just didn't ask for them.
    private Result<int> MarkGone(HashSet<string> fetchedIds, DateOnly from, DateOnly to) =>
        RawItems.Parse<CalendarEvent>(store, Kind) switch
        {
            Error error => error,
            List<(string AulaId, CalendarEvent Value)> stored => store.MarkDeleted(Kind, [.. stored
                .Where(item => !fetchedIds.Contains(item.AulaId) && InWindow(item.Value.StartDateTime, from, to))
                .Select(item => item.AulaId)]),
        };

    private bool InWindow(DateTimeOffset start, DateOnly from, DateOnly to)
    {
        DateOnly day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, _timeProvider.LocalTimeZone).DateTime);
        return day >= from && day <= to;
    }
}
