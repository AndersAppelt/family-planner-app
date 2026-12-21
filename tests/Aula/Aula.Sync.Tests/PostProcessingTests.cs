using System.Text.Json;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync.Tests;

[TestFixture]
public class PostProcessingTests
{
    private string _path = "";
    private AulaStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-posts-{Guid.NewGuid():N}.db");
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
    public void Post_FillsPostsAndOnlyItsChildren()
    {
        StorePost(31001, "Test: Juleklip", Profile(2002, "Test Barn", "child"), Profile(2009, "Test Kollega", "employee"));

        Assert.That(Process(), Is.EqualTo(1));
        Assert.That(Rows("SELECT id, title, posted_at, author, html FROM aula_posts"), Is.EqualTo(new[]
        {
            "31001|Test: Juleklip|2026-11-28T08:00:00.0000000+00:00|Test Lærer|<p>Test 31001</p>",
        }));
        Assert.That(Rows("SELECT post_id, child_profile_id, name FROM aula_post_children"), Is.EqualTo(new[] { "31001|2002|Test Barn" }));
    }

    [Test]
    public void ChangedPost_IsUpdatedNotDuplicated()
    {
        StorePost(31001, "Test: Juleklip", Profile(2002, "Test Barn", "child"));
        _ = Process(); // first run

        StorePost(31001, "Test: Juleklip flyttet", Profile(2002, "Test Barn", "child"));

        Assert.That(Process(), Is.EqualTo(1));
        Assert.That(Rows("SELECT id, title FROM aula_posts"), Is.EqualTo(new[] { "31001|Test: Juleklip flyttet" }));
        Assert.That(Rows("SELECT post_id, child_profile_id FROM aula_post_children"), Is.EqualTo(new[] { "31001|2002" }));
    }

    private int Process() => new PostProcessing(_store).Process() switch
    {
        int count => count,
        Error error => throw new AssertionException(error.Message),
    };

    private void StorePost(int id, string title, params object[] relatedProfiles) =>
        _ = _store.Upsert(new AulaItem(PostSync.Kind, id.ToString(), JsonSerializer.Serialize(new
        {
            id,
            title,
            content = new { html = $"<p>Test {id}</p>" },
            timestamp = "2026-11-28T09:00:00+01:00",
            ownerProfile = Profile(2003, "Test Lærer", "employee"),
            relatedProfiles,
            attachments = Array.Empty<object>(),
        }))) switch
        {
            UpsertOutcome outcome => outcome,
            Error error => throw new AssertionException(error.Message),
        };

    private static object Profile(int profileId, string fullName, string role) => new { profileId, fullName, role };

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
