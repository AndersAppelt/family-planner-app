using System.Text.Json.Nodes;
using Family.Core;
using KampKlar.Sync;
using Microsoft.Data.Sqlite;
using Outlook.Client;

namespace Family.Host.Tests;

[TestFixture, SetCulture("en"), SetUICulture("en")]
public sealed class KampKlarMissingFromCalendarTests
{
    // The description the workflow writes for Activity().
    private const string Written = "KampKlar 42\nStart 17:00-18:30\nMødetid 16:45\nMødested Pitch 2\nPulje A\nStatus Tilmeldt";

    private static readonly ConnectorStatus[] Ready =
        [new("KampKlar", ConnectorState.Ready, "Synced."), new("Outlook", ConnectorState.Ready, "Signed in.")];

    [Test, SetCulture("da"), SetUICulture("da")]
    public void TheProposalIsWrittenInTheFamilysLanguage()
    {
        Block block = KampKlarMissingFromCalendar.From(Ready, [Activity()], []).Single();

        Assert.Multiple(() =>
        {
            Assert.That(block.Text, Is.EqualTo("Alex Doe skal med (Tilmeldt), men det står ikke i Familie (assistent)."));
            Assert.That(block.Actions!.Single().Label, Is.EqualTo("Sæt i kalenderen"));
        });
    }

    [Test, SetCulture("da"), SetUICulture("da")]
    public void TheMoveAndRemoveCardsAreWrittenInTheFamilysLanguage()
    {
        Block move = KampKlarMissingFromCalendar.From(Ready, [Activity() with { MeetingTime = "16:30" }], [Event("Training – Alex", Written)]).Single();
        Block signedOff = KampKlarMissingFromCalendar.From(Ready, [Activity() with { MyStatus = "Frameldt" }], [Event("Training – Alex", Written)]).Single();
        Block dropped = KampKlarMissingFromCalendar.From(Ready, [Activity() with { RemovedAt = DateTimeOffset.UnixEpoch }], [Event("Training – Alex", Written)])
            .Single();

        Assert.Multiple(() =>
        {
            Assert.That(move.Text, Does.StartWith("KampKlar har ændret det, efter det kom i Familie (assistent): Start 17:00-18:30, Mødetid 16:30"));
            Assert.That(move.Actions!.Single().Label, Is.EqualTo("Flyt i kalenderen"));
            Assert.That(signedOff.Text, Is.EqualTo("Alex Doe skal ikke længere med (Frameldt), men det står stadig i Familie (assistent)."));
            Assert.That(dropped.Text, Is.EqualTo("Alex Doe skal ikke længere med (fjernet fra KampKlar), men det står stadig i Familie (assistent)."));
            Assert.That(signedOff.Actions!.Single().Label, Is.EqualTo("Fjern fra kalenderen"));
        });
    }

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
                ["description"] = Written,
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
        Assert.That(KampKlarMissingFromCalendar.From(Ready, [Activity()], [Event("Training – Alex", Written.Replace("\n", "\r\n") + "\r\n")]), Is.Empty);

