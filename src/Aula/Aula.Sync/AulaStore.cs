using System.Globalization;
using System.Text.RegularExpressions;
using Aula.Client;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Aula.Sync;

/// <summary>One Aula item as fetched: its kind (such as "thread"), Aula's id for it, and its raw JSON.</summary>
public sealed record AulaItem(string Kind, string AulaId, string Json);

/// <summary>How many threads and messages a processing run wrote.</summary>
public sealed record ProcessedCounts(int Threads, int Messages);

/// <summary>
/// When an item from Aula last changed (null when nothing is stored yet), and how many processed threads, weekly
/// letters and posts there are.
/// </summary>
public sealed record AulaStatus(DateTimeOffset? LastChanged, int Threads, int WeeklyLetters, int Posts);

/// <summary>
/// A processed message: Aula's id for it, when it was sent, who sent it (null for Aula's own) and its HTML (null if
/// none).
/// </summary>
public sealed record StoredMessage(string Id, DateTimeOffset SentAt, string? Sender, string? Html);

/// <summary>A thread with its last message. Children are the names it is about, joined by ", ".</summary>
public sealed record ThreadSummary(int Id, string Subject, string Children, bool Sensitive, StoredMessage LastMessage);

/// <summary>A thread with all its stored messages, oldest first.</summary>
public sealed record StoredThread(int Id, string Subject, string Children, bool Sensitive, IReadOnlyList<StoredMessage> Messages);

/// <summary>
/// One class or group's weekly letter for an ISO week ("2026-W49"). Children are the family's children who got it,
/// joined by ", ": siblings in the same group get the same letter.
/// </summary>
public sealed record StoredWeeklyLetter(string Week, string Institution, string Group, string Children, string Html);

/// <summary>
/// A downloaded attachment: Aula's file id, the item it was found in (its kind and Aula id, and the message's id for a
/// thread's messages), its name, where the file is, relative to the attachments folder, and its text when it is a PDF:
/// null until <see cref="AttachmentTextSync"/> has read it, empty when it has none.
/// </summary>
public sealed record StoredAttachment(long FileId, string ItemKind, string ItemId, string? MessageId, string Name, string Path,
    string? Text = null);

/// <summary>A post with the children it is about, joined by ", ".</summary>
public sealed record StoredPost(int Id, string Title, DateTimeOffset PostedAt, string Author, string Children, string Html);

/// <summary>
/// A calendar event with the children whose calendar it is in, joined by ", ". <see cref="DeletedAt"/> is set when
/// Aula stopped returning it. An all-day event's times are its dates at midnight UTC, as Aula sends them.
/// </summary>
public sealed record StoredEvent(int Id, string Title, string Type, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool AllDay,
    string? Place, string Children, DateTimeOffset? DeletedAt);

public enum UpsertOutcome
{
    Inserted,
    Updated,
    Unchanged,
}

/// <summary>
/// Raw Aula items in the family's SQLite file. An item is only written when its JSON changed,
/// and <c>updated_at</c> then tells later steps (cleaning, digest) what is new.
/// </summary>
public sealed partial class AulaStore : IDisposable
{
    private const int SchemaVersion = 10;

    private readonly SqliteConnection _connection;
    private readonly TimeProvider _timeProvider;

    private AulaStore(SqliteConnection connection, TimeProvider timeProvider)
    {
        _connection = connection;
        _timeProvider = timeProvider;
    }

