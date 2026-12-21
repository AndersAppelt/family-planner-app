using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class GuardianProcessingTests
{
    private string _path = "";
    private AulaStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-guardians-{Guid.NewGuid():N}.db");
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
    public void TheGuardian_FillsOneRowPerInstitutionWithBothIds()
    {
        SyncCounts counts = Sync(Context("Test Forælder", 1001, 1004));

        Assert.That(counts, Is.EqualTo(new SyncCounts(2, 0, 0)));
        Assert.That(Process(), Is.EqualTo(2));
        Assert.That(Rows("SELECT institution_profile_id, profile_id, name FROM aula_guardians ORDER BY institution_profile_id"),
            Is.EqualTo(new[] { "1001|2001|Test Forælder", "1004|2001|Test Forælder" }));
    }

    [Test]
    public void RenamedGuardian_IsUpdatedNotDuplicated()
    {
        _ = Sync(Context("Test Forælder", 1001)); // first sync
        _ = Process(); // first run

        SyncCounts counts = Sync(Context("Test Forælder Omdøbt", 1001));

        Assert.That(counts, Is.EqualTo(new SyncCounts(0, 1, 0)));
        Assert.That(Process(), Is.EqualTo(1));
        Assert.That(Rows("SELECT institution_profile_id, name FROM aula_guardians"), Is.EqualTo(new[] { "1001|Test Forælder Omdøbt" }));
    }

    private static ProfileContext Context(string name, params int[] institutionProfileIds) => new()
    {
        Id = 5001,
        PortalRole = "guardian",
        UserId = "testforaelder01",
        InstitutionProfile = new ProfileContextInstitutionProfile { ProfileId = 2001, FullName = name },
        Institutions = [.. institutionProfileIds.Select(id => new ProfileContextInstitution
        {
            InstitutionProfileId = id,
            InstitutionCode = $"{id}",
            Name = "Testskolen",
            Children = [],
        })],
    };

    private SyncCounts Sync(ProfileContext context) => new GuardianSync(_store, context).Sync() switch
    {
        SyncCounts counts => counts,
        Error error => throw new AssertionException(error.Message),
    };

    private int Process() => new GuardianProcessing(_store).Process() switch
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
