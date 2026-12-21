using System.Text.Json;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class WeeklyLetterProcessingTests
{
    private string _path = "";
    private AulaStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-letters-{Guid.NewGuid():N}.db");
        _store = AulaStore.Open(_path) switch
        {
            AulaStore store => store,
            Error error => throw new AssertionException(error.Message),
        };
    }

    [TearDown]
    public void TearDown()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools(); // pooled connections keep the file open
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(_path + suffix);
        }
    }

    [Test]
    public void LettersOfEveryChild_GetOneRowEachWithTheWeekFromTheItemId()
    {
        StoreChild("testbarn01", "Test Barn", "2026-W49", Letter(501, "Test 2.A", "<p>Uge 49</p>"), Letter(502, "Test Fritid", "<p>Fritid</p>"));
        StoreChild("testbarn02", "Test Søskende", "2026-W49");

        Assert.That(Process(), Is.EqualTo(2));
        Assert.That(Rows("""
            SELECT week, child_uni_login, child_name, institution_code, institution_name, group_id, group_name, html
            FROM aula_weekly_letters ORDER BY group_id
            """), Is.EqualTo(new[]
        {
            "2026-W49|testbarn01|Test Barn|280001|Test Skole|501|Test 2.A|<p>Uge 49</p>",
            "2026-W49|testbarn01|Test Barn|280001|Test Skole|502|Test Fritid|<p>Fritid</p>",
        }));
    }

    [Test]
    public void ChangedLetter_IsUpdatedNotDuplicated()
    {
        StoreChild("testbarn01", "Test Barn", "2026-W49", Letter(501, "Test 2.A", "<p>Uge 49</p>"));
        _ = Process(); // first run

        StoreChild("testbarn01", "Test Barn", "2026-W49", Letter(501, "Test 2.A", "<p>Uge 49, rettet</p>"));
        _ = Process();

        Assert.That(Rows("SELECT week, group_id, html FROM aula_weekly_letters"), Is.EqualTo(new[] { "2026-W49|501|<p>Uge 49, rettet</p>" }));
    }

    [Test]
    public void SameGroupInAnotherWeek_IsItsOwnRow()
    {
        StoreChild("testbarn01", "Test Barn", "2026-W49", Letter(501, "Test 2.A", "<p>Uge 49</p>"));
        StoreChild("testbarn01", "Test Barn", "2026-W50", Letter(501, "Test 2.A", "<p>Uge 50</p>"));

        Assert.That(Process(), Is.EqualTo(2));
        Assert.That(Rows("SELECT week FROM aula_weekly_letters ORDER BY week"), Is.EqualTo(new[] { "2026-W49", "2026-W50" }));
    }

    private int Process() => new WeeklyLetterProcessing(_store).Process() switch
    {
        int count => count,
        Error error => throw new AssertionException(error.Message),
    };

    // Shaped like one entry of MinUddannelse's "personer", as the sync stores it.
    private void StoreChild(string uniLogin, string name, string week, params object[] letters) =>
        _ = _store.Upsert(new AulaItem(WeeklyLetterSync.Kind, $"{uniLogin}:{week}", JsonSerializer.Serialize(new
        {
            id = 900001,
            navn = name,
            uniLogin,
            institutioner = new[] { new { kode = 280001, navn = "Test Skole", ugebreve = letters } },
        }))) switch
        {
            UpsertOutcome outcome => outcome,
            Error error => throw new AssertionException(error.Message),
        };

    private static object Letter(int groupId, string groupName, string html) => new
    {
        uge = 49,
        tilknytningId = groupId,
        tilknytningNavn = groupName,
        indhold = html,
        sortOrder = 1,
    };

    private List<string> Rows(string sql)
    {
        using SqliteConnection connection = new($"Data Source={_path}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(index => reader.GetValue(index).ToString())));
        }

        return rows;
    }
}