    /// <summary>Opens the database file, creating it and its tables if needed.</summary>
    public static Result<AulaStore> Open(string path, TimeProvider? timeProvider = null)
    {
        SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        try
        {
            connection.Open();
            int version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version"));
            if (version > SchemaVersion)
            {
                connection.Dispose();
                return new Error("store.newer_schema",
                    $"{path} has schema version {version}; this build knows up to {SchemaVersion}. Update the app.");
            }

            // WAL lets readers (cleaning, digest) read while the sync writes.
            _ = Scalar(connection, "PRAGMA journal_mode = WAL"); // returns the new mode, not needed
            if (version < 1)
            {
                _ = Scalar(connection, """
                    CREATE TABLE aula_items (
                        kind TEXT NOT NULL,
                        aula_id TEXT NOT NULL,
                        json TEXT NOT NULL,
                        updated_at TEXT NOT NULL,
                        PRIMARY KEY (kind, aula_id)
                    );
                    PRAGMA user_version = 1;
                    """); // returns nothing
            }

            if (version < 2)
            {
                // Processed tables, filled from aula_items. Rows are never deleted: messages outlive the raw page.
                _ = Scalar(connection, """
                    CREATE TABLE aula_threads (
                        id INTEGER PRIMARY KEY,
                        subject TEXT NOT NULL,
                        sensitive INTEGER NOT NULL
                    );
                    CREATE TABLE aula_thread_children (
                        thread_id INTEGER NOT NULL,
                        child_profile_id INTEGER NOT NULL,
                        name TEXT NOT NULL,
                        PRIMARY KEY (thread_id, child_profile_id)
                    );
                    CREATE TABLE aula_messages (
                        thread_id INTEGER NOT NULL,
                        id TEXT NOT NULL,
                        sent_at TEXT NOT NULL,
                        sender TEXT,
                        html TEXT,
                        PRIMARY KEY (thread_id, id)
                    );
                    PRAGMA user_version = 2;
                    """); // returns nothing
            }

            if (version < 3)
            {
                // One row per child per week per class or group; siblings in the same class each get the letter.
                _ = Scalar(connection, """
                    CREATE TABLE aula_weekly_letters (
                        week TEXT NOT NULL,
                        child_uni_login TEXT NOT NULL,
                        child_name TEXT NOT NULL,
                        institution_code INTEGER NOT NULL,
                        institution_name TEXT NOT NULL,
                        group_id INTEGER NOT NULL,
                        group_name TEXT NOT NULL,
                        html TEXT NOT NULL,
                        PRIMARY KEY (week, child_uni_login, institution_code, group_id)
                    );
                    PRAGMA user_version = 3;
                    """); // returns nothing
            }

            if (version < 4)
            {
                _ = Scalar(connection, """
                    CREATE TABLE aula_posts (
                        id INTEGER PRIMARY KEY,
                        title TEXT NOT NULL,
                        posted_at TEXT NOT NULL,
                        author TEXT NOT NULL,
                        html TEXT NOT NULL
                    );
                    CREATE TABLE aula_post_children (
                        post_id INTEGER NOT NULL,
                        child_profile_id INTEGER NOT NULL,
                        name TEXT NOT NULL,
                        PRIMARY KEY (post_id, child_profile_id)
                    );
                    PRAGMA user_version = 4;
                    """); // returns nothing
            }

            if (version < 5)
            {
                // Downloaded attachment files. The item is the aula_items row the attachment was found in; the path is
                // relative to the attachments folder.
                _ = Scalar(connection, """
                    CREATE TABLE aula_attachments (
                        file_id INTEGER PRIMARY KEY,
                        item_kind TEXT NOT NULL,
                        item_id TEXT NOT NULL,
                        message_id TEXT,
                        name TEXT NOT NULL,
                        path TEXT NOT NULL,
                        downloaded_at TEXT NOT NULL
                    );
                    PRAGMA user_version = 5;
                    """); // returns nothing
            }

            if (version < 6)
            {
                // Set when Aula stops returning an item it returned before, such as a cancelled calendar event.
                _ = Scalar(connection, """
                    ALTER TABLE aula_items ADD COLUMN deleted_at TEXT;
                    PRAGMA user_version = 6;
                    """); // returns nothing
            }

            if (version < 7)
            {
                // The profiles are institution profile ids, the children's or the guardian's, without names.
                _ = Scalar(connection, """
                    CREATE TABLE aula_calendar_events (
                        id INTEGER PRIMARY KEY,
                        title TEXT NOT NULL,
                        type TEXT NOT NULL,
                        starts_at TEXT NOT NULL,
                        ends_at TEXT NOT NULL,
                        all_day INTEGER NOT NULL,
                        place TEXT,
                        deleted_at TEXT
                    );
                    CREATE TABLE aula_calendar_event_profiles (
                        event_id INTEGER NOT NULL,
                        profile_id INTEGER NOT NULL,
                        PRIMARY KEY (event_id, profile_id)
                    );
                    PRAGMA user_version = 7;
                    """); // returns nothing
            }

            if (version < 8)
            {
                // Links the two ids Aula has for a child: calendar events use the institution profile id, threads and
                // posts the profile id.
                _ = Scalar(connection, """
                    CREATE TABLE aula_children (
                        institution_profile_id INTEGER PRIMARY KEY,
                        profile_id INTEGER NOT NULL,
                        name TEXT NOT NULL
                    );
                    PRAGMA user_version = 8;
                    """); // returns nothing
            }

            if (version < 9)
            {
                // A PDF attachment's text: null until read, empty when it has none (a scan, a damaged file).
                _ = Scalar(connection, """
                    ALTER TABLE aula_attachments ADD COLUMN text TEXT;
                    PRAGMA user_version = 9;
                    """); // returns nothing
            }

            if (version < 10)
            {
                // The parent who logged in, with the same two ids as aula_children, one row per institution
                // (docs/features/member-links.md).
                _ = Scalar(connection, """
                    CREATE TABLE aula_guardians (
                        institution_profile_id INTEGER PRIMARY KEY,
                        profile_id INTEGER NOT NULL,
                        name TEXT NOT NULL
                    );
                    PRAGMA user_version = 10;
                    """); // returns nothing
            }

            return new AulaStore(connection, timeProvider ?? TimeProvider.System);
        }
        catch (SqliteException exception)
        {
            connection.Dispose();
            return new Error("store.open_failed", $"Could not open {path}: {exception.Message}");
        }
    }

