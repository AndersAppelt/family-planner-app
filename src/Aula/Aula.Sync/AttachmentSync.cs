using System.Globalization;
using System.Text.Json;
using Aula.Client;
using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Downloads the documents attached to the messages and posts that changed in this run into the attachments folder,
/// and records them in the store. Runs after <see cref="MessageSync"/> and <see cref="PostSync"/>, because Aula's
/// download links are signed and expire soon after they were fetched. A thread stored by an earlier run whose
/// documents are still missing has expired links, so its newest page of messages is fetched again for fresh ones.
/// Photos, videos and image files are skipped. A download that fails doesn't stop the others; the run then reports
/// how many failed.
/// </summary>
public sealed class AttachmentSync(AulaClient client, AulaStore store, string attachmentsFolder, DateTimeOffset runStarted)
{
    public const string Kind = "attachments";

    private static readonly HashSet<string> ImageExtensions =
        [".jpg", ".jpeg", ".png", ".gif", ".heic", ".heif", ".webp", ".bmp", ".tif", ".tiff"];

    /// <summary>A document to download and where it was found.</summary>
    private sealed record Wanted(AttachmentFile File, string ItemKind, string ItemId, string? MessageId);

    /// <summary>
    /// Inserted counts the files downloaded now and Unchanged the ones downloaded in an earlier run.
    /// </summary>
    // shortcut: an old post with a missing document is not fetched again (Aula has no single-post call we use);
    // PostSync refreshes posts in its window, so add one if documents on older posts go missing.
    public async Task<Result<SyncCounts>> SyncAsync()
    {
        // Changed items first, while their links are freshest.
        Result<SyncCounts> changed = await DownloadChangedAsync();
        Result<SyncCounts> refetched = await RefetchStaleThreadsAsync();
        return (changed, refetched) switch
        {
            (Error error, _) => error,
            (_, Error error) => error,
            (SyncCounts first, SyncCounts second) => new SyncCounts(first.Inserted + second.Inserted,
                first.Updated + second.Updated, first.Unchanged + second.Unchanged),
        };
    }

    private async Task<Result<SyncCounts>> DownloadChangedAsync() =>
        (ChangedDocuments(MessageSync.Kind), ChangedDocuments(PostSync.Kind), store.AttachmentFileIds()) switch
        {
            (Error error, _, _) => error,
            (_, Error error, _) => error,
            (_, _, Error error) => error,
            (List<Wanted> messages, List<Wanted> posts, HashSet<long> downloaded) =>
                await DownloadAsync([.. messages, .. posts], downloaded),
        };

    // Threads stored by an earlier run with documents still missing: their stored links have expired.
    private async Task<Result<SyncCounts>> RefetchStaleThreadsAsync() =>
        (StoredDocuments(MessageSync.Kind), store.ItemsChangedSince(MessageSync.Kind, runStarted), store.AttachmentFileIds()) switch
        {
            (Error error, _, _) => error,
            (_, Error error, _) => error,
            (_, _, Error error) => error,
            (List<Wanted> stored, List<AulaItem> changed, HashSet<long> downloaded) =>
                await RefetchAsync(
                    [.. stored.Where(document => !downloaded.Contains(document.File.Id)).Select(document => document.ItemId)
                        .Distinct().Except(changed.Select(item => item.AulaId))],
                    0, []) switch
                {
                    Error error => error,
                    List<Wanted> wanted => await DownloadAsync(wanted, downloaded),
                },
        };

    // One thread at a time, recursively: a Result switch inside a loop confuses the compiler's exhaustiveness check.
    private async Task<Result<List<Wanted>>> RefetchAsync(List<string> threadIds, int index, List<Wanted> found) =>
        index == threadIds.Count
            ? found
            : await RefetchThreadAsync(threadIds[index]) switch
            {
                Error error => error,
                List<Wanted> documents => await RefetchAsync(threadIds, index + 1, [.. found, .. documents]),
            };

    // Stores the fresh page, so the stored links are fresh too, and gives its documents.
    private async Task<Result<List<Wanted>>> RefetchThreadAsync(string threadId) =>
        await client.GetMessagesForThreadJsonAsync(int.Parse(threadId, CultureInfo.InvariantCulture)) switch
        {
            Error error => error,
            JsonElement data => Refreshed(new AulaItem(MessageSync.Kind, threadId, data.GetRawText())),
        };

    // Read with the model first, so only a page the app can use is stored, as MessageSync does.
    private Result<List<Wanted>> Refreshed(AulaItem item) =>
        DocumentsIn(item) switch
        {
            Error error => error,
            List<Wanted> documents => store.Upsert(item) switch
            {
                Error error => error,
                UpsertOutcome => documents,
            },
        };

