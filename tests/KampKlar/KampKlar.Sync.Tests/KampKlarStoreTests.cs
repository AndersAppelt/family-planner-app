using Family.Core;
using KampKlar.Client;
using Microsoft.Data.Sqlite;

namespace KampKlar.Sync.Tests;

[TestFixture]
public class KampKlarStoreTests
{
    private static readonly Child Bea = new("Bea Eksempel", "U10 Piger", "Eksempel IF", "target");
    private static readonly DateOnly Today = new(2026, 12, 4);

    private string _folder = "";
    private string _path = "";

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("kampklar-store-tests").FullName;
        _path = Path.Combine(_folder, "family.db");
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools(); // releases the file so the folder can be deleted
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public void Open_KeepsItsVersionApartFromAulasUserVersion()
    {
        _ = Sql("PRAGMA user_version = 8"); // returns no rows

        using (Open())
        {
        }

        using KampKlarStore reopened = Open();
        Assert.Multiple(() =>
        {
            Assert.That(Sql("PRAGMA user_version"), Is.EqualTo(new[] { "8" }));
            Assert.That(Sql("SELECT version FROM kampklar_schema"), Is.EqualTo(new[] { "1" }));
        });
    }

    [Test]
    public void Open_NewerKampKlarSchema_IsRefused()
    {
        using (Open())
        {
        }

        _ = Sql("INSERT INTO kampklar_schema (version) VALUES (2)"); // returns no rows
        SqliteConnection.ClearAllPools();

        Assert.That(KampKlarStore.Open(_path) switch
        {
            Error error => error.Code,
            KampKlarStore store => Disposed(store),
        }, Is.EqualTo("kampklar.newer_schema"));
    }

    [Test]
    public void SaveChild_FirstSync_StoresEverythingAndLogsNothing()
    {
        using KampKlarStore store = Open();

        SyncCounts counts = Value(store.SaveChild(Read(Training(1), Tournament(2)), Today));

        Assert.Multiple(() =>
        {
            Assert.That(counts, Is.EqualTo(new SyncCounts(2, 0, 0, 0)));
            Assert.That(Sql("SELECT id || ' ' || date || ' ' || start_time || '-' || end_time || ' ' || my_status || ' [' || replies || ']' FROM kampklar_activities ORDER BY id"),
                Is.EqualTo(new[] { "1 2026-12-09 16:00-17:00 Tilmeldt [Frameld]", "2 2026-12-12 11:50-13:50 Ikke svaret [Tilmeld, Frameld]" }));
            Assert.That(Sql("SELECT name || ' ' || status || ' ' || is_coach FROM kampklar_participants WHERE activity_id = 2 ORDER BY name"),
                Is.EqualTo(new[] { "Cille Prøve Udtaget 0", "Frank Træner Tilmeldt 1" }));
            Assert.That(Sql("SELECT team || ', ' || club FROM kampklar_children"), Is.EqualTo(new[] { "U10 Piger, Eksempel IF" }));
            Assert.That(Sql("SELECT count(*) FROM kampklar_changes"), Is.EqualTo(new[] { "0" }));
        });
    }

    [Test]
    public void SaveChild_LaterSync_LogsAddedChangedAndRemoved()
    {
        using KampKlarStore store = Open();
        _ = Value(store.SaveChild(Read(Training(1), Tournament(2), Training(3, new DateOnly(2026, 12, 16))), Today));

        // Training 1 moves and the child signs up for the tournament; training 3 disappears; activity 4 is new.
        (Activity, ActivityDetails) moved = Training(1);
        moved.Item1 = moved.Item1 with { Start = new TimeOnly(17, 0), End = new TimeOnly(18, 0), MeetingPlace = "Hal 2" };
        (Activity, ActivityDetails) signedUp = Tournament(2);
        signedUp.Item1 = signedUp.Item1 with { MyStatus = "Tilmeldt" };
        signedUp.Item2 = signedUp.Item2 with { Replies = ["Frameld"] };
        SyncCounts counts = Value(store.SaveChild(Read(moved, signedUp, Training(4, new DateOnly(2026, 12, 23))), Today));

        Assert.Multiple(() =>
        {
            Assert.That(counts, Is.EqualTo(new SyncCounts(3, 1, 2, 1)));
            Assert.That(Sql("SELECT activity_id || ' ' || kind || ': ' || what FROM kampklar_changes ORDER BY id"), Is.EqualTo(new[]
            {
                "1 changed: time 16:00-17:00 → 17:00-18:00; meeting place Omklædning 6 → Hal 2",
                "2 changed: status Ikke svaret → Tilmeldt; replies Tilmeld, Frameld → Frameld",
                "4 added: 2026-12-23 16:00-17:00",
                "3 removed: 2026-12-16 16:00-17:00",
            }));
            Assert.That(Sql("SELECT id FROM kampklar_activities WHERE removed_at IS NOT NULL"), Is.EqualTo(new[] { "3" }));
        });
    }