    /// <summary>
    /// Saves the item unless the stored JSON is identical, and says which happened. JSON that differs only in the
    /// signatures of Aula's signed links is saved, so the stored links work, but counts as unchanged and keeps its
    /// <c>updated_at</c>: Aula signs every link anew on each fetch.
    /// </summary>
    public Result<UpsertOutcome> Upsert(AulaItem item)
    {
        try
        {
            return UpsertOrThrow(item, transaction: null);
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save {item.Kind} {item.AulaId}: {exception.Message}");
        }
    }

    /// <summary>
    /// Marks the given items deleted, with <c>deleted_at</c> and <c>updated_at</c> set to now, unless they already are
    /// or aren't stored. Returns how many it marked. Saving an item again clears the mark.
    /// </summary>
    public Result<int> MarkDeleted(string kind, IReadOnlyList<string> aulaIds)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            string now = _timeProvider.GetUtcNow().ToString("O");
            int marked = 0;
            foreach (string aulaId in aulaIds)
            {
                using SqliteCommand command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE aula_items SET deleted_at = $now, updated_at = $now
                    WHERE kind = $kind AND aula_id = $id AND deleted_at IS NULL
                    """;
                _ = command.Parameters.AddWithValue("$kind", kind);
                _ = command.Parameters.AddWithValue("$id", aulaId);
                _ = command.Parameters.AddWithValue("$now", now);
                marked += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return marked;
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not mark {aulaIds.Count} {kind} items deleted: {exception.Message}");
        }
    }

    /// <summary>Saves the items in one transaction, like <see cref="Upsert"/>; all are saved or none.</summary>
    public Result<List<UpsertOutcome>> UpsertAll(IReadOnlyList<AulaItem> items)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            List<UpsertOutcome> outcomes = items.Select(item => UpsertOrThrow(item, transaction)).ToList();
            transaction.Commit();
            return outcomes;
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save {items.Count} items: {exception.Message}");
        }
    }

    /// <summary>
    /// Ids of stored threads whose latest message is not among their stored messages: new threads, and threads with
    /// a new message. Sensitive threads are included; the saved session reads them like any other.
    /// </summary>
    public Result<List<string>> ThreadsWithNewMessages(string threadKind, string messagesKind)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                SELECT thread.aula_id FROM aula_items thread
                LEFT JOIN aula_items messages ON messages.kind = $messagesKind AND messages.aula_id = thread.aula_id
                WHERE thread.kind = $threadKind
                  AND (messages.json IS NULL OR NOT EXISTS (
                      SELECT 1 FROM json_each(messages.json, '$.messages') message
                      WHERE json_extract(message.value, '$.id') = json_extract(thread.json, '$.latestMessage.id')))
                ORDER BY thread.aula_id
                """;
            _ = command.Parameters.AddWithValue("$threadKind", threadKind);
            _ = command.Parameters.AddWithValue("$messagesKind", messagesKind);
            using SqliteDataReader reader = command.ExecuteReader();
            List<string> ids = [];
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }

