using Family.Core;
using Microsoft.Extensions.DataIngestion;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Aula.Sync.Tests;

[TestFixture]
public class PdfReaderTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("pdf-reader-tests").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public async Task ReadAsync_MakesOneSectionPerPageWithItsText()
    {
        FileInfo file = Pdf("letter.pdf", ["Tur til skoven"], ["Husk madpakke"]);

        IngestionDocument document = await new PdfReader().ReadAsync(file);

        Assert.That(document.Sections, Has.Count.EqualTo(2));
        Assert.That(document.Sections[1].Elements.Single().Text, Is.EqualTo("Husk madpakke"));
        Assert.That(document.Sections[1].Elements.Single().PageNumber, Is.EqualTo(2));
    }

    [Test]
    public async Task ReadTextAsync_SeparatesParagraphsWithABlankLine()
    {
        FileInfo file = Pdf("letter.pdf", ["Tur til skoven"], ["Husk madpakke"]);

        Result<string> result = await new PdfReader().ReadTextAsync(file, CancellationToken.None);

        Assert.That(Text(result), Is.EqualTo("Tur til skoven\n\nHusk madpakke"));
    }

    [Test]
    public async Task ReadTextAsync_FailsWithNoTextForAPdfWithoutText()
    {
        FileInfo file = Pdf("scan.pdf", []);

        Result<string> result = await new PdfReader().ReadTextAsync(file, CancellationToken.None);

        Assert.That(Code(result), Is.EqualTo("pdf.no_text"));
    }

    [Test]
    public async Task ReadTextAsync_FailsWithUnreadableForAFileThatIsNotAPdf()
    {
        FileInfo file = new(Path.Combine(_folder, "broken.pdf"));
        await File.WriteAllTextAsync(file.FullName, "not a pdf");

        Result<string> result = await new PdfReader().ReadTextAsync(file, CancellationToken.None);

        Assert.That(Code(result), Is.EqualTo("pdf.unreadable"));
    }

    [Test]
    public async Task ReadTextAsync_FailsWithUnreadableForAMissingFile()
    {
        Result<string> result = await new PdfReader().ReadTextAsync(new FileInfo(Path.Combine(_folder, "gone.pdf")),
            CancellationToken.None);

        Assert.That(Code(result), Is.EqualTo("pdf.unreadable"));
    }

    private FileInfo Pdf(string name, params string[][] pages)
    {
        PdfDocumentBuilder builder = new();
        PdfDocumentBuilder.AddedFont font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (string[] paragraphs in pages)
        {
            PdfPageBuilder page = builder.AddPage(PageSize.A4);
            for (int index = 0; index < paragraphs.Length; index++)
            {
                _ = page.AddText(paragraphs[index], 12, new PdfPoint(50, 750 - (index * 200)), font);
            }
        }

        if (pages.Length == 0)
        {
            _ = builder.AddPage(PageSize.A4);
        }

        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, builder.Build());
        return new FileInfo(path);
    }

    private static string Text(Result<string> result) => result switch
    {
        string text => text,
        Error error => $"error: {error.Code}",
    };

    private static string Code(Result<string> result) => result switch
    {
        string text => $"text: {text}",
        Error error => error.Code,
    };
}
