using Family.Core;
using KampKlar.Client;
using KampKlar.Sync;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Protocol;

namespace KampKlar.Tools.Tests;

[TestFixture]
public class KampKlarToolsTests
{
    private static readonly Child Bea = new("Bea Eksempel", "U10 Piger", "Eksempel IF", "target");

    // 13:00 in Denmark on 2026-12-04, the day of the syncs below.
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private string _folder = "";
    private string _path = "";

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("kampklar-tools-tests").FullName;
        _path = Path.Combine(_folder, "family.db");
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools(); // pooled connections keep the file open
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public void ListActivities_ShowsComingActivitiesWithStatusAndReplies()
    {
        Sync(Training(1, new DateOnly(2026, 12, 3)), Training(2, new DateOnly(2026, 12, 9)), Tournament(3));

        CallToolResult result = Tools().ListActivities(days: 14);

        Assert.That(result.IsError, Is.Not.True);
        Assert.That(Text(result), Is.EqualTo("""
            KampKlar activities from 2026-12-04 to 2026-12-17 (times are Danish). Last synced: Bea Eksempel (U10 Piger, Eksempel IF) 2026-12-04 13:00.
            - [2] 2026-12-09 16:00-17:00: Onsdagstræning (Træning), Bea Eksempel. Meet 15:45 at Omklædning 6. Status: Tilmeldt; can reply: Frameld.
            - [3] 2026-12-12 11:50-13:50: Stævne: Eksempelhallen (DBU-Stævne), Bea Eksempel. Meet 10:35 at Klubhuset. Status: Ikke svaret; can reply: Tilmeld, Frameld.
            """));
    }

    [Test]
    public void ListActivities_WaitingForReply_ShowsOnlyUnanswered()
    {
        Sync(Training(2, new DateOnly(2026, 12, 9)), Tournament(3));

        string text = Text(Tools().ListActivities(waitingForReply: true));

        Assert.That(text, Does.StartWith("KampKlar activities waiting for a reply from 2026-12-04 to 2026-12-17"));
        Assert.That(text, Does.Contain("[3]").And.Not.Contain("[2]"));
    }

    [Test]
    public void ListActivities_RemovedActivity_IsMarkedAsProbablyCancelled()
    {
        Sync(Training(2, new DateOnly(2026, 12, 9)), Tournament(3));
        Sync(Tournament(3));

        Assert.That(Text(Tools().ListActivities()), Does.Contain(
            "- [2] 2026-12-09 16:00-17:00: Onsdagstræning (Træning), Bea Eksempel. Meet 15:45 at Omklædning 6. Status: Tilmeldt; " +
            "can reply: Frameld. Removed from KampKlar 2026-12-04 13:00, probably cancelled."));
    }

    [Test]
    public void ListActivities_NothingComing_SaysSo()
    {
        Sync(Training(1, new DateOnly(2026, 12, 3)));

        Assert.That(Text(Tools().ListActivities(days: 3)), Does.StartWith("No KampKlar activities from 2026-12-04 to 2026-12-06. Last synced:"));
    }

