using System.Text.Json.Nodes;
using Family.Core;
using KampKlar.Sync;
using Microsoft.Data.Sqlite;
using Outlook.Client;

namespace Family.Host.Tests;

[TestFixture]
public sealed class KampKlarMissingFromCalendarTests
{
    private static readonly ConnectorStatus[] Ready =
        [new("KampKlar", ConnectorState.Ready, "Synced."), new("Outlook", ConnectorState.Ready, "Signed in.")];

    [Test]
    public void AnActivityAChildIsGoingToWithoutAnEventBecomesAProposalToAddIt()
    {
        Block block = KampKlarMissingFromCalendar.From(Ready, [Activity()], []).Single();

        Assert.Multiple(() =>
        {
            Assert.That(block with { Actions = null }, Is.EqualTo(
                new Block(KampKlarMissingFromCalendar.Workflow, "kampklar-calendar:42:Alex Doe", BlockType.Proposal, BlockState.Open, "Training",
                    "Alex Doe is going (Tilmeldt), but it isn't in Familie (assistent).",
                    new DateTimeOffset(2026, 12, 18, 17, 0, 0, TimeSpan.FromHours(1)))));
            Assert.That(block.Actions!.Select(action => (action.Label, action.Tool)), Is.EqualTo(new[] { ("Add to calendar", "outlook_add_event") }));
            Assert.That(JsonNode.DeepEquals(JsonNode.Parse(block.Actions![0].Arguments), new JsonObject
            {
                ["title"] = "Training – Alex",
                ["start"] = "2026-12-18T16:45",
                ["end"] = "2026-12-18T18:30",
                ["place"] = "Pitch 2",
                ["description"] = "KampKlar 42\nStart 17:00-18:30\nMødested Pitch 2\nPulje A\nStatus Tilmeldt",
            }), Is.True, block.Actions[0].Arguments);
        });
    }

    [Test]
    public void AnAvailableChildIsMarkedSoInTheTitle() =>
        Assert.That(Arguments(Activity() with { MyStatus = "Til rådighed" })["title"]!.GetValue<string>(), Is.EqualTo("Training – Alex (til rådighed)"));

    [Test]
    public void WithoutAMeetingTimeTheEventStartsAtTheStart() =>
        Assert.That(Arguments(Activity() with { MeetingTime = null })["start"]!.GetValue<string>(), Is.EqualTo("2026-12-18T17:00"));

    [Test]
    public void WithoutAnEndItIsAnAllDayEvent() =>
        Assert.That(Arguments(Activity() with { End = null }).ToJsonString(),
            Does.Contain("\"start\":\"2026-12-18\",\"end\":\"2026-12-18\",\"allDay\":true"));

    [Test]
    public void AnEventForTheChildWithTheActivitysLineLeavesNoProposal() =>
        Assert.That(KampKlarMissingFromCalendar.From(Ready, [Activity()], [Event("Training – Alex", "KampKlar 42\r\nStatus Tilmeldt")]), Is.Empty);

    [TestCase("Training – Sam", "KampKlar 42", TestName = "The other child's event")]
    [TestCase("Training – Alex", "KampKlar 420", TestName = "Another activity's event")]
    [TestCase("Training – Alex", null, TestName = "An event without a description")]
    public void OtherEventsDontCount(string subject, string? description) =>
        Assert.That(KampKlarMissingFromCalendar.From(Ready, [Activity()], [Event(subject, description)]), Has.Length.EqualTo(1));

    [Test]
    public void TwoChildrenOnOneActivityAreMatchedSeparately()
    {
        Block[] blocks = KampKlarMissingFromCalendar.From(Ready, [Activity(), Activity() with { Child = "Sam Doe" }],
            [Event("Training – Alex", "KampKlar 42")]);

        Assert.That(blocks.Select(block => block.Key), Is.EqualTo(new[] { "kampklar-calendar:42:Sam Doe" }));
    }

