using Family.Core;

namespace Aula.Sync;

/// <summary>
/// Reads the text of every downloaded PDF attachment that has none yet, both the ones this run downloaded and older
/// ones, and stores it, so tools can give a PDF's text to a model that can't read PDFs. Runs after
/// <see cref="AttachmentSync"/>. A PDF without readable text (a scan, a damaged file) is stored as empty, so it is not
/// read again.
/// </summary>
public sealed class AttachmentTextSync(AulaStore store, string attachmentsFolder)
{
    public const string Kind = "attachment_texts";

    private readonly PdfReader _reader = new();

    /// <summary>Inserted counts the PDFs read in this run, with or without text.</summary>
    public async Task<Result<SyncCounts>> SyncAsync() =>
        store.AttachmentsWithoutText() switch
        {
            Error error => error,
            List<StoredAttachment> attachments => await ReadAsync(attachments, 0),
        };

    // One attachment at a time, recursively: a Result switch inside a loop confuses the compiler's exhaustiveness check.
    private async Task<Result<SyncCounts>> ReadAsync(List<StoredAttachment> attachments, int index) =>
        index == attachments.Count
            ? new SyncCounts(attachments.Count, 0, 0)
            : await ReadOneAsync(attachments[index]) switch
            {
                Error error => error,
                StoredAttachment => await ReadAsync(attachments, index + 1),
            };

    private async Task<Result<StoredAttachment>> ReadOneAsync(StoredAttachment attachment)
    {
        FileInfo file = new(Path.Combine(attachmentsFolder, attachment.Path));
        string text = await _reader.ReadTextAsync(file, CancellationToken.None) switch
        {
            string read => read,
            // No text to give (a scan, a damaged or missing file): the tool offers the file itself instead.
            Error => "",
        };
        return store.SaveAttachmentText(attachment, text);
    }
}