    [TestCase(0)]
    [TestCase(43)]
    public void ListActivities_DaysOutOfRange_IsAnError(int days)
    {
        Sync(Tournament(3));

        CallToolResult result = Tools().ListActivities(days);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("kampklar.invalid_days:"));
    }

    [Test]
    public void ReadActivity_ShowsParticipantsByStatusWithCoachesLast()
    {
        Sync(Tournament(3));

        CallToolResult result = Tools().ReadActivity(3);

        Assert.That(result.IsError, Is.Not.True);
        Assert.That(Text(result), Is.EqualTo("""
            [3] Stævne: Eksempelhallen (DBU-Stævne) for Bea Eksempel
            2026-12-12 11:50-13:50 (Danish time). Meet 10:35 at Klubhuset. Pool: Pulje 94.
            Status: Ikke svaret (Er inviteret); can reply: Tilmeld, Frameld.
            Counts: Udtaget 2, Ikke svaret 1
            Players:
            - Udtaget (2): Cille Prøve, Dorte Prøve
            - Ikke svaret (1): Bea Eksempel
            Coaches: Frank Træner (Tilmeldt)
            Last synced: Bea Eksempel (U10 Piger, Eksempel IF) 2026-12-04 13:00.
            """));
    }

    [Test]
    public void ReadActivity_UnknownId_IsAnError()
    {
        Sync(Tournament(3));

        CallToolResult result = Tools().ReadActivity(99);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("kampklar.unknown_activity:"));
    }

    [Test]
    public void ListChanges_ShowsTheLogNewestFirst()
    {
        Sync(Training(2, new DateOnly(2026, 12, 9)), Tournament(3));
        (Activity, ActivityDetails) moved = Training(2, new DateOnly(2026, 12, 9));
        moved.Item1 = moved.Item1 with { Start = new TimeOnly(17, 0), End = new TimeOnly(18, 0) };
        Sync(moved, Training(4, new DateOnly(2026, 12, 16))); // the tournament on 2026-12-12 is gone from the list

        Assert.That(Text(Tools().ListChanges()), Is.EqualTo("""
            KampKlar changes in the last 7 days, newest first (times are Danish). Last synced: Bea Eksempel (U10 Piger, Eksempel IF) 2026-12-04 13:00.
            - 2026-12-04 13:00 [3] Stævne: Eksempelhallen, Bea Eksempel: removed: 2026-12-12 11:50-13:50
            - 2026-12-04 13:00 [4] Onsdagstræning, Bea Eksempel: added: 2026-12-16 16:00-17:00
            - 2026-12-04 13:00 [2] Onsdagstræning, Bea Eksempel: changed: time 16:00-17:00 → 17:00-18:00
            """));
    }

    [Test]
    public void ListChanges_NothingChanged_SaysSo()
    {
        Sync(Tournament(3));

        Assert.That(Text(Tools().ListChanges(days: 2)), Does.StartWith("No KampKlar changes in the last 2 days. Last synced:"));
    }

    [Test]
    public void Tools_WithoutData_AreAnErrorAndCreateNoFile()
    {
        CallToolResult result = Tools().ListActivities();

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.StartWith("kampklar.no_data:"));
        Assert.That(File.Exists(_path), Is.False);
    }

    [Test]
    public void Tools_BeforeTheFirstKampKlarSync_SayToSync()
    {
        using (SqliteConnection connection = new($"Data Source={_path}"))
        {
            connection.Open(); // an Aula-only family.db
        }

        CallToolResult result = Tools().ListChanges();

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Is.EqualTo("kampklar.no_data: KampKlar has not been synced yet. Run KampKlar.Runner sync first."));
    }

    private KampKlarTools Tools() => new(_path, new FixedTime());

    private void Sync(params (Activity Activity, ActivityDetails Details)[] activities)
    {
        using KampKlarStore store = Value(KampKlarStore.Open(_path, new FixedTime()));
        ChildActivities read = new(Bea, new TeamPage(Bea.Team, Bea.Club, [.. activities.Select(pair => pair.Activity)]),
            [.. activities.Select(pair => pair.Details)]);
        _ = Value(store.SaveChild(read, DateOnly.FromDateTime(Now.Date))); // the counts are tested in KampKlar.Sync.Tests
    }

    private static (Activity, ActivityDetails) Training(long id, DateOnly date) =>
        (new Activity(id, "Onsdagstræning", "Træning", date, new TimeOnly(16, 0), new TimeOnly(17, 0), new TimeOnly(15, 45), "Omklædning 6",
            null, "Tilmeldt", [new StatusCount("Tilmeldt", 14)]),
            new ActivityDetails(id, null, ["Frameld"], [new Participant("Bea Eksempel", "Tilmeldt", IsCoach: false)]));

    private static (Activity, ActivityDetails) Tournament(long id) =>
        (new Activity(id, "Stævne: Eksempelhallen", "DBU-Stævne", new DateOnly(2026, 12, 12), new TimeOnly(11, 50), new TimeOnly(13, 50),
            new TimeOnly(10, 35), "Klubhuset", "Pulje 94", "Ikke svaret", [new StatusCount("Udtaget", 2), new StatusCount("Ikke svaret", 1)]),
            new ActivityDetails(id, "Er inviteret", ["Tilmeld", "Frameld"],
            [
                new Participant("Cille Prøve", "Udtaget", IsCoach: false),
                new Participant("Dorte Prøve", "Udtaget", IsCoach: false),
                new Participant("Bea Eksempel", "Ikke svaret", IsCoach: false),
                new Participant("Frank Træner", "Tilmeldt", IsCoach: true),
            ]));

    private static string Text(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
