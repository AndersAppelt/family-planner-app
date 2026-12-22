using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Family.Core;
using Microsoft.Data.Sqlite;

namespace Family.Host;

/// <summary>What a block is. More types come with the workflows that leave them (docs/features/workflows-mvp.md).</summary>
public enum BlockType
{
    Alert,
    Item, // written by step 2's builds; the KampKlar workflow now leaves proposals
    Proposal,
    Receipt,
}

/// <summary>
/// A dismissed block stays dismissed, and a done one (a proposal a parent approved) stays done: later runs neither
/// reopen nor close them.
/// </summary>
public enum BlockState
{
    Open,
    Closed,
    Dismissed,
    Done,
}

/// <summary>
/// Something a parent can do with a block, such as Sign up: the tool to call on the family MCP server and its
/// arguments as a JSON object, so running it needs no AI.
/// </summary>
public sealed record BlockAction(string Label, string Tool, string Arguments);

/// <summary>
/// Something a workflow left for the family, known by its workflow and <paramref name="Key"/>, so the next run updates
/// it instead of adding a second one. <paramref name="At"/> is when it matters; null sorts last. A proposal has
/// <paramref name="Actions"/>; other blocks have none (null).
/// </summary>
public sealed record Block(string Workflow, string Key, BlockType Type, BlockState State, string Title, string Text, DateTimeOffset? At = null,
    IReadOnlyList<BlockAction>? Actions = null);

/// <summary>
/// The workflows' blocks in the family's SQLite file, the companion's Today list reads them. Aula owns the file's
/// <c>user_version</c>, so blocks keep their schema version in <c>block_schema</c>, as KampKlar does.
/// </summary>
public sealed class BlockStore : IDisposable
{
    /// <summary>How many days a receipt counts as open after the action ran; then it is only kept in the file.</summary>
    public const int ReceiptDays = 7;

    private const int SchemaVersion = 2;

    private readonly SqliteConnection _connection;
    private readonly TimeProvider _timeProvider;

    private BlockStore(SqliteConnection connection, TimeProvider timeProvider)
    {
        _connection = connection;
        _timeProvider = timeProvider;
    }

    /// <summary>Opens the database file, creating it and the blocks table if needed.</summary>
    public static Result<BlockStore> Open(string path, TimeProvider? timeProvider = null)
    {
        SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        try
        {
            connection.Open();
            _ = Execute(connection, null, "CREATE TABLE IF NOT EXISTS block_schema (version INTEGER NOT NULL)"); // returns nothing
            int version = Convert.ToInt32(Scalar(connection, "SELECT coalesce(max(version), 0) FROM block_schema"), CultureInfo.InvariantCulture);
            if (version > SchemaVersion)
            {
                connection.Dispose();
                return new Error("blocks.newer_schema", $"{path} has block schema version {version}; this build knows up to {SchemaVersion}. Update the app.");
            }

            _ = Scalar(connection, "PRAGMA journal_mode = WAL"); // returns the new mode, not needed
            if (version < 1)
            {
                // *_at columns are UTC, written with "O".
                _ = Execute(connection, null, """
                    CREATE TABLE blocks (
                        workflow TEXT NOT NULL,
                        key TEXT NOT NULL,
                        type TEXT NOT NULL,
                        state TEXT NOT NULL,
                        title TEXT NOT NULL,
                        text TEXT NOT NULL,
                        at TEXT,
                        updated_at TEXT NOT NULL,
                        PRIMARY KEY (workflow, key)
                    );
                    INSERT INTO block_schema (version) VALUES (1);
                    """); // returns nothing
            }

            if (version < 2)
            {
                // A JSON array of actions, null for a block without any.
                _ = Execute(connection, null, """
                    ALTER TABLE blocks ADD COLUMN actions TEXT;
                    INSERT INTO block_schema (version) VALUES (2);
                    """); // returns nothing
            }

            return new BlockStore(connection, timeProvider ?? TimeProvider.System);
        }
        catch (SqliteException exception)
        {
            connection.Dispose();
            return new Error("blocks.open_failed", $"Could not open {path}: {exception.Message}");
        }
    }

