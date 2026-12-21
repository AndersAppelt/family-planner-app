using Family.Core;
using Microsoft.Data.Sqlite;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Aula.Sync.Tests;

[TestFixture]
public class AttachmentTextSyncTests
{
    private string _path = "";
    private string _folder = "";
    private AulaStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"aula-attachment-texts-{Guid.NewGuid():N}.db");
        _folder = Directory.CreateTempSubdirectory("aula-attachment-texts").FullName;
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

        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task Sync_StoresTheTextOfEachPdf()
    {
        Save(6001, "plan.pdf", Pdf("Tur til skoven"));
        Save(6002, "scan.pdf", Pdf(null));
        Save(6003, "broken.pdf", [1, 2, 3]);

        Result<SyncCounts> result = await new AttachmentTextSync(_store, _folder).SyncAsync();

        Assert.That(Counts(result), Is.EqualTo(new SyncCounts(3, 0, 0)));
        Assert.That(new[] { 6001L, 6002L, 6003L }.Select(Text), Is.EqualTo(new[] { "Tur til skoven", "", "" }));
    }

    [Test]
    public async Task Sync_ReadsEachPdfOnce()
    {
        Save(6001, "plan.pdf", Pdf("Tur til skoven"));
        _ = await new AttachmentTextSync(_store, _folder).SyncAsync(); // the first read

        Result<SyncCounts> second = await new AttachmentTextSync(_store, _folder).SyncAsync();

        Assert.That(Counts(second), Is.EqualTo(new SyncCounts(0, 0, 0)));
    }

    [Test]
    public async Task Sync_LeavesOtherFilesAlone()
    {
        Save(6001, "lektier.docx", [1, 2, 3]);

        Result<SyncCounts> result = await new AttachmentTextSync(_store, _folder).SyncAsync();

        Assert.That((Counts(result), Text(6001)), Is.EqualTo((new SyncCounts(0, 0, 0), (string?)null)));
    }

    private void Save(long fileId, string name, byte[] content)
    {
        string relativePath = Path.Combine(fileId.ToString(System.Globalization.CultureInfo.InvariantCulture), name);
        string path = Path.Combine(_folder, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!); // returns the folder
        File.WriteAllBytes(path, content);
        _ = _store.SaveAttachment(new StoredAttachment(fileId, PostSync.Kind, "1", null, name, relativePath)) switch
        {
            StoredAttachment saved => saved,
            Error error => throw new AssertionException(error.Message),
        };
    }

    // A one-page PDF with the text, or an empty page for null, as a scan has no text.
    private static byte[] Pdf(string? text)
    {
        PdfDocumentBuilder builder = new();
        PdfPageBuilder page = builder.AddPage(PageSize.A4);
        if (text is not null)
        {
            _ = page.AddText(text, 12, new PdfPoint(50, 750), builder.AddStandard14Font(Standard14Font.Helvetica));
        }

        return builder.Build();
    }

    private string? Text(long fileId) => _store.Attachment(fileId) switch
    {
        StoredAttachment attachment => attachment.Text,
        Error error => throw new AssertionException(error.Message),
    };

    private static SyncCounts? Counts(Result<SyncCounts> result) => result switch
    {
        SyncCounts counts => counts,
        Error error => throw new AssertionException(error.Message),
    };
}