    [TestCase("Ikke svaret", false, TestName = "Not answered")]
    [TestCase("Frameldt", false, TestName = "Signed off")]
    [TestCase("Tilmeldt", true, TestName = "Removed from KampKlar")]
    public void ActivitiesAChildIsNotGoingToLeaveNoProposal(string status, bool removed) =>
        Assert.That(KampKlarMissingFromCalendar.From(Ready, [Activity() with
        {
            MyStatus = status,
            RemovedAt = removed ? new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero) : null,
        }], []), Is.Empty);

    [TestCase("KampKlar")]
    [TestCase("Outlook")]
    public void EitherConnectorTurnedOffLeavesNoProposals(string name) =>
        Assert.That(KampKlarMissingFromCalendar.From(
            Ready.Select(status => status.Name == name ? status with { State = ConnectorState.Off } : status), [Activity()], []), Is.Empty);

    [Test]
    public async Task ACalendarThatCantBeReadChangesNothing()
    {
        string folder = Directory.CreateTempSubdirectory("missing-from-calendar-tests").FullName;
        string databasePath = Path.Combine(folder, "family.db");
        try
        {
            Block open = KampKlarMissingFromCalendar.From(Ready, [Activity()], []).Single();
            _ = Unwrap(BlockStore.Save(databasePath, KampKlarMissingFromCalendar.Workflow, [open], TimeProvider.System)); // nothing to close

            Result<int> result = await KampKlarMissingFromCalendar.WriteAsync(databasePath, Ready,
                (_, _, _) => Task.FromResult<Result<List<CalendarEvent>>>(new Error("outlook.request_failed", "Graph answered 429.")),
                TimeProvider.System, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result switch { int => "no error", Error error => error.Code }, Is.EqualTo("outlook.request_failed"));
                Assert.That(OpenBlocks(databasePath).Select(block => block.Key), Is.EqualTo(new[] { open.Key }));
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // pooled connections keep the file open
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task OutlookTurnedOffClosesTheProposalsWithoutReadingTheCalendar()
    {
        string folder = Directory.CreateTempSubdirectory("missing-from-calendar-tests").FullName;
        string databasePath = Path.Combine(folder, "family.db");
        try
        {
            _ = Unwrap(BlockStore.Save(databasePath, KampKlarMissingFromCalendar.Workflow,
                KampKlarMissingFromCalendar.From(Ready, [Activity()], []), TimeProvider.System)); // nothing to close

            int closed = Unwrap(await KampKlarMissingFromCalendar.WriteAsync(databasePath,
                [Ready[0], Ready[1] with { State = ConnectorState.Off }],
                (_, _, _) => throw new AssertionException("The calendar was read."), TimeProvider.System, CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(closed, Is.EqualTo(1));
                Assert.That(OpenBlocks(databasePath), Is.Empty);
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // pooled connections keep the file open
            Directory.Delete(folder, recursive: true);
        }
    }

    private static JsonNode Arguments(StoredActivity activity) =>
        JsonNode.Parse(KampKlarMissingFromCalendar.From(Ready, [activity], []).Single().Actions!.Single().Arguments)!;

    private static Block[] OpenBlocks(string databasePath)
    {
        using BlockStore store = Unwrap(BlockStore.Open(databasePath));
        return Unwrap(store.OpenBlocks());
    }

    private static T Unwrap<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private static CalendarEvent Event(string subject, string? description) =>
        new("event-1", subject, new EventTime(new DateTime(2026, 12, 18, 16, 45, 0), "Romance Standard Time"),
            new EventTime(new DateTime(2026, 12, 18, 18, 30, 0), "Romance Standard Time"), IsAllDay: false, IsCancelled: false,
            Location: null, Type: "singleInstance", IsReminderOn: false, ReminderMinutesBeforeStart: 0, Body: new EventBody(description));

    private static StoredActivity Activity() =>
        new("Alex Doe", 42, "Training", "Træning", "2026-12-18", "17:00", "18:30", "16:45", "Pitch 2", "A", "Tilmeldt", null,
            "Frameld", "", null);
}
