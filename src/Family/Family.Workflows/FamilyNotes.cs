using System.ComponentModel;
using System.Globalization;
using Family.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Family.Workflows;

/// <summary>
/// Notes the family asked the assistant to remember, such as a correction to how it read Aula. They are kept in
/// notes.md in the data folder, one "- " bullet per note, so the family can also edit them by hand. Other lines in the
/// file are kept as they are. See docs/features/family-notes.md.
/// </summary>
[McpServerToolType]
public sealed class FamilyNotes(string notesPath, TimeProvider? timeProvider = null)
{
    public const string FileName = "notes.md";

    /// <summary>The MCP server's instructions, so questions asked outside a workflow use the notes too.</summary>
    public const string Instructions =
        "Before you interpret the family's data from these tools, call family_list_notes and follow the notes that " +
        "apply: the family wrote them to correct earlier misreadings, and they win over your own reading. When the " +
        "family asks you to remember something about their data, save it with family_remember.";
    private const string Bullet = "- ";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    [McpServerTool(Name = "family_remember", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Saves a note the family wants the assistant to remember in every later chat, such as a correction " +
        "to how it read Aula, KampKlar or a calendar. Call it only when the family asks to remember something. " +
        "Write the note so it makes sense on its own later, without this chat.")]
    public CallToolResult Remember([Description("The note, in one or two sentences.")] string note)
    {
        string text = note.ReplaceLineEndings(" ").Trim();
        if (text.Length == 0)
        {
            return Answer(new Error("family.empty_note", "The note is empty. Say what to remember."));
        }

        string line = $"{Bullet}{Today()}: {text}";
        return Answer(ReadLines() switch
        {
            Error error => error,
            List<string> lines => WriteLines(
                lines.Count == 0 ? ["# Family notes", "", line] : [.. lines, line],
                $"Remembered note {lines.Count(IsNote) + 1}: {text}"),
        });
    }

    [McpServerTool(Name = "family_list_notes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The notes the family asked the assistant to remember, numbered, with the date each was added. " +
        "Follow them when reading Aula, KampKlar or the calendars: they win over your own reading of the sources.")]
    public CallToolResult ListNotes() => Answer(ReadLines() switch
    {
        Error error => error,
        List<string> lines => Notes(lines) switch
        {
            [] => "The family has no notes yet.",
            string[] notes => "The family's notes. Follow them; they win over your own reading of the sources:\n" +
                string.Join('\n', notes.Select((note, index) => $"{index + 1}. {note}")),
        },
    });

    [McpServerTool(Name = "family_forget", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Removes one of the family's notes. Call it only when the family asks to forget a note.")]
    public CallToolResult Forget([Description("The note's number, from family_list_notes.")] int number) =>
        Answer(ReadLines() switch
        {
            Error error => error,
            List<string> lines => Remove(lines, number),
        });

    private Result<string> Remove(List<string> lines, int number)
    {
        int[] noteLines = [.. lines.Select((line, index) => (line, index)).Where(pair => IsNote(pair.line)).Select(pair => pair.index)];
        if (number < 1 || number > noteLines.Length)
        {
            return new Error("family.unknown_note",
                $"There is no note {number}; the family has {noteLines.Length}. Get the numbers from family_list_notes.");
        }

        string forgotten = lines[noteLines[number - 1]][Bullet.Length..];
        lines.RemoveAt(noteLines[number - 1]);
        return WriteLines(lines, $"Forgot note {number}: {forgotten}");
    }

    private static string[] Notes(List<string> lines) => [.. lines.Where(IsNote).Select(line => line[Bullet.Length..])];

    private static bool IsNote(string line) => line.StartsWith(Bullet, StringComparison.Ordinal);

    private Result<List<string>> ReadLines()
    {
        try
        {
            return File.Exists(notesPath) ? [.. File.ReadAllLines(notesPath)] : new List<string>();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("family.notes_unreadable", $"Could not read {notesPath}: {exception.Message}");
        }
    }

    private Result<string> WriteLines(List<string> lines, string answer)
    {
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(notesPath))!); // returns the folder
            File.WriteAllLines(notesPath, lines);
            return answer;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("family.notes_unwritable", $"Could not write {notesPath}: {exception.Message}");
        }
    }

    private string Today() =>
        DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static CallToolResult Answer(Result<string> result) => result switch
    {
        Error error => new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = $"{error.Code}: {error.Message}" }] },
        string text => new CallToolResult { Content = [new TextContentBlock { Text = text }] },
    };
}
