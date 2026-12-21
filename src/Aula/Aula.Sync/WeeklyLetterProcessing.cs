using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Turns the raw <c>weekly_letters</c> items (one per child per week) into the <c>aula_weekly_letters</c> table, one
/// row per letter. Reads every raw item on each run; rows are inserted or updated and never deleted.
/// </summary>
public sealed class WeeklyLetterProcessing(AulaStore store)
{
    /// <summary>Returns the number of letters written.</summary>
    public Result<int> Process() =>
        RawItems.Parse<WeeklyLetterChild>(store, WeeklyLetterSync.Kind) switch
        {
            Error error => error,
            // The item id is "uniLogin:2026-W49"; the letter's own week number has no year.
            List<(string AulaId, WeeklyLetterChild Value)> children => store.SaveWeeklyLetters(
                [.. children.Select(child => (child.AulaId[(child.AulaId.LastIndexOf(':') + 1)..], child.Value))]),
        };
}