    [Test]
    public void AnEventKampKlarChangedGetsAMoveCardThatKeepsItsAlert()
    {
        CalendarEvent written = Event("Training – Alex", Written) with { IsReminderOn = true, ReminderMinutesBeforeStart = 30 };

        Block block = KampKlarMissingFromCalendar.From(Ready, [Activity() with { MeetingTime = "16:30" }], [written]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(block.Key, Does.StartWith("kampklar-calendar-move:42:Alex Doe:"));
            Assert.That(block.Text, Does.Contain("Mødetid 16:30"));
            Assert.That(block.Actions!.Select(action => (action.Label, action.Tool)), Is.EqualTo(new[] { ("Move in calendar", "outlook_change_event") }));
            JsonNode arguments = JsonNode.Parse(block.Actions![0].Arguments)!;
            Assert.That(arguments["eventId"]!.GetValue<string>(), Is.EqualTo("event-1"));
            Assert.That(arguments["start"]!.GetValue<string>(), Is.EqualTo("2026-12-18T16:30"));
            Assert.That(arguments["reminderMinutes"]!.GetValue<int>(), Is.EqualTo(30));
            Assert.That(arguments["description"]!.GetValue<string>(), Does.Contain("Mødetid 16:30"));
        });
    }

    [Test]
    public void AnEventAParentEditedIsLeftAloneWhileKampKlarIsTheSame()
    {
        CalendarEvent edited = Event("Training – Alex, bring shoes", Written) with
        {
            Start = new EventTime(new DateTime(2026, 12, 18, 16, 0, 0), "Romance Standard Time"),
        };

        Assert.That(KampKlarMissingFromCalendar.From(Ready, [Activity()], [edited]), Is.Empty);
    }

    [Test]
    public void EachChangeToAnActivityIsACardOfItsOwn()
    {
        CalendarEvent written = Event("Training – Alex", Written);

        string first = KampKlarMissingFromCalendar.From(Ready, [Activity() with { MeetingTime = "16:30" }], [written]).Single().Key;
        string second = KampKlarMissingFromCalendar.From(Ready, [Activity() with { MeetingTime = "16:15" }], [written]).Single().Key;

        Assert.That(second, Is.Not.EqualTo(first));
    }

    [TestCase("Training – Sam", "KampKlar 42", TestName = "The other child's event")]
    [TestCase("Training – Alex", "KampKlar 420", TestName = "Another activity's event")]
    [TestCase("Training – Alex", null, TestName = "An event without a description")]
    public void OtherEventsDontCount(string subject, string? description) =>
        Assert.That(KampKlarMissingFromCalendar.From(Ready, [Activity()], [Event(subject, description)]), Has.Length.EqualTo(1));

    [Test]
    public void TwoChildrenOnOneActivityAreMatchedSeparately()
    {
        Block[] blocks = KampKlarMissingFromCalendar.From(Ready, [Activity(), Activity() with { Child = "Sam Doe" }],
            [Event("Training – Alex", Written)]);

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
                null, TimeProvider.System, CancellationToken.None);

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
                (_, _, _) => throw new AssertionException("The calendar was read."), null, TimeProvider.System, CancellationToken.None));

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

    [Test]
    public async Task ActingApprovesTheFiveSoonestOpenCardsAndSkipsADismissedOne()
    {
        string folder = Directory.CreateTempSubdirectory("missing-from-calendar-tests").FullName;
        string databasePath = Path.Combine(folder, "family.db");
        try
        {
            // Seven activities a day apart; the soonest is dismissed by a parent.
            StoredActivity[] activities = [.. Enumerable.Range(1, 7).Select(day => Activity() with { Id = day, Date = $"2026-12-{10 + day}" })];
            Block[] cards = KampKlarMissingFromCalendar.From(Ready, activities, []);
            _ = Unwrap(BlockStore.Save(databasePath, KampKlarMissingFromCalendar.Workflow, cards, TimeProvider.System)); // nothing to close
            using (BlockStore store = Unwrap(BlockStore.Open(databasePath)))
            {
                _ = Unwrap(store.Dismiss(KampKlarMissingFromCalendar.Workflow, cards[0].Key)); // known to be open
            }

            List<string> approved = [];
            int added = Unwrap(await KampKlarMissingFromCalendar.ActAsync(databasePath, (block, action, _) =>
            {
                approved.Add($"{block.Key} {action.Tool}");
                return Task.FromResult<Result<string>>("Added.");
            }, CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(added, Is.EqualTo(KampKlarMissingFromCalendar.Limit));
                Assert.That(approved, Is.EqualTo(cards[1..6].Select(card => $"{card.Key} outlook_add_event")));
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // pooled connections keep the file open
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task AFailedAddIsNotCounted()
    {
        string folder = Directory.CreateTempSubdirectory("missing-from-calendar-tests").FullName;
        string databasePath = Path.Combine(folder, "family.db");
        try
        {
            StoredActivity[] activities = [Activity() with { Id = 1 }, Activity() with { Id = 2, Date = "2026-12-19" }];
            _ = Unwrap(BlockStore.Save(databasePath, KampKlarMissingFromCalendar.Workflow, KampKlarMissingFromCalendar.From(Ready, activities, []),
                TimeProvider.System)); // nothing to close

            int added = Unwrap(await KampKlarMissingFromCalendar.ActAsync(databasePath, (block, _, _) =>
                Task.FromResult<Result<string>>(block.Key.Contains(":1:") ? new Error("blocks.action_failed", "Graph answered 503.") : "Added."),
                CancellationToken.None));

            Assert.That(added, Is.EqualTo(1));
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // pooled connections keep the file open
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestCase("Frameldt", null, "Alex Doe no longer goes (Frameldt), but it's still in Familie (assistent).", TestName = "Signed off")]
    [TestCase("Tilmeldt", "2026-12-17T10:00:00Z", "Alex Doe no longer goes (removed from KampKlar), but it's still in Familie (assistent).",
        TestName = "Dropped from KampKlar")]
    public void AnEventWhoseChildNoLongerGoesGetsARemoveCard(string status, string? removedAt, string text)
    {
        StoredActivity activity = Activity() with
        {
            MyStatus = status,
            RemovedAt = removedAt is null ? null : DateTimeOffset.Parse(removedAt, System.Globalization.CultureInfo.InvariantCulture),
        };

        Block block = KampKlarMissingFromCalendar.From(Ready, [activity], [Event("Training – Alex", Written)]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(block.Key, Is.EqualTo("kampklar-calendar-remove:42:Alex Doe:event-1"));
            Assert.That(block.Text, Is.EqualTo(text));
            Assert.That(block.Actions!.Select(action => (action.Label, action.Tool, action.Arguments)),
                Is.EqualTo(new[] { ("Remove from calendar", "outlook_remove_event", """{"eventId":"event-1"}""") }));
        });
    }

    [Test]
    public void AnEventWhoseActivityIsntListedIsLeftAlone() =>
        Assert.That(KampKlarMissingFromCalendar.From(Ready, [Activity() with { MyStatus = "Frameldt" }], [Event("Training – Alex", "KampKlar 99")]),
            Is.Empty);

    [Test]
    public void AfterTheWorkflowRemovedTheEventAddingItAgainIsANewCard()
    {
        string[] done = ["kampklar-calendar:42:Alex Doe", "kampklar-calendar-remove:42:Alex Doe:event-1"];

        Assert.That(KampKlarMissingFromCalendar.From(Ready, [Activity()], [], done).Single().Key, Is.EqualTo("kampklar-calendar:42:Alex Doe:1"));
    }

    [Test]
    public async Task ActingAddsAndRemovesAtMostFiveOfEach()
    {
        string folder = Directory.CreateTempSubdirectory("missing-from-calendar-tests").FullName;
        string databasePath = Path.Combine(folder, "family.db");
        try
        {
            Block[] cards =
            [
                .. Enumerable.Range(1, 6).Select(day => Card($"add-{day}", day, "outlook_add_event")),
                .. Enumerable.Range(1, 6).Select(day => Card($"remove-{day}", day, "outlook_remove_event")),
            ];
            _ = Unwrap(BlockStore.Save(databasePath, KampKlarMissingFromCalendar.Workflow, cards, TimeProvider.System)); // nothing to close

            List<string> approved = [];
            int acted = Unwrap(await KampKlarMissingFromCalendar.ActAsync(databasePath, (block, _, _) =>
            {
                approved.Add(block.Key);
                return Task.FromResult<Result<string>>("Done.");
            }, CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(acted, Is.EqualTo(10));
                Assert.That(approved, Is.EquivalentTo(Enumerable.Range(1, 5).SelectMany(day => new[] { $"add-{day}", $"remove-{day}" })));
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // pooled connections keep the file open
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Block Card(string key, int day, string tool) =>
        new(KampKlarMissingFromCalendar.Workflow, key, BlockType.Proposal, BlockState.Open, key, "", new DateTimeOffset(2026, 12, 10 + day, 17, 0, 0, TimeSpan.Zero),
            [new BlockAction(key, tool, "{}")]);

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
