using System.Globalization;
using Family.Core;
using KampKlar.Client;
using Microsoft.Data.Sqlite;

namespace KampKlar.Sync;

/// <summary>What saving one child's activities did: how many were listed, and how many were added, changed or removed.</summary>
public sealed record SyncCounts(int Activities, int Added, int Changed, int Removed);

/// <summary>A child as last synced: the team and club KampKlar shows, and when the sync read them.</summary>
public sealed record StoredChild(string Name, string Team, string Club, DateTimeOffset SyncedAt);

/// <summary>
/// An activity as last read. Dates are yyyy-MM-dd and times HH:mm, Danish time as KampKlar shows them; replies and
/// counts are the comma-separated text the sync stored. <see cref="RemovedAt"/> is set when it left the list early.
/// </summary>
public sealed record StoredActivity(string Child, long Id, string Title, string Type, string Date, string? Start, string? End,
    string? MeetingTime, string? MeetingPlace, string? Pool, string MyStatus, string? StatusInfo, string Replies, string Counts,
    DateTimeOffset? RemovedAt);

/// <summary>Someone on an activity's participant list.</summary>
public sealed record StoredParticipant(string Name, string Status, bool IsCoach);

/// <summary>One line of the change log.</summary>
public sealed record StoredChange(DateTimeOffset ChangedAt, string Child, long ActivityId, string Title, string Kind, string What);

/// <summary>
/// KampKlar's tables in the family's SQLite file: the children, their activities as last read, who takes part, and
/// a log of what changed between syncs. Aula owns the file's <c>user_version</c>, so KampKlar keeps its own schema
/// version in <c>kampklar_schema</c>.
/// </summary>
public sealed class KampKlarStore : IDisposable
{
    private const int SchemaVersion = 1;

    private readonly SqliteConnection _connection;
    private readonly TimeProvider _timeProvider;

    private KampKlarStore(SqliteConnection connection, TimeProvider timeProvider)
    {
        _connection = connection;
        _timeProvider = timeProvider;
    }

    /// <summary>Opens the database file, creating it and KampKlar's tables if needed.</summary>
    public static Result<KampKlarStore> Open(string path, TimeProvider? timeProvider = null)
    {
        SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        try
        {
            connection.Open();
            _ = Execute(connection, null, "CREATE TABLE IF NOT EXISTS kampklar_schema (version INTEGER NOT NULL)"); // returns nothing
            int version = Convert.ToInt32(Scalar(connection, "SELECT coalesce(max(version), 0) FROM kampklar_schema"), CultureInfo.InvariantCulture);
            if (version > SchemaVersion)
            {
                connection.Dispose();
                return new Error("kampklar.newer_schema",
                    $"{path} has KampKlar schema version {version}; this build knows up to {SchemaVersion}. Update the app.");
            }

            // WAL lets readers (the MCP server) read while the sync writes. Aula's store sets it too.
            _ = Scalar(connection, "PRAGMA journal_mode = WAL"); // returns the new mode, not needed
            if (version < 1)
            {
                // Dates are yyyy-MM-dd and times HH:mm, local to Denmark as KampKlar shows them; *_at columns are UTC.
                // A child is known by the name KampKlar shows in the chooser.
                _ = Execute(connection, null, """
                    CREATE TABLE kampklar_children (
                        name TEXT PRIMARY KEY,
                        team TEXT NOT NULL,
                        club TEXT NOT NULL,
                        synced_at TEXT NOT NULL
                    );
                    CREATE TABLE kampklar_activities (
                        child TEXT NOT NULL,
                        id INTEGER NOT NULL,
                        title TEXT NOT NULL,
                        type TEXT NOT NULL,
                        date TEXT NOT NULL,
                        start_time TEXT,
                        end_time TEXT,
                        meeting_time TEXT,
                        meeting_place TEXT,
                        pool TEXT,
                        my_status TEXT NOT NULL,
                        status_info TEXT,
                        replies TEXT NOT NULL,
                        counts TEXT NOT NULL,
                        synced_at TEXT NOT NULL,
                        removed_at TEXT,
                        PRIMARY KEY (child, id)
                    );
                    CREATE TABLE kampklar_participants (
                        child TEXT NOT NULL,
                        activity_id INTEGER NOT NULL,
                        name TEXT NOT NULL,
                        status TEXT NOT NULL,
                        is_coach INTEGER NOT NULL
                    );
                    CREATE INDEX kampklar_participants_activity ON kampklar_participants (child, activity_id);
                    CREATE TABLE kampklar_changes (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        changed_at TEXT NOT NULL,
                        child TEXT NOT NULL,
                        activity_id INTEGER NOT NULL,
                        title TEXT NOT NULL,
                        kind TEXT NOT NULL,
                        what TEXT NOT NULL
                    );
                    INSERT INTO kampklar_schema (version) VALUES (1);
                    """); // returns nothing
            }

            return new KampKlarStore(connection, timeProvider ?? TimeProvider.System);
        }
        catch (SqliteException exception)
        {
            connection.Dispose();
            return new Error("kampklar.store_open_failed", $"Could not open {path}: {exception.Message}");
        }
    }