    /// <summary>Opens the database file, <see cref="Replace"/>s the workflow's open blocks and closes the file again.</summary>
    public static Result<int> Save(string path, string workflow, IReadOnlyList<Block> open, TimeProvider timeProvider) =>
        Open(path, timeProvider) switch
        {
            Error error => error,
            BlockStore store => ReplaceAndClose(store, workflow, open),
        };

    private static Result<int> ReplaceAndClose(BlockStore store, string workflow, IReadOnlyList<Block> open)
    {
        using (store)
        {
            return store.Replace(workflow, open);
        }
    }

    /// <summary>
    /// Makes <paramref name="open"/> the workflow's open blocks, in one transaction: each is added, or updated by its key
    /// and opened again, and the workflow's other open blocks are closed. A dismissed or done block is left as it is.
    /// Returns how many were closed.
    /// </summary>
    public Result<int> Replace(string workflow, IReadOnlyList<Block> open)
    {
        if (open.Any(block => block.Workflow != workflow))
        {
            throw new ArgumentException($"Every block must belong to {workflow}.", nameof(open));
        }

        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            string now = _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
            foreach (Block block in open)
            {
                _ = Upsert(transaction, block, now); // one row, none when dismissed or done
            }

            // The kept keys go in as one JSON array, so the statement doesn't grow with them.
            int closed = Execute(_connection, transaction, """
                UPDATE blocks SET state = 'closed', updated_at = $now
                WHERE workflow = $workflow AND state = 'open' AND key NOT IN (SELECT value FROM json_each($keys))
                """, ("$workflow", workflow), ("$now", now), ("$keys", new JsonArray([.. open.Select(block => JsonValue.Create(block.Key))]).ToJsonString()));
            transaction.Commit();
            return closed;
        }
        catch (SqliteException exception)
        {
            return new Error("blocks.write_failed", $"Could not save {workflow}'s blocks: {exception.Message}");
        }
    }

    /// <summary>Adds <paramref name="block"/> as open, or updates the one with its key, as <see cref="Replace"/> does, closing nothing.</summary>
    public Result<bool> Add(Block block)
    {
        try
        {
            return Upsert(null, block, _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture)) == 1;
        }
        catch (SqliteException exception)
        {
            return new Error("blocks.write_failed", $"Could not save {block.Workflow}'s block {block.Key}: {exception.Message}");
        }
    }

    /// <summary>
    /// Marks an open block done if it still offers <paramref name="action"/>, so two devices can't run it twice; false
    /// when it has changed since it was shown (closed, dismissed, done, or other actions).
    /// </summary>
    public Result<bool> Claim(string workflow, string key, BlockAction action)
    {
        try
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            using SqliteCommand command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT actions FROM blocks WHERE workflow = $workflow AND key = $key AND state = 'open'";
            _ = command.Parameters.AddWithValue("$workflow", workflow); // returns the parameter
            _ = command.Parameters.AddWithValue("$key", key); // returns the parameter
            if (command.ExecuteScalar() is not string actions || !ReadActions(actions).Contains(action))
            {
                return false;
            }

            _ = Execute(_connection, transaction, "UPDATE blocks SET state = 'done', updated_at = $now WHERE workflow = $workflow AND key = $key",
                ("$workflow", workflow), ("$key", key), ("$now", _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture))); // one row
            transaction.Commit();
            return true;
        }
        catch (Exception exception) when (exception is SqliteException or JsonException or InvalidOperationException)
        {
            return new Error("blocks.write_failed", $"Could not claim {workflow}'s block {key}: {exception.Message}");
        }
    }

    /// <summary>Opens a done block again, after its action failed; false when it isn't done.</summary>
    public Result<bool> Reopen(string workflow, string key)
    {
        try
        {
            return Execute(_connection, null, """
                UPDATE blocks SET state = 'open', updated_at = $now WHERE workflow = $workflow AND key = $key AND state = 'done'
                """, ("$workflow", workflow), ("$key", key), ("$now", _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture))) == 1;
        }
        catch (SqliteException exception)
        {
            return new Error("blocks.write_failed", $"Could not reopen {workflow}'s block {key}: {exception.Message}");
        }
    }

    /// <summary>Dismisses an open block for good; false when there is no open block with that key.</summary>
    public Result<bool> Dismiss(string workflow, string key)
    {
        try
        {
            return Execute(_connection, null, """
                UPDATE blocks SET state = 'dismissed', updated_at = $now WHERE workflow = $workflow AND key = $key AND state = 'open'
                """, ("$workflow", workflow), ("$key", key), ("$now", _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture))) == 1;
        }
        catch (SqliteException exception)
        {
            return new Error("blocks.write_failed", $"Could not dismiss {workflow}'s block {key}: {exception.Message}");
        }
    }

    /// <summary>The keys of <paramref name="workflow"/>'s blocks that were acted on (done), in no particular order.</summary>
    public Result<string[]> DoneKeys(string workflow)
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT key FROM blocks WHERE workflow = $workflow AND state = 'done'";
            _ = command.Parameters.AddWithValue("$workflow", workflow); // returns the parameter
            using SqliteDataReader reader = command.ExecuteReader();
            List<string> keys = [];
            while (reader.Read())
            {
                keys.Add(reader.GetString(0));
            }

            return keys.ToArray();
        }
        catch (SqliteException exception)
        {
            return new Error("blocks.read_failed", $"Could not read {workflow}'s done blocks: {exception.Message}");
        }
    }

    /// <summary>
    /// Every open block, soonest first; those without a time last, newest first. Receipts from the last
    /// <see cref="ReceiptDays"/> days are among the last, whatever their time: it says when the activity is, not when it was done.
    /// </summary>
    public Result<Block[]> OpenBlocks()
    {
        try
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                SELECT workflow, key, type, title, text, at, actions FROM blocks
                WHERE state = 'open' AND (type <> 'receipt' OR updated_at >= $receiptsFrom)
                ORDER BY iif(type = 'receipt', NULL, at) NULLS LAST, updated_at DESC
                """;
            _ = command.Parameters.AddWithValue("$receiptsFrom",
                _timeProvider.GetUtcNow().AddDays(-ReceiptDays).ToString("O", CultureInfo.InvariantCulture)); // returns the parameter
            using SqliteDataReader reader = command.ExecuteReader();
            List<Block> blocks = [];
            while (reader.Read())
            {
                blocks.Add(new Block(reader.GetString(0), reader.GetString(1), Enum.Parse<BlockType>(reader.GetString(2), ignoreCase: true),
                    BlockState.Open, reader.GetString(3), reader.GetString(4),
                    reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    reader.IsDBNull(6) ? null : ReadActions(reader.GetString(6))));
            }

            return blocks.ToArray();
        }
        catch (Exception exception) when (exception is SqliteException or JsonException or InvalidOperationException)
        {
            return new Error("blocks.read_failed", $"Could not read the blocks: {exception.Message}");
        }
    }

    public void Dispose() => _connection.Dispose();

    private static string Name(BlockType type) => type.ToString().ToLowerInvariant();

    // Adds the block as open or updates the one with its key, unless that one is dismissed or done; returns the rows written.
    private int Upsert(SqliteTransaction? transaction, Block block, string now) =>
        Execute(_connection, transaction, """
            INSERT INTO blocks (workflow, key, type, state, title, text, at, actions, updated_at)
            VALUES ($workflow, $key, $type, 'open', $title, $text, $at, $actions, $now)
            ON CONFLICT (workflow, key) DO UPDATE SET type = excluded.type, state = 'open', title = excluded.title,
                text = excluded.text, at = excluded.at, actions = excluded.actions, updated_at = excluded.updated_at
            WHERE blocks.state NOT IN ('dismissed', 'done')
            """, ("$workflow", block.Workflow), ("$key", block.Key), ("$type", Name(block.Type)), ("$title", block.Title),
            ("$text", block.Text), ("$at", block.At?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            ("$actions", ActionsJson(block.Actions)), ("$now", now));

    private static string? ActionsJson(IReadOnlyList<BlockAction>? actions) =>
        actions is null ? null : new JsonArray([.. actions.Select(action => new JsonObject
        {
            ["label"] = action.Label,
            ["tool"] = action.Tool,
            ["arguments"] = action.Arguments,
        })]).ToJsonString();

    // Throws JsonException or InvalidOperationException on a malformed column; OpenBlocks turns them into an Error.
    private static BlockAction[] ReadActions(string json) =>
        [.. JsonNode.Parse(json)!.AsArray().Select(action => new BlockAction(action!["label"]!.GetValue<string>(),
            action["tool"]!.GetValue<string>(), action["arguments"]!.GetValue<string>()))];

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
}