    private async Task<Result<SyncCounts>> DownloadAsync(List<Wanted> wanted, HashSet<long> downloaded)
    {
        List<Wanted> missing = [.. wanted.Where(document => !downloaded.Contains(document.File.Id))];
        List<Error> failures = [];
        foreach (Wanted document in missing)
        {
            if (await DownloadOneAsync(document) is Error failure)
            {
                failures.Add(failure);
            }
        }

        return failures switch
        {
            [] => new SyncCounts(missing.Count, 0, wanted.Count - missing.Count),
            [Error first, ..] => new Error(first.Code,
                $"{failures.Count} of {missing.Count} attachments could not be downloaded; the first: {first.Message}"),
        };
    }

    // Returns the error, or null when the file was downloaded and recorded.
    private async Task<Error?> DownloadOneAsync(Wanted document) =>
        await client.DownloadAsync(document.File.Url) switch
        {
            Error error => error,
            byte[] bytes => Save(document, bytes),
        };

    private Error? Save(Wanted document, byte[] bytes)
    {
        string relativePath = Path.Combine(document.File.Id.ToString(CultureInfo.InvariantCulture),
            SafeFileName(document.File.Name));
        string path = Path.Combine(attachmentsFolder, relativePath);
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!); // returns the folder
            // Written next to the file and moved into place, so a half-written file never has the real name.
            string partial = path + ".partial";
            File.WriteAllBytes(partial, bytes);
            File.Move(partial, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Error("store.write_failed", $"Could not save attachment {document.File.Id}: {exception.Message}");
        }

        return store.SaveAttachment(new StoredAttachment(document.File.Id, document.ItemKind, document.ItemId,
            document.MessageId, document.File.Name, relativePath)) switch
        {
            Error error => error,
            StoredAttachment => null,
        };
    }

    // The documents in the items of one kind that changed in this run.
    private Result<List<Wanted>> ChangedDocuments(string kind) =>
        store.ItemsChangedSince(kind, runStarted) switch
        {
            Error error => error,
            List<AulaItem> items => DocumentsIn(items, 0, []),
        };

    // The documents in every stored item of one kind.
    private Result<List<Wanted>> StoredDocuments(string kind) =>
        store.Items(kind) switch
        {
            Error error => error,
            List<AulaItem> items => DocumentsIn(items, 0, []),
        };

    // One item at a time, recursively: a Result switch inside a loop confuses the compiler's exhaustiveness check.
    private Result<List<Wanted>> DocumentsIn(List<AulaItem> items, int index, List<Wanted> found) =>
        index == items.Count
            ? found
            : DocumentsIn(items[index]) switch
            {
                Error error => error,
                List<Wanted> documents => DocumentsIn(items, index + 1, [.. found, .. documents]),
            };

    private Result<List<Wanted>> DocumentsIn(AulaItem item)
    {
        JsonElement data;
        try
        {
            data = JsonElement.Parse(item.Json);
        }
        catch (JsonException exception)
        {
            return new Error("aula.unexpected_response", $"Stored {item.Kind} {item.AulaId} is not JSON: {exception.Message}");
        }

        return item.Kind == PostSync.Kind
            ? client.Deserialize<Post>(data, item.Kind) switch
            {
                Error error => error,
                Post post => WantedIn(post.Attachments, item, messageId: null),
            }
            : client.Deserialize<MessagesPage>(data, item.Kind) switch
            {
                Error error => error,
                MessagesPage page => page.Messages.SelectMany(message => WantedIn(message.Attachments ?? [], item, message.Id)).ToList(),
            };
    }

    private static List<Wanted> WantedIn(List<Attachment> attachments, AulaItem item, string? messageId) =>
    [
        .. attachments
            .Select(attachment => attachment.File)
            .OfType<AttachmentFile>()
            .Where(file => !IsImage(file.Name))
            .Select(file => new Wanted(file, item.Kind, item.AulaId, messageId)),
    ];

    private static bool IsImage(string fileName) => ImageExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    // Aula's file name, without folders or characters a file system refuses, so it can't point outside its folder.
    private static string SafeFileName(string name)
    {
        char[] refused = [.. Path.GetInvalidFileNameChars(), '/', '\\', ':'];
        string cleaned = string.Concat(name.Split(refused)).Trim().TrimStart('.');
        return cleaned.Length == 0 ? "attachment" : cleaned;
    }
}