    /// <summary>
    /// Saves what was read for one child, in one transaction, and logs what changed since the last sync: activities
    /// added, changed (title, type, date, time, meeting, pool, the child's status, status sentence or possible replies),
    /// or removed. Removed means gone from the list while its date is still within the list's period; activities
    /// that are simply past drop off without a log line. The first sync of a child logs nothing.
    /// </summary>
    public Result<SyncCounts> SaveChild(ChildActivities read, DateOnly today)
    {
        Dictionary<long, ActivityDetails> details = read.Details.ToDictionary(detail => detail.Id);
        if (read.Team.Activities.Any(activity => !details.ContainsKey(activity.Id)))
        {
            return new Error("kampklar.missing_details", $"Some of {read.Child.Name}'s activities were read without their details.");
        }

        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            string now = _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
            string child = read.Child.Name;
            _ = Execute(_connection, transaction, """
                INSERT INTO kampklar_children (name, team, club, synced_at) VALUES ($name, $team, $club, $now)
                ON CONFLICT (name) DO UPDATE SET team = excluded.team, club = excluded.club, synced_at = excluded.synced_at
                """, ("$name", child), ("$team", read.Team.Team), ("$club", read.Team.Club), ("$now", now));

            Dictionary<long, (Row Row, bool Removed)> stored = StoredRows(transaction, child);
            bool firstSync = stored.Count == 0;
            int added = 0, changed = 0, removed = 0;
            foreach (Activity activity in read.Team.Activities)
            {
                ActivityDetails detail = details[activity.Id];
                Row row = Row.Of(activity, detail);
                List<string> differences = stored.TryGetValue(activity.Id, out (Row Row, bool Removed) old)
                    ? [.. (old.Removed ? ["back on the list"] : Array.Empty<string>()), .. old.Row.Differences(row)]
                    : [];
                SaveActivity(transaction, child, activity.Id, row, Counts(activity), now);
                SaveParticipants(transaction, child, activity.Id, detail.Participants);
                if (!stored.ContainsKey(activity.Id) && !firstSync)
                {
                    Log(transaction, now, child, activity.Id, row.Title, "added", $"{row.Date} {row.Time}".Trim());
                    added++;
                }
                else if (differences.Count > 0)
                {
                    Log(transaction, now, child, activity.Id, row.Title, "changed", string.Join("; ", differences));
                    changed++;
                }
            }

            // The list runs from the last few days into the coming weeks; only a gap inside that period is a removal.
            HashSet<long> listed = [.. read.Team.Activities.Select(activity => activity.Id)];
            string? lastDate = read.Team.Activities.Count == 0 ? null : read.Team.Activities.Max(activity => activity.Date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string todayText = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach ((long id, (Row row, bool wasRemoved)) in stored)
            {
                if (!listed.Contains(id) && !wasRemoved && lastDate is not null
                    && string.CompareOrdinal(row.Date, todayText) >= 0 && string.CompareOrdinal(row.Date, lastDate) <= 0)
                {
                    _ = Execute(_connection, transaction, "UPDATE kampklar_activities SET removed_at = $now WHERE child = $child AND id = $id",
                        ("$now", now), ("$child", child), ("$id", id));
                    Log(transaction, now, child, id, row.Title, "removed", $"{row.Date} {row.Time}".Trim());
                    removed++;
                }
            }

            transaction.Commit();
            return new SyncCounts(read.Team.Activities.Count, added, changed, removed);
        }
        catch (SqliteException exception)
        {
            return new Error("kampklar.store_write_failed", $"Could not save {read.Child.Name}'s activities: {exception.Message}");
        }
    }

