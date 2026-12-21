using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>How one kind of item fared in a run: its counts, or the error that stopped it.</summary>
public sealed record KindResult(string Kind, Result<SyncCounts> Result);

/// <summary>
/// One full sync: reads the guardian's profile context for the ids the syncs need, stores its children and the
/// guardian, then runs the thread, message,
/// post, attachment, attachment text, daily overview, calendar and weekly letter syncs in that order. Attachments go to
/// <paramref name="attachmentsFolder"/>. A kind that fails doesn't stop the others; its error is
/// in its <see cref="KindResult"/>. The run itself fails only when the profile context can't be read, since no sync
/// knows what to fetch without it. Expects a connected <see cref="AulaClient"/>; it never logs in.
/// </summary>
public sealed class SyncRun(AulaClient aula, MinUddannelseClient minUddannelse, AulaStore store, string attachmentsFolder,
    TimeProvider? timeProvider = null)
{
    public async Task<Result<List<KindResult>>> RunAsync() =>
        await aula.GetGuardianContextAsync() switch
        {
            Error error => error,
            ProfileContext context => await RunAsync(context),
        };

    private async Task<List<KindResult>> RunAsync(ProfileContext context)
    {
        DateTimeOffset started = (timeProvider ?? TimeProvider.System).GetUtcNow();
        List<ProfileContextChild> children = [.. context.Institutions.SelectMany(institution => institution.Children).DistinctBy(child => child.Id)];
        List<int> childIds = [.. children.Select(child => child.Id)];
        // Posts and the calendar are read for the guardian's own institution profiles and the children's, as the Aula
        // web app does.
        List<int> postProfileIds = [.. context.Institutions.Select(institution => institution.InstitutionProfileId).Concat(childIds).Distinct()];
        List<string> childUserIds = [.. children.Select(child => child.UserId)];

        // Messages come after threads: they are fetched for the threads the store holds. Attachments come after
        // messages and posts: they are downloaded from the ones this run fetched, while their links still work.
        return
        [
            new(ChildSync.Kind, new ChildSync(store, children).Sync()),
            new(GuardianSync.Kind, new GuardianSync(store, context).Sync()),
            new(ThreadSync.Kind, await new ThreadSync(aula, store, timeProvider).SyncAsync()),
            new(MessageSync.Kind, await new MessageSync(aula, store).SyncAsync()),
            new(PostSync.Kind, await new PostSync(aula, store, postProfileIds, timeProvider).SyncAsync()),
            new(AttachmentSync.Kind, await new AttachmentSync(aula, store, attachmentsFolder, started).SyncAsync()),
            new(AttachmentTextSync.Kind, await new AttachmentTextSync(store, attachmentsFolder).SyncAsync()),
            new(DailyOverviewSync.Kind, await new DailyOverviewSync(aula, store, childIds, timeProvider).SyncAsync()),
            new(CalendarSync.Kind, await new CalendarSync(aula, store, postProfileIds, timeProvider).SyncAsync()),
            new(WeeklyLetterSync.Kind, await new WeeklyLetterSync(aula, minUddannelse, store, context.UserId, childUserIds, timeProvider).SyncAsync()),
        ];
    }
}