    [Test]
    public void SaveChild_PastActivityDropsOff_IsNotRemoved()
    {
        using KampKlarStore store = Open();
        _ = Value(store.SaveChild(Read(Training(1, new DateOnly(2026, 12, 2)), Training(2)), Today));

        SyncCounts counts = Value(store.SaveChild(Read(Training(2)), Today));

        Assert.Multiple(() =>
        {
            Assert.That(counts.Removed, Is.Zero);
            Assert.That(Sql("SELECT count(*) FROM kampklar_changes"), Is.EqualTo(new[] { "0" }));
        });
    }

    [Test]
    public void SaveChild_RemovedActivityComesBack_IsLoggedAsBack()
    {
        using KampKlarStore store = Open();
        _ = Value(store.SaveChild(Read(Training(1), Training(2, new DateOnly(2026, 12, 16))), Today));
        _ = Value(store.SaveChild(Read(Training(2, new DateOnly(2026, 12, 16))), Today));

        _ = Value(store.SaveChild(Read(Training(1), Training(2, new DateOnly(2026, 12, 16))), Today));

        Assert.That(Sql("SELECT activity_id || ' ' || kind || ': ' || what FROM kampklar_changes ORDER BY id"), Is.EqualTo(new[]
        {
            "1 removed: 2026-12-09 16:00-17:00",
            "1 changed: back on the list",
        }));
    }

    [Test]
    public void SaveChild_ActivityWithoutDetails_IsRefused()
    {
        using KampKlarStore store = Open();
        (Activity activity, ActivityDetails _) = Training(1);

        Result<SyncCounts> result = store.SaveChild(new ChildActivities(Bea, new TeamPage("U10 Piger", "Eksempel IF", [activity]), []), Today);

        Assert.That(result switch
        {
            Error error => error.Code,
            SyncCounts => "saved",
        }, Is.EqualTo("kampklar.missing_details"));
    }

    private static (Activity, ActivityDetails) Training(long id, DateOnly? date = null) =>
        (new Activity(id, "Onsdagstræning", "Træning", date ?? new DateOnly(2026, 12, 9), new TimeOnly(16, 0), new TimeOnly(17, 0),
            new TimeOnly(15, 45), "Omklædning 6", null, "Tilmeldt", [new StatusCount("Tilmeldt", 14)]),
            new ActivityDetails(id, null, ["Frameld"], [new Participant("Bea Eksempel", "Tilmeldt", IsCoach: false)]));

    private static (Activity, ActivityDetails) Tournament(long id) =>
        (new Activity(id, "Stævne: Eksempelhallen", "DBU-Stævne", new DateOnly(2026, 12, 12), new TimeOnly(11, 50), new TimeOnly(13, 50),
            new TimeOnly(10, 35), "Klubhuset", "Pulje 94", "Ikke svaret", [new StatusCount("Udtaget", 1)]),
            new ActivityDetails(id, null, ["Tilmeld", "Frameld"],
                [new Participant("Cille Prøve", "Udtaget", IsCoach: false), new Participant("Frank Træner", "Tilmeldt", IsCoach: true)]));

    private static ChildActivities Read(params (Activity Activity, ActivityDetails Details)[] activities) =>
        new(Bea, new TeamPage("U10 Piger", "Eksempel IF", [.. activities.Select(pair => pair.Activity)]), [.. activities.Select(pair => pair.Details)]);

    private KampKlarStore Open() => Value(KampKlarStore.Open(_path, new FixedTime(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero))));

    private static string Disposed(KampKlarStore store)
    {
        store.Dispose();
        return "opened";
    }

    // Runs SQL on its own connection and returns the first column of each row.
    private List<string> Sql(string sql)
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? "");
        }

        return rows;
    }

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        T value => value,
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
    };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
