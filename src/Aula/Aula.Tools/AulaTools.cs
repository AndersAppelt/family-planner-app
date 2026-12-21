using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Aula.Sync;
using Family.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aula.Tools;

/// <summary>
/// Aula's tools for the family MCP server. They only read the family's SQLite file, which the runner's sync and
/// process commands fill; nothing here contacts Aula.
/// </summary>
[McpServerToolType]
public sealed partial class AulaTools(string databasePath, TimeProvider? timeProvider = null)
{
    private static readonly TimeZoneInfo DanishTime = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
    private const int PreviewLength = 200;

    // Bigger PDFs are left for the AI to open from their path; 10 MB is already about 13 MB of base64 in the answer.
    private const long MaxEmbeddedBytes = 10 * 1024 * 1024;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    [McpServerTool(Name = "aula_status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("How much Aula data the family assistant has and when it last changed. Call it to tell whether the " +
        "Aula data may be out of date.")]
    public CallToolResult Status() =>
        WithStore(store => store.Status() switch
        {
            Error error => error,
            AulaStatus status => Describe(status),
        });

    [McpServerTool(Name = "aula_list_threads", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The family's Aula message threads with a message in the last weeks, newest first: id, subject, " +
        "the children it is about, and the start of the last message. Threads Aula marks sensitive are included and " +
        "say so. Use aula_read_thread with an id to read a whole thread.")]
    public CallToolResult ListThreads(
        [Description("How many weeks back to look, from 1 to 52. Default 4.")] int weeks = 4)
    {
        if (InvalidWeeks(weeks) is Error invalid)
        {
            return Failed(invalid);
        }

        DateTimeOffset since = _timeProvider.GetUtcNow().AddDays(-7 * weeks);
        return WithStore(store => store.RecentThreads(since) switch
        {
            Error error => error,
            List<ThreadSummary> threads => DescribeThreads(threads, weeks),
        });
    }