            return ids;
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not find threads with new messages: {exception.Message}");
        }
    }

    /// <summary>Stored items of the given kind whose JSON changed at or after <paramref name="since"/>.</summary>
    public Result<List<AulaItem>> ItemsChangedSince(string kind, DateTimeOffset since)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "SELECT aula_id, json FROM aula_items WHERE kind = $kind AND updated_at >= $since ORDER BY aula_id";
            _ = command.Parameters.AddWithValue("$kind", kind);
            _ = command.Parameters.AddWithValue("$since", SortableTime(since));
            using SqliteDataReader reader = command.ExecuteReader();
            List<AulaItem> items = [];
            while (reader.Read())
            {
                items.Add(new AulaItem(kind, reader.GetString(0), reader.GetString(1)));
            }

            return items;
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read changed {kind} items: {exception.Message}");
        }
    }

    /// <summary>The file ids of every downloaded attachment.</summary>
    public Result<HashSet<long>> AttachmentFileIds()
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT file_id FROM aula_attachments";
            using SqliteDataReader reader = command.ExecuteReader();
            HashSet<long> ids = [];
            while (reader.Read())
            {
                _ = ids.Add(reader.GetInt64(0)); // ids are unique
            }

            return ids;
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read the downloaded attachments: {exception.Message}");
        }
    }

    /// <summary>Records a downloaded attachment, replacing an earlier record of the same file.</summary>
    public Result<StoredAttachment> SaveAttachment(StoredAttachment attachment)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                INSERT OR REPLACE INTO aula_attachments (file_id, item_kind, item_id, message_id, name, path, downloaded_at)
                VALUES ($fileId, $itemKind, $itemId, $messageId, $name, $path, $now)
                """;
            _ = command.Parameters.AddWithValue("$fileId", attachment.FileId);
            _ = command.Parameters.AddWithValue("$itemKind", attachment.ItemKind);
            _ = command.Parameters.AddWithValue("$itemId", attachment.ItemId);
            _ = command.Parameters.AddWithValue("$messageId", (object?)attachment.MessageId ?? DBNull.Value);
            _ = command.Parameters.AddWithValue("$name", attachment.Name);
            _ = command.Parameters.AddWithValue("$path", attachment.Path);
            _ = command.Parameters.AddWithValue("$now", SortableTime(_timeProvider.GetUtcNow()));
            _ = command.ExecuteNonQuery(); // one row written
            return attachment;
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not record attachment {attachment.FileId}: {exception.Message}");
        }
    }

    /// <summary>The downloaded PDF attachments whose text has not been read yet, by file id.</summary>
    public Result<List<StoredAttachment>> AttachmentsWithoutText()
    {
        try
        {
            return AttachmentsWhere("attachment.text IS NULL AND lower(attachment.path) LIKE '%.pdf'");
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read the attachments without text: {exception.Message}");
        }
    }

    /// <summary>Saves an attachment's text; empty when it has none, so it is not read again.</summary>
    public Result<StoredAttachment> SaveAttachmentText(StoredAttachment attachment, string text)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "UPDATE aula_attachments SET text = $text WHERE file_id = $fileId";
            _ = command.Parameters.AddWithValue("$text", text);
            _ = command.Parameters.AddWithValue("$fileId", attachment.FileId);
            _ = command.ExecuteNonQuery(); // one row written
            return attachment with { Text = text };
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save the text of attachment {attachment.FileId}: {exception.Message}");
        }
    }

    /// <summary>
    /// The downloaded attachments found in one item (its kind and Aula id), by file id.
    /// </summary>
    public Result<List<StoredAttachment>> Attachments(string itemKind, string itemId)
    {
        try
        {
            return AttachmentsWhere("attachment.item_kind = $itemKind AND attachment.item_id = $itemId",
                ("$itemKind", itemKind), ("$itemId", itemId));
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read the attachments of {itemKind} {itemId}: {exception.Message}");
        }
    }

    /// <summary>One downloaded attachment.</summary>
    public Result<StoredAttachment> Attachment(long fileId)
    {
        try
        {
            return AttachmentsWhere("attachment.file_id = $fileId", ("$fileId", fileId)) switch
            {
                [StoredAttachment attachment] => attachment,
                [] or [_, _, ..] => new Error("store.attachment_not_found",
                    $"There is no downloaded attachment {fileId}."),
            };
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read attachment {fileId}: {exception.Message}");
        }
    }

    /// <summary>
    /// The children and the guardian who logged in, once each, by their profile id (the id threads and posts use), by
    /// name. Filled by processing, not by the sync alone.
    /// </summary>
    public Result<List<AppPerson>> People()
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                SELECT profile_id, name FROM aula_children
                UNION
                SELECT profile_id, name FROM aula_guardians
                ORDER BY name
                """;
            using SqliteDataReader reader = command.ExecuteReader();
            List<AppPerson> people = [];
            while (reader.Read())
            {
                people.Add(new AppPerson(reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture), reader.GetString(1)));
            }

            return people;
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read the children and guardians: {exception.Message}");
        }
    }

    /// <summary>Every stored item of the given kind.</summary>
    public Result<List<AulaItem>> Items(string kind)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT aula_id, json FROM aula_items WHERE kind = $kind ORDER BY aula_id";
            _ = command.Parameters.AddWithValue("$kind", kind);
            using SqliteDataReader reader = command.ExecuteReader();
            List<AulaItem> items = [];
            while (reader.Read())
            {
                items.Add(new AulaItem(kind, reader.GetString(0), reader.GetString(1)));
            }

            return items;
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read {kind} items: {exception.Message}");
        }
    }

    /// <summary>
    /// Inserts or updates the threads, their children and the messages in one transaction. Nothing is deleted, so
    /// messages stay after they drop off their thread's newest page.
    /// </summary>
    public Result<ProcessedCounts> SaveThreads(IReadOnlyList<MessageThread> threads,
        IReadOnlyList<(int ThreadId, ThreadMessage Message)> messages)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            foreach (MessageThread thread in threads)
            {
                Execute(transaction, """
                    INSERT INTO aula_threads (id, subject, sensitive) VALUES ($id, $subject, $sensitive)
                    ON CONFLICT (id) DO UPDATE SET subject = excluded.subject, sensitive = excluded.sensitive
                    """, ("$id", thread.Id), ("$subject", thread.Subject), ("$sensitive", thread.Sensitive));
                foreach (ThreadChild child in thread.RegardingChildren)
                {
                    Execute(transaction, """
                        INSERT INTO aula_thread_children (thread_id, child_profile_id, name) VALUES ($thread, $child, $name)
                        ON CONFLICT (thread_id, child_profile_id) DO UPDATE SET name = excluded.name
                        """, ("$thread", thread.Id), ("$child", child.ProfileId), ("$name", child.DisplayName));
                }
            }

            foreach ((int threadId, ThreadMessage message) in messages)
            {
                Execute(transaction, """
                    INSERT INTO aula_messages (thread_id, id, sent_at, sender, html) VALUES ($thread, $id, $sent, $sender, $html)
                    ON CONFLICT (thread_id, id) DO UPDATE SET
                        sent_at = excluded.sent_at, sender = excluded.sender, html = excluded.html
                    """, ("$thread", threadId), ("$id", message.Id),
                    // UTC round-trip text, like updated_at, so text comparison sorts by time.
                    ("$sent", message.SendDateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
                    ("$sender", message.Sender?.FullName), ("$html", message.Text?.Html));
            }

            transaction.Commit();
            return new ProcessedCounts(threads.Count, messages.Count);
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save processed threads: {exception.Message}");
        }
    }

    /// <summary>
    /// Inserts or updates one row per letter, for each child's letters in the given ISO week ("2026-W49"),
    /// in one transaction. Nothing is deleted. Returns the number of letters.
    /// </summary>
    public Result<int> SaveWeeklyLetters(IReadOnlyList<(string Week, WeeklyLetterChild Child)> children)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            int count = 0;
            foreach ((string week, WeeklyLetterChild child) in children)
            {
                foreach (WeeklyLetterInstitution institution in child.Institutions)
                {
                    foreach (WeeklyLetter letter in institution.Letters)
                    {
                        Execute(transaction, """
                            INSERT INTO aula_weekly_letters (week, child_uni_login, child_name, institution_code,
                                institution_name, group_id, group_name, html)
                            VALUES ($week, $uniLogin, $name, $institutionCode, $institutionName, $groupId, $groupName, $html)
                            ON CONFLICT (week, child_uni_login, institution_code, group_id) DO UPDATE SET
                                child_name = excluded.child_name, institution_name = excluded.institution_name,
                                group_name = excluded.group_name, html = excluded.html
                            """, ("$week", week), ("$uniLogin", child.UniLogin), ("$name", child.Name),
                            ("$institutionCode", institution.Code), ("$institutionName", institution.Name),
                            ("$groupId", letter.GroupId), ("$groupName", letter.GroupName), ("$html", letter.Html));
                        count++;
                    }
                }
            }

            transaction.Commit();
            return count;
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save processed weekly letters: {exception.Message}");
        }
    }

    /// <summary>
    /// Inserts or updates the posts and the children they are about (related profiles with role "child") in one
    /// transaction. Nothing is deleted. Returns the number of posts.
    /// </summary>
    public Result<int> SavePosts(IReadOnlyList<Post> posts)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            foreach (Post post in posts)
            {
                Execute(transaction, """
                    INSERT INTO aula_posts (id, title, posted_at, author, html) VALUES ($id, $title, $posted, $author, $html)
                    ON CONFLICT (id) DO UPDATE SET title = excluded.title, posted_at = excluded.posted_at,
                        author = excluded.author, html = excluded.html
                    """, ("$id", post.Id), ("$title", post.Title),
                    // UTC round-trip text, like updated_at, so text comparison sorts by time.
                    ("$posted", post.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
                    ("$author", post.OwnerProfile.FullName), ("$html", post.Content.Html));
                foreach (PostProfile child in post.RelatedProfiles.Where(profile => profile.Role == "child"))
                {
                    Execute(transaction, """
                        INSERT INTO aula_post_children (post_id, child_profile_id, name) VALUES ($post, $child, $name)
                        ON CONFLICT (post_id, child_profile_id) DO UPDATE SET name = excluded.name
                        """, ("$post", post.Id), ("$child", child.ProfileId), ("$name", child.FullName));
                }
            }

            transaction.Commit();
            return posts.Count;
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save processed posts: {exception.Message}");
        }
    }

    /// <summary>Inserts or updates the children in one transaction.</summary>
    public Result<int> SaveChildren(IReadOnlyList<ProfileContextChild> children)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            foreach (ProfileContextChild child in children)
            {
                Execute(transaction, """
                    INSERT INTO aula_children (institution_profile_id, profile_id, name) VALUES ($id, $profile, $name)
                    ON CONFLICT (institution_profile_id) DO UPDATE SET profile_id = excluded.profile_id, name = excluded.name
                    """, ("$id", child.Id), ("$profile", child.ProfileId), ("$name", child.Name));
            }

            transaction.Commit();
            return children.Count;
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save processed children: {exception.Message}");
        }
    }

    /// <summary>Inserts or updates the guardians in one transaction.</summary>
    public Result<int> SaveGuardians(IReadOnlyList<Guardian> guardians)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            foreach (Guardian guardian in guardians)
            {
                Execute(transaction, """
                    INSERT INTO aula_guardians (institution_profile_id, profile_id, name) VALUES ($id, $profile, $name)
                    ON CONFLICT (institution_profile_id) DO UPDATE SET profile_id = excluded.profile_id, name = excluded.name
                    """, ("$id", guardian.InstitutionProfileId), ("$profile", guardian.ProfileId), ("$name", guardian.Name));
            }

            transaction.Commit();
            return guardians.Count;
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save processed guardians: {exception.Message}");
        }
    }

    /// <summary>
    /// Inserts or updates the calendar events and their profiles in one transaction, and copies each event's
    /// <c>deleted_at</c> from its raw item, so an event Aula dropped keeps its row and is marked.
    /// </summary>
    public Result<int> SaveCalendarEvents(IReadOnlyList<CalendarEvent> events)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            foreach (CalendarEvent calendarEvent in events)
            {
                Execute(transaction, """
                    INSERT INTO aula_calendar_events (id, title, type, starts_at, ends_at, all_day, place)
                    VALUES ($id, $title, $type, $starts, $ends, $allDay, $place)
                    ON CONFLICT (id) DO UPDATE SET title = excluded.title, type = excluded.type,
                        starts_at = excluded.starts_at, ends_at = excluded.ends_at, all_day = excluded.all_day,
                        place = excluded.place
                    """, ("$id", calendarEvent.Id), ("$title", calendarEvent.Title), ("$type", calendarEvent.Type),
                    // UTC round-trip text, like updated_at, so text comparison sorts by time.
                    ("$starts", calendarEvent.StartDateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
                    ("$ends", calendarEvent.EndDateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
                    ("$allDay", calendarEvent.AllDay), ("$place", calendarEvent.PrimaryResourceText));
                foreach (int profileId in calendarEvent.BelongsToProfiles)
                {
                    Execute(transaction, """
                        INSERT INTO aula_calendar_event_profiles (event_id, profile_id) VALUES ($event, $profile)
                        ON CONFLICT (event_id, profile_id) DO NOTHING
                        """, ("$event", calendarEvent.Id), ("$profile", profileId));
                }
            }

            Execute(transaction, """
                UPDATE aula_calendar_events SET deleted_at = (SELECT deleted_at FROM aula_items
                    WHERE kind = $kind AND aula_id = CAST(aula_calendar_events.id AS TEXT))
                """, ("$kind", CalendarSync.Kind));
            transaction.Commit();
            return events.Count;
        }
        catch (SqliteException exception)
        {
            return new Error("store.write_failed", $"Could not save processed calendar events: {exception.Message}");
        }
    }

    /// <summary>
    /// What is stored. <see cref="AulaStatus.LastChanged"/> is the newest item change, not the last sync run: a sync
    /// that finds nothing new leaves it as it was.
    /// </summary>
    public Result<AulaStatus> Status()
    {
        try
        {
            object? lastChanged = Scalar(_connection, "SELECT max(updated_at) FROM aula_items");
            return new AulaStatus(
                lastChanged is string text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : null,
                Count("aula_threads"), Count("aula_weekly_letters"), Count("aula_posts"));
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read the store's status: {exception.Message}");
        }
    }

    /// <summary>
    /// Threads whose last message was sent at or after <paramref name="since"/>, newest first. Sensitive threads are
    /// included and flagged: it is the family's own data, so they decide what to do with it.
    /// </summary>
    public Result<List<ThreadSummary>> RecentThreads(DateTimeOffset since)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = $"""
                SELECT thread.id, thread.subject, {ChildrenOf("aula_thread_children", "thread_id", "thread.id")}, thread.sensitive,
                    message.id, message.sent_at, message.sender, message.html
                FROM aula_threads thread
                JOIN aula_messages message ON message.thread_id = thread.id AND message.id = (
                    SELECT id FROM aula_messages WHERE thread_id = thread.id ORDER BY sent_at DESC, id DESC LIMIT 1)
                WHERE message.sent_at >= $since
                ORDER BY message.sent_at DESC, thread.id
                """;
            _ = command.Parameters.AddWithValue("$since", SortableTime(since));
            using SqliteDataReader reader = command.ExecuteReader();
            List<ThreadSummary> threads = [];
            while (reader.Read())
            {
                threads.Add(new ThreadSummary(reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
                    reader.GetBoolean(3), ReadMessage(reader, 4)));
            }

            return threads;
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read recent threads: {exception.Message}");
        }
    }

    /// <summary>
    /// One thread and its messages, oldest first, flagged when it is sensitive.
    /// </summary>
    public Result<StoredThread> Thread(int id)
    {
        try
        {
            using SqliteCommand thread = _connection.CreateCommand();
            thread.CommandText = $"""
                SELECT subject, {ChildrenOf("aula_thread_children", "thread_id", "id")}, sensitive
                FROM aula_threads WHERE id = $id
                """;
            _ = thread.Parameters.AddWithValue("$id", id);
            (string Subject, string Children, bool Sensitive)? found = null;
            using (SqliteDataReader reader = thread.ExecuteReader())
            {
                if (reader.Read())
                {
                    found = (reader.GetString(0), reader.GetString(1), reader.GetBoolean(2));
                }
            }

            if (found is not (string subject, string children, bool sensitive))
            {
                return new Error("store.thread_not_found", $"There is no thread {id}.");
            }

            using SqliteCommand messages = _connection.CreateCommand();
            messages.CommandText =
                "SELECT id, sent_at, sender, html FROM aula_messages WHERE thread_id = $id ORDER BY sent_at, id";
            _ = messages.Parameters.AddWithValue("$id", id);
            using SqliteDataReader messageReader = messages.ExecuteReader();
            List<StoredMessage> list = [];
            while (messageReader.Read())
            {
                list.Add(ReadMessage(messageReader, 0));
            }

            return new StoredThread(id, subject, children, sensitive, list);
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read thread {id}: {exception.Message}");
        }
    }

    /// <summary>
    /// Weekly letters for the ISO weeks from <paramref name="fromWeek"/> to <paramref name="toWeek"/> ("2026-W49"),
    /// newest week first, one per group.
    /// </summary>
    public Result<List<StoredWeeklyLetter>> WeeklyLetters(string fromWeek, string toWeek)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            // Siblings' copies of a group's letter are one letter; min() picks one copy's names and HTML.
            command.CommandText = """
                SELECT week, min(institution_name), min(group_name),
                    (SELECT group_concat(child_name, ', ') FROM (
                        SELECT child_name FROM aula_weekly_letters copy
                        WHERE copy.week = letter.week AND copy.institution_code = letter.institution_code
                          AND copy.group_id = letter.group_id
                        ORDER BY child_name)),
                    min(html)
                FROM aula_weekly_letters letter
                WHERE week BETWEEN $from AND $to
                GROUP BY week, institution_code, group_id
                ORDER BY week DESC, min(institution_name), min(group_name)
                """;
            _ = command.Parameters.AddWithValue("$from", fromWeek);
            _ = command.Parameters.AddWithValue("$to", toWeek);
            using SqliteDataReader reader = command.ExecuteReader();
            List<StoredWeeklyLetter> letters = [];
            while (reader.Read())
            {
                letters.Add(new StoredWeeklyLetter(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4)));
            }

            return letters;
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read weekly letters: {exception.Message}");
        }
    }

    /// <summary>Posts posted at or after <paramref name="since"/>, newest first.</summary>
    public Result<List<StoredPost>> RecentPosts(DateTimeOffset since)
    {
        try
        {
            return Posts("post.posted_at >= $value ORDER BY post.posted_at DESC, post.id", SortableTime(since));
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read recent posts: {exception.Message}");
        }
    }

    /// <summary>One post.</summary>
    public Result<StoredPost> Post(int id)
    {
        try
        {
            return Posts("post.id = $value", id) switch
            {
                [StoredPost post] => post,
                [] or [_, _, ..] => new Error("store.post_not_found", $"There is no post {id}."),
            };
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read post {id}: {exception.Message}");
        }
    }

    /// <summary>
    /// Calendar events going on at some point on the days from <paramref name="from"/> until before
    /// <paramref name="until"/> in <paramref name="timeZone"/>, by start, including the ones Aula dropped. All-day
    /// events count by their date, since Aula sends them as midnight UTC. Lessons are left out unless
    /// <paramref name="includeLessons"/>.
    /// </summary>
    public Result<List<StoredEvent>> Events(DateOnly from, DateOnly until, TimeZoneInfo timeZone, bool includeLessons)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                SELECT event.id, event.title, event.type, event.starts_at, event.ends_at, event.all_day, event.place,
                    coalesce((SELECT group_concat(name, ', ') FROM (
                        SELECT child.name FROM aula_calendar_event_profiles profile
                        JOIN aula_children child ON child.institution_profile_id = profile.profile_id
                        WHERE profile.event_id = event.id ORDER BY child.name)), ''),
                    event.deleted_at
                FROM aula_calendar_events event
                WHERE event.ends_at >= CASE WHEN event.all_day THEN $fromDate ELSE $from END
                    AND event.starts_at < CASE WHEN event.all_day THEN $untilDate ELSE $until END
                    AND ($lessons OR event.type <> 'lesson')
                ORDER BY event.starts_at, event.id
                """;
            _ = command.Parameters.AddWithValue("$from", SortableTime(StartOfDay(from, timeZone)));
            _ = command.Parameters.AddWithValue("$until", SortableTime(StartOfDay(until, timeZone)));
            _ = command.Parameters.AddWithValue("$fromDate", SortableTime(new DateTimeOffset(from, TimeOnly.MinValue, TimeSpan.Zero)));
            _ = command.Parameters.AddWithValue("$untilDate", SortableTime(new DateTimeOffset(until, TimeOnly.MinValue, TimeSpan.Zero)));
            _ = command.Parameters.AddWithValue("$lessons", includeLessons);
            using SqliteDataReader reader = command.ExecuteReader();
            List<StoredEvent> events = [];
            while (reader.Read())
            {
                events.Add(new StoredEvent(reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
                    DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                    DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture), reader.GetBoolean(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetString(7),
                    reader.IsDBNull(8) ? null : DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture)));
            }

            return events;
        }
        catch (SqliteException exception)
        {
            return new Error("store.read_failed", $"Could not read calendar events: {exception.Message}");
        }
    }

    public void Dispose() => _connection.Dispose();

    // The condition is one of ours, never input; values go in as parameters.
    private List<StoredAttachment> AttachmentsWhere(string condition, params (string Name, object Value)[] parameters)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = $"""
            SELECT attachment.file_id, attachment.item_kind, attachment.item_id, attachment.message_id, attachment.name,
                attachment.path, attachment.text
            FROM aula_attachments attachment
            WHERE {condition}
            ORDER BY attachment.file_id
            """;
        foreach ((string name, object value) in parameters)
        {
            _ = command.Parameters.AddWithValue(name, value);
        }

        using SqliteDataReader reader = command.ExecuteReader();
        List<StoredAttachment> attachments = [];
        while (reader.Read())
        {
            attachments.Add(new StoredAttachment(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return attachments;
    }

    // The condition is one of ours, never input; its one parameter is $value.
    private List<StoredPost> Posts(string condition, object value)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = $"""
            SELECT post.id, post.title, post.posted_at, post.author,
                {ChildrenOf("aula_post_children", "post_id", "post.id")}, post.html
            FROM aula_posts post
            WHERE {condition}
            """;
        _ = command.Parameters.AddWithValue("$value", value);
        using SqliteDataReader reader = command.ExecuteReader();
        List<StoredPost> posts = [];
        while (reader.Read())
        {
            posts.Add(new StoredPost(reader.GetInt32(0), reader.GetString(1),
                DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture), reader.GetString(3),
                reader.GetString(4), reader.GetString(5)));
        }

        return posts;
    }

    // The children's names of a thread or post, sorted and joined; table and columns are ours, never input.
    private static string ChildrenOf(string table, string idColumn, string idExpression) => $"""
        coalesce((SELECT group_concat(name, ', ') FROM (
            SELECT name FROM {table} WHERE {idColumn} = {idExpression} ORDER BY name)), '')
        """;

    private static StoredMessage ReadMessage(SqliteDataReader reader, int first) => new(
        reader.GetString(first),
        DateTimeOffset.Parse(reader.GetString(first + 1), CultureInfo.InvariantCulture),
        reader.IsDBNull(first + 2) ? null : reader.GetString(first + 2),
        reader.IsDBNull(first + 3) ? null : reader.GetString(first + 3));

    // UTC round-trip text, the format sent_at and updated_at are stored in, so text comparison compares times.
    private static DateTimeOffset StartOfDay(DateOnly day, TimeZoneInfo timeZone)
    {
        DateTime midnight = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, timeZone.GetUtcOffset(midnight));
    }

    private static string SortableTime(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    // The table name is one of ours, never input.
    private int Count(string table) =>
        Convert.ToInt32(Scalar(_connection, $"SELECT count(*) FROM {table}"), CultureInfo.InvariantCulture);

    private void Execute(SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            _ = command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        _ = command.ExecuteNonQuery(); // one row inserted or updated
    }

    private UpsertOutcome UpsertOrThrow(AulaItem item, SqliteTransaction? transaction)
    {
        using SqliteCommand select = _connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = "SELECT json, updated_at, deleted_at IS NOT NULL FROM aula_items WHERE kind = $kind AND aula_id = $id";
        _ = select.Parameters.AddWithValue("$kind", item.Kind);
        _ = select.Parameters.AddWithValue("$id", item.AulaId);
        (string Json, string UpdatedAt, bool Deleted)? stored = null;
        using (SqliteDataReader reader = select.ExecuteReader())
        {
            if (reader.Read())
            {
                stored = (reader.GetString(0), reader.GetString(1), reader.GetBoolean(2));
            }
        }

        if (stored is (string unchangedJson, _, false) && unchangedJson == item.Json)
        {
            return UpsertOutcome.Unchanged;
        }

        // An item marked deleted that Aula returns again counts as updated, so later steps see it is back.
        bool onlySignaturesChanged = stored is (string storedJson, _, false) && WithoutSignatures(storedJson) == WithoutSignatures(item.Json);

        using SqliteCommand write = _connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = """
            INSERT INTO aula_items (kind, aula_id, json, updated_at) VALUES ($kind, $id, $json, $now)
            ON CONFLICT (kind, aula_id) DO UPDATE SET json = excluded.json, updated_at = excluded.updated_at, deleted_at = NULL
            """;
        _ = write.Parameters.AddWithValue("$kind", item.Kind);
        _ = write.Parameters.AddWithValue("$id", item.AulaId);
        _ = write.Parameters.AddWithValue("$json", item.Json);
        // Round-trip format in UTC, so text comparison of updated_at sorts by time.
        _ = write.Parameters.AddWithValue("$now", stored is (_, string updatedAt, _) && onlySignaturesChanged
            ? updatedAt
            : _timeProvider.GetUtcNow().ToString("O"));
        _ = write.ExecuteNonQuery(); // always one row: inserted or updated
        return (stored, onlySignaturesChanged) switch
        {
            (null, _) => UpsertOutcome.Inserted,
            (_, true) => UpsertOutcome.Unchanged,
            (_, false) => UpsertOutcome.Updated,
        };
    }

    private static string WithoutSignatures(string json) => SignedLinkParameter().Replace(json, "");

    // The parts of a signed link (on media-prod.aula.dk) that change on every fetch, after "?", "&" or an escaped "&".
    [GeneratedRegex(@"(?<=[?&]|\\u0026)(Expires|Signature|Key-Pair-Id)=[^&""\\]*")]
    private static partial Regex SignedLinkParameter();

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