    /// <summary>The children synced so far, by name.</summary>
    public Result<List<StoredChild>> Children() =>
        Query("SELECT name, team, club, synced_at FROM kampklar_children ORDER BY name",
            reader => new StoredChild(reader.GetString(0), reader.GetString(1), reader.GetString(2), Time(reader.GetString(3))));

    /// <summary>All children's activities dated from <paramref name="from"/> to <paramref name="to"/>, both included, by date and time.</summary>
    public Result<List<StoredActivity>> Activities(DateOnly from, DateOnly to) =>
        Query($"SELECT {ActivityColumns} FROM kampklar_activities WHERE date BETWEEN $from AND $to ORDER BY date, start_time, child",
            ReadActivity, ("$from", Day(from)), ("$to", Day(to)));

    /// <summary>The activity with this id, once for each child it is listed for (usually one).</summary>
    public Result<List<StoredActivity>> Activity(long id) =>
        Query($"SELECT {ActivityColumns} FROM kampklar_activities WHERE id = $id ORDER BY child", ReadActivity, ("$id", id));

    /// <summary>The participant list of one child's activity, in the order KampKlar shows it.</summary>
    public Result<List<StoredParticipant>> Participants(string child, long activityId) =>
        Query("SELECT name, status, is_coach FROM kampklar_participants WHERE child = $child AND activity_id = $id ORDER BY rowid",
            reader => new StoredParticipant(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) == 1),
            ("$child", child), ("$id", activityId));

    /// <summary>The change log from <paramref name="since"/> on, newest first.</summary>
    public Result<List<StoredChange>> Changes(DateTimeOffset since) =>
        Query("SELECT changed_at, child, activity_id, title, kind, what FROM kampklar_changes WHERE changed_at >= $since ORDER BY id DESC",
            reader => new StoredChange(Time(reader.GetString(0)), reader.GetString(1), reader.GetInt64(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5)),
            ("$since", since.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));

    public void Dispose() => _connection.Dispose();

    private const string ActivityColumns = "child, id, title, type, date, start_time, end_time, meeting_time, meeting_place, pool, " +
        "my_status, status_info, replies, counts, removed_at";

    private static StoredActivity ReadActivity(SqliteDataReader reader)
    {
        string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
        return new StoredActivity(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
            Text(5), Text(6), Text(7), Text(8), Text(9), reader.GetString(10), Text(11), reader.GetString(12), reader.GetString(13),
            Text(14) is string removedAt ? Time(removedAt) : null);
    }

    private Result<List<T>> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = sql;
            foreach ((string name, object value) in parameters)
            {
                _ = command.Parameters.AddWithValue(name, value);
            }

            using SqliteDataReader reader = command.ExecuteReader();
            List<T> rows = [];
            while (reader.Read())
            {
                rows.Add(read(reader));
            }

            return rows;
        }
        catch (SqliteException exception)
        {
            return new Error("kampklar.store_read_failed", $"Could not read KampKlar data: {exception.Message}");
        }
    }

    // Times are stored with "O", so they always parse; changed_at is UTC and compares as text.
    private static DateTimeOffset Time(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private Dictionary<long, (Row Row, bool Removed)> StoredRows(SqliteTransaction transaction, string child)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT id, title, type, date, start_time, end_time, meeting_time, meeting_place, pool, my_status, status_info, replies, removed_at
            FROM kampklar_activities WHERE child = $child
            """;
        _ = command.Parameters.AddWithValue("$child", child);
        using SqliteDataReader reader = command.ExecuteReader();
        Dictionary<long, (Row, bool)> rows = [];
        while (reader.Read())
        {
            string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
            rows[reader.GetInt64(0)] = (new Row(reader.GetString(1), reader.GetString(2), reader.GetString(3), Text(4), Text(5), Text(6), Text(7),
                Text(8), reader.GetString(9), Text(10), reader.GetString(11)), !reader.IsDBNull(12));
        }

        return rows;
    }

    private void SaveActivity(SqliteTransaction transaction, string child, long id, Row row, string counts, string now) =>
        _ = Execute(_connection, transaction, """
            INSERT INTO kampklar_activities (child, id, title, type, date, start_time, end_time, meeting_time, meeting_place, pool,
                my_status, status_info, replies, counts, synced_at, removed_at)
            VALUES ($child, $id, $title, $type, $date, $start, $end, $meetingTime, $meetingPlace, $pool, $status, $statusInfo, $replies,
                $counts, $now, NULL)
            ON CONFLICT (child, id) DO UPDATE SET title = excluded.title, type = excluded.type, date = excluded.date,
                start_time = excluded.start_time, end_time = excluded.end_time, meeting_time = excluded.meeting_time,
                meeting_place = excluded.meeting_place, pool = excluded.pool, my_status = excluded.my_status,
                status_info = excluded.status_info, replies = excluded.replies, counts = excluded.counts,
                synced_at = excluded.synced_at, removed_at = NULL
            """, ("$child", child), ("$id", id), ("$title", row.Title), ("$type", row.Type), ("$date", row.Date), ("$start", row.Start),
            ("$end", row.End), ("$meetingTime", row.MeetingTime), ("$meetingPlace", row.MeetingPlace), ("$pool", row.Pool),
            ("$status", row.MyStatus), ("$statusInfo", row.StatusInfo), ("$replies", row.Replies), ("$counts", counts), ("$now", now));

    // The list is replaced as a whole: who takes part changes all the time and is not logged.
    private void SaveParticipants(SqliteTransaction transaction, string child, long activityId, List<Participant> participants)
    {
        _ = Execute(_connection, transaction, "DELETE FROM kampklar_participants WHERE child = $child AND activity_id = $id",
            ("$child", child), ("$id", activityId));
        foreach (Participant participant in participants)
        {
            _ = Execute(_connection, transaction, """
                INSERT INTO kampklar_participants (child, activity_id, name, status, is_coach) VALUES ($child, $id, $name, $status, $coach)
                """, ("$child", child), ("$id", activityId), ("$name", participant.Name), ("$status", participant.Status),
                ("$coach", participant.IsCoach ? 1 : 0));
        }
    }

    private void Log(SqliteTransaction transaction, string now, string child, long activityId, string title, string kind, string what) =>
        _ = Execute(_connection, transaction, """
            INSERT INTO kampklar_changes (changed_at, child, activity_id, title, kind, what) VALUES ($now, $child, $id, $title, $kind, $what)
            """, ("$now", now), ("$child", child), ("$id", activityId), ("$title", title), ("$kind", kind), ("$what", what));

    private static string Counts(Activity activity) => string.Join(", ", activity.Counts.Select(count => $"{count.Status} {count.Count}"));

    private static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            _ = command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    // An activity as stored, in the text form the table holds, so stored and newly read rows compare directly.
    private sealed record Row(string Title, string Type, string Date, string? Start, string? End, string? MeetingTime, string? MeetingPlace,
        string? Pool, string MyStatus, string? StatusInfo, string Replies)
    {
        public string Time => Start is null ? "" : $"{Start}-{End}";

        public static Row Of(Activity activity, ActivityDetails details) =>
            new(activity.Title, activity.Type, activity.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Clock(activity.Start),
                Clock(activity.End), Clock(activity.MeetingTime), activity.MeetingPlace, activity.Pool, activity.MyStatus, details.StatusInfo,
                string.Join(", ", details.Replies));

        // "status Ikke svaret → Tilmeldt"; an empty value is shown as "none".
        public IEnumerable<string> Differences(Row now) =>
            new (string Label, string? Before, string? After)[]
            {
                ("title", Title, now.Title), ("type", Type, now.Type), ("date", Date, now.Date), ("time", Time, now.Time),
                ("meeting time", MeetingTime, now.MeetingTime), ("meeting place", MeetingPlace, now.MeetingPlace), ("pool", Pool, now.Pool),
                ("status", MyStatus, now.MyStatus), ("status sentence", StatusInfo, now.StatusInfo), ("replies", Replies, now.Replies),
            }
            .Where(field => (field.Before ?? "") != (field.After ?? ""))
            .Select(field => $"{field.Label} {Shown(field.Before)} → {Shown(field.After)}");

        private static string Shown(string? value) => string.IsNullOrEmpty(value) ? "none" : value;

        private static string? Clock(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture);
    }
}
