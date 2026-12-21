using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class ChildProcessingTests
{
    private string _path = "";
    private AulaStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-children-{Guid.NewGuid():N}.db");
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
    public void SyncedChildren_FillChildrenWithBothIds()
    {
        _ = Sync(Child(1002, 2002, "Test Barn"), Child(1003, 2003, "Test Barn To")); // counts are tested below

        Assert.That(Process(), Is.EqualTo(2));
        Assert.That(Rows("SELECT institution_profile_id, profile_id, name FROM aula_children ORDER BY institution_profile_id"),
            Is.EqualTo(new[] { "1002|2002|Test Barn", "1003|2003|Test Barn To" }));
    }

    [Test]
    public void RenamedChild_IsUpdatedNotDuplicated()
    {
        _ = Sync(Child(1002, 2002, "Test Barn")); // first sync
        _ = Process(); // first run

        SyncCounts counts = Sync(Child(1002, 2002, "Test Barn Omdøbt"));

        Assert.That(counts, Is.EqualTo(new SyncCounts(0, 1, 0)));
        Assert.That(Process(), Is.EqualTo(1));
        Assert.That(Rows("SELECT institution_profile_id, name FROM aula_children"), Is.EqualTo(new[] { "1002|Test Barn Omdøbt" }));
    }

    private static ProfileContextChild Child(int id, int profileId, string name) =>
        new() { Id = id, ProfileId = profileId, Name = name, UserId = $"testbarn{id}" };

    private SyncCounts Sync(params ProfileContextChild[] children) => new ChildSync(_store, children).Sync() switch
    {
        SyncCounts counts => counts,
        Error error => throw new AssertionException(error.Message),
    };

    private int Process() => new ChildProcessing(_store).Process() switch
    {
        int count => count,
        Error error => throw new AssertionException(error.Message),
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
