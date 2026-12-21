using System.Globalization;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Turns the raw <c>thread</c> and <c>thread_messages</c> items into the <c>aula_threads</c>,
/// <c>aula_thread_children</c> and <c>aula_messages</c> tables. Reads every raw item on each run; rows are inserted
/// or updated and never deleted, so a message stays after it drops off its thread's newest page.
/// </summary>
public sealed class ThreadProcessing(AulaStore store)
{
    public Result<ProcessedCounts> Process() =>
        RawItems.Parse<MessageThread>(store, ThreadSync.Kind) switch
        {
            Error error => error,
            List<(string AulaId, MessageThread Value)> threads => RawItems.Parse<MessagesPage>(store, MessageSync.Kind) switch
            {
                Error error => error,
                List<(string AulaId, MessagesPage Value)> pages => store.SaveThreads(
                    [.. threads.Select(thread => thread.Value)],
                    // A thread_messages item's id is its thread's id.
                    [.. pages.SelectMany(page => page.Value.Messages.Select(message =>
                        (int.Parse(page.AulaId, CultureInfo.InvariantCulture), message)))]),
            },
        };
}