    [McpServerTool(Name = "aula_read_thread", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("All messages of one Aula thread, oldest first, with sender, time, text and attached documents. " +
        "Says so when Aula marks the thread sensitive. Use aula_get_attachment with a document's id to read it.")]
    public CallToolResult ReadThread([Description("The thread's id, from aula_list_threads.")] int threadId) =>
        WithStore(store => store.Thread(threadId) switch
        {
            Error error => error,
            StoredThread thread => store.Attachments(MessageSync.Kind, Id(thread.Id)) switch
            {
                Error error => error,
                List<StoredAttachment> attachments => DescribeThread(thread, attachments),
            },
        });

    [McpServerTool(Name = "aula_get_attachment", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One document attached to an Aula message or post: its name and where it is saved on this " +
        "computer, and for a PDF its text, or the file itself (up to 10 MB) when the text could not be read. Dates, times and details are often only in these " +
        "documents. Get the id from aula_read_thread or aula_read_post.")]
    public CallToolResult GetAttachment([Description("The attachment's id, from aula_read_thread or aula_read_post.")] long attachmentId) =>
        WithStoreResult(store => store.Attachment(attachmentId) switch
        {
            Error error => error,
            StoredAttachment attachment => AttachmentResult(attachment),
        });

    [McpServerTool(Name = "aula_list_weekly_letters", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The weekly letters (ugebreve) from the children's classes and groups, from the last weeks and any " +
        "coming week, newest week first: ISO week, school, group and children. Use aula_read_weekly_letters with a " +
        "week to read them; they often hold homework and the week's plan.")]
    public CallToolResult ListWeeklyLetters(
        [Description("How many weeks back to look, this week included, from 1 to 52. Default 4.")] int weeks = 4)
    {
        if (InvalidWeeks(weeks) is Error invalid)
        {
            return Failed(invalid);
        }

        string fromWeek = IsoWeek(_timeProvider.GetUtcNow().AddDays(-7 * (weeks - 1)));
        return WithStore(store => store.WeeklyLetters(fromWeek, "9999-W99") switch
        {
            Error error => error,
            List<StoredWeeklyLetter> letters => letters.Count == 0
                ? $"No weekly letters from {fromWeek} on."
                : $"Weekly letters from {fromWeek} on, newest week first:\n" + string.Join('\n', letters.Select(letter =>
                    $"- {letter.Week}: {letter.Institution}, {letter.Group}{About(letter.Children)}")),
        });
    }

    [McpServerTool(Name = "aula_read_weekly_letters", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The full text of every weekly letter for one ISO week, one per class or group.")]
    public CallToolResult ReadWeeklyLetters(
        [Description("The ISO week, such as \"2026-W49\", from aula_list_weekly_letters.")] string week)
    {
        if (!IsoWeekPattern().IsMatch(week))
        {
            return Failed(new Error("aula.invalid_week", $"week must look like \"2026-W49\", not \"{week}\"."));
        }

        return WithStore(store => store.WeeklyLetters(week, week) switch
        {
            Error error => error,
            List<StoredWeeklyLetter> letters => letters.Count == 0
                ? $"No weekly letters for {week}."
                : string.Join("\n\n", letters.Select(letter =>
                    $"{letter.Week}: {letter.Institution}, {letter.Group}{About(letter.Children)}\n{Text(letter.Html)}")),
        });
    }

    [McpServerTool(Name = "aula_list_posts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Posts (opslag) on Aula from the last weeks, newest first: id, title, author, the children it is " +
        "about and the start of its text. Use aula_read_post with an id to read a whole post.")]
    public CallToolResult ListPosts(
        [Description("How many weeks back to look, from 1 to 52. Default 4.")] int weeks = 4)
    {
        if (InvalidWeeks(weeks) is Error invalid)
        {
            return Failed(invalid);
        }

        DateTimeOffset since = _timeProvider.GetUtcNow().AddDays(-7 * weeks);
        return WithStore(store => store.RecentPosts(since) switch
        {
            Error error => error,
            List<StoredPost> posts => posts.Count == 0
                ? $"No posts in the last {weeks} weeks."
                : $"Posts in the last {weeks} weeks, newest first (times are Danish):\n" + string.Join('\n',
                    posts.Select(post => $"- [{post.Id}] {post.Title}{About(post.Children)}. Posted " +
                        $"{Danish(post.PostedAt)} by {post.Author}: {Preview(Text(post.Html))}")),
        });
    }

    [McpServerTool(Name = "aula_read_post", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One Aula post in full: title, author, time, text and attached documents. Use aula_get_attachment " +
        "with a document's id to read it.")]
    public CallToolResult ReadPost([Description("The post's id, from aula_list_posts.")] int postId) =>
        WithStore(store => store.Post(postId) switch
        {
            Error error => error,
            StoredPost post => store.Attachments(PostSync.Kind, Id(post.Id)) switch
            {
                Error error => error,
                List<StoredAttachment> attachments => $"[{post.Id}] {post.Title}{About(post.Children)}\n" +
                    $"Posted {Danish(post.PostedAt)} (Danish time) by {post.Author}\n\n{Text(post.Html)}" +
                    Documents(attachments),
            },
        });

    [McpServerTool(Name = "aula_list_events", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The children's Aula calendar from today: school-home meetings, holidays, trips and other events, " +
        "with time, place and the children each is for. Events Aula no longer shows are kept and marked, as they are " +
        "often cancelled. Lessons are left out unless asked for. Aula's calendar is synced 30 days ahead.")]
    public CallToolResult ListEvents(
        [Description("How many days to show, today included, from 1 to 30. Default 7.")] int days = 7,
        [Description("Also list ordinary lessons. Default false.")] bool includeLessons = false)
    {
        if (days is < 1 or > 30)
        {
            return Failed(new Error("aula.invalid_days", $"days must be from 1 to 30, not {days}."));
        }

        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_timeProvider.GetUtcNow(), DanishTime).DateTime);
        string lessons = includeLessons ? "" : ", lessons left out";
        return WithStore(store => store.Events(today, today.AddDays(days), DanishTime, includeLessons) switch
        {
            Error error => error,
            List<StoredEvent> events => events.Count == 0
                ? $"No Aula calendar events in the next {days} days{lessons}."
                : $"Aula calendar events in the next {days} days, today included, by start (times are Danish{lessons}):\n" +
                    string.Join('\n', events.Select(DescribeEvent)),
        });
    }

    private static string DescribeEvent(StoredEvent calendarEvent) =>
        $"- {When(calendarEvent)}: {calendarEvent.Title} ({calendarEvent.Type}){About(calendarEvent.Children)}" +
        (calendarEvent.Place is null ? "" : $" at {calendarEvent.Place}") +
        (calendarEvent.DeletedAt is DateTimeOffset deletedAt
            ? $". Removed from Aula {Danish(deletedAt)}, probably cancelled"
            : "");

    // All-day events are dates at midnight UTC, so they are shown as dates without converting them.
    private static string When(StoredEvent calendarEvent)
    {
        if (calendarEvent.AllDay)
        {
            string first = calendarEvent.StartsAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string last = calendarEvent.EndsAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return first == last ? $"{first} all day" : $"{first} to {last} all day";
        }

        string start = Danish(calendarEvent.StartsAt);
        string end = Danish(calendarEvent.EndsAt);
        return end[..10] == start[..10] ? $"{start}–{end[11..]}" : $"{start} to {end}";
    }

    private static Error? InvalidWeeks(int weeks) => weeks is < 1 or > 52
        ? new Error("aula.invalid_weeks", $"weeks must be from 1 to 52, not {weeks}.")
        : null;

    // The ISO week of a time in Denmark, in the form the weekly letters are stored in ("2026-W49").
    private static string IsoWeek(DateTimeOffset time)
    {
        DateTime danish = TimeZoneInfo.ConvertTime(time, DanishTime).DateTime;
        return $"{ISOWeek.GetYear(danish)}-W{ISOWeek.GetWeekOfYear(danish):00}";
    }

    [GeneratedRegex(@"^\d{4}-W\d{2}$")]
    private static partial Regex IsoWeekPattern();

    private static string DescribeThreads(List<ThreadSummary> threads, int weeks)
    {
        if (threads.Count == 0)
        {
            return $"No threads with a message in the last {weeks} weeks.";
        }

        IEnumerable<string> lines = threads.Select(thread =>
            $"- [{thread.Id}] {thread.Subject}{Sensitive(thread.Sensitive)}{About(thread.Children)}. Last message {Danish(thread.LastMessage.SentAt)}" +
            $"{From(thread.LastMessage.Sender)}: {Preview(Text(thread.LastMessage.Html))}");
        return $"Threads with a message in the last {weeks} weeks, newest first (times are Danish):\n" +
            string.Join('\n', lines);
    }

    private static string DescribeThread(StoredThread thread, List<StoredAttachment> attachments)
    {
        IEnumerable<string> messages = thread.Messages.Select(message =>
            $"{Danish(message.SentAt)}{From(message.Sender)}:\n{Text(message.Html)}" +
            Documents([.. attachments.Where(attachment => attachment.MessageId == message.Id)]));
        return $"[{thread.Id}] {thread.Subject}{Sensitive(thread.Sensitive)}{About(thread.Children)} (times are Danish)\n\n" +
            string.Join("\n\n", messages);
    }

    private static string Sensitive(bool sensitive) => sensitive ? " (sensitive)" : "";

    private static string Documents(List<StoredAttachment> attachments) => attachments.Count == 0
        ? ""
        : "\nAttached documents: " + string.Join(", ", attachments.Select(attachment => $"{attachment.Name} (id {attachment.FileId})"));

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    private CallToolResult AttachmentResult(StoredAttachment attachment)
    {
        string path = Path.Combine(Path.GetDirectoryName(databasePath)!, "attachments", attachment.Path);
        string from = attachment.ItemKind == PostSync.Kind
            ? $"post {attachment.ItemId}"
            : $"a message in thread {attachment.ItemId}";
        string text = $"{attachment.Name} (id {attachment.FileId}), attached to {from}. Saved at {path}";
        // Text read at sync, so models that can't read PDFs get the content too.
        if (!string.IsNullOrEmpty(attachment.Text))
        {
            return new CallToolResult { Content = [new TextContentBlock { Text = $"{text}. Its text follows.\n\n{attachment.Text}" }] };
        }

        try
        {
            FileInfo file = new(path);
            if (!file.Exists)
            {
                return Failed(new Error("aula.attachment_file_missing",
                    $"{text}, but the file is not there. The next sync downloads it again only if its message or post changes."));
            }

            if (!string.Equals(file.Extension, ".pdf", StringComparison.OrdinalIgnoreCase) || file.Length > MaxEmbeddedBytes)
            {
                return new CallToolResult
                {
                    Content = [new TextContentBlock { Text = $"{text}. The file is not included: only PDFs of up to 10 MB are; open it from that path." }],
                };
            }

            return new CallToolResult
            {
                Content =
                [
                    new TextContentBlock { Text = $"{text}. The PDF follows." },
                    new EmbeddedResourceBlock
                    {
                        Resource = BlobResourceContents.FromBytes(File.ReadAllBytes(path), new Uri(path).AbsoluteUri, "application/pdf"),
                    },
                ],
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failed(new Error("aula.attachment_unreadable", $"{text}, but it could not be read: {exception.Message}"));
        }
    }

    private static string About(string children) => children.Length == 0 ? "" : $" (about {children})";

    private static string From(string? sender) => sender is null ? "" : $" from {sender}";

    private static string Text(string? html) => html is null ? "(no text)" : HtmlText.ToText(html);

    // One line, so the list stays short; the AI reads the whole thread with aula_read_thread.
    private static string Preview(string text)
    {
        string line = string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= PreviewLength ? line : string.Concat(line.AsSpan(0, PreviewLength), "…");
    }

    private static string Danish(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, DanishTime).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Describe(AulaStatus status)
    {
        string changed = status.LastChanged is DateTimeOffset lastChanged
            ? Danish(lastChanged) + " (Danish time)"
            : "never: nothing has been synced yet";
        return $"""
            Aula data last changed: {changed}. This is the newest change found by a sync, not when the last sync ran.
            Threads: {status.Threads}, weekly letters: {status.WeeklyLetters}, posts: {status.Posts}.
            """;
    }

    private CallToolResult WithStore(Func<AulaStore, Result<string>> read) =>
        WithStoreResult(store => read(store) switch
        {
            Error error => error,
            string text => new CallToolResult { Content = [new TextContentBlock { Text = text }] },
        });

    // Opens the store for one call, so each answer sees what the latest sync wrote.
    private CallToolResult WithStoreResult(Func<AulaStore, Result<CallToolResult>> read)
    {
        if (!File.Exists(databasePath))
        {
            return Failed(new Error("aula.no_data",
                $"There is no Aula data at {databasePath}. Run the runner's login, sync and process commands first."));
        }

        return AulaStore.Open(databasePath) switch
        {
            Error error => Failed(error),
            AulaStore store => ReadAndDispose(store, read),
        };
    }

    private static CallToolResult ReadAndDispose(AulaStore store, Func<AulaStore, Result<CallToolResult>> read)
    {
        using AulaStore owned = store;
        return read(owned) switch
        {
            Error error => Failed(error),
            CallToolResult result => result,
        };
    }

    private static CallToolResult Failed(Error error) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = $"{error.Code}: {error.Message}" }] };
}
