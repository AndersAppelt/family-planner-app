using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Turns the raw <c>calendar_event</c> items into the <c>aula_calendar_events</c> and
/// <c>aula_calendar_event_profiles</c> tables. Reads every raw item on each run; rows are inserted or updated and never
/// deleted, and an event Aula dropped is marked with its <c>deleted_at</c>.
/// </summary>
public sealed class CalendarEventProcessing(AulaStore store)
{
    /// <summary>Returns the number of events written.</summary>
    public Result<int> Process() =>
        RawItems.Parse<CalendarEvent>(store, CalendarSync.Kind) switch
        {
            Error error => error,
            List<(string AulaId, CalendarEvent Value)> events => store.SaveCalendarEvents([.. events.Select(item => item.Value)]),
        };
}
