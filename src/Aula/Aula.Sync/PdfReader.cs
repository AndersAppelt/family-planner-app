using Family.Core;
using Microsoft.Extensions.DataIngestion;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace Aula.Sync;

/// <summary>
/// Reads a PDF's text with PdfPig into an <see cref="IngestionDocument"/>: one section per page, one paragraph per
/// text block in reading order. Images and scans have no text, so a scanned PDF gives an empty document.
/// </summary>
public sealed class PdfReader : IngestionDocumentReader
{
    public override Task<IngestionDocument> ReadAsync(Stream source, string identifier, string mediaType,
        CancellationToken cancellationToken = default)
    {
        using PdfDocument pdf = PdfDocument.Open(source);
        IngestionDocument document = new(identifier);
        foreach (Page page in pdf.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            IngestionDocumentSection section = new();
            foreach (TextBlock block in Blocks(page))
            {
                section.Elements.Add(new IngestionDocumentParagraph(block.Text) { Text = block.Text, PageNumber = page.Number });
            }

            document.Sections.Add(section);
        }

        return Task.FromResult(document);
    }

    /// <summary>
    /// The PDF's text, paragraphs separated by a blank line. Fails with <c>pdf.unreadable</c> for a file that is not a
    /// readable PDF (damaged, encrypted, missing) and <c>pdf.no_text</c> for one without text, such as a scan.
    /// </summary>
    public async Task<Result<string>> ReadTextAsync(FileInfo file, CancellationToken cancellationToken)
    {
        IngestionDocument document;
        try
        {
            document = await ReadAsync(file, cancellationToken);
        }
        // PdfPig throws many exception types on damaged files; none of them should stop a sync.
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new Error("pdf.unreadable", $"Could not read {file.Name} as a PDF: {exception.Message}");
        }

        string text = string.Join("\n\n", document.EnumerateContent()
            .Select(element => element.Text?.Trim())
            .Where(paragraph => !string.IsNullOrEmpty(paragraph)));
        return text.Length == 0 ? new Error("pdf.no_text", $"{file.Name} has no text, it may be a scan.") : text;
    }

    private static IEnumerable<TextBlock> Blocks(Page page)
    {
        IEnumerable<Word> words = NearestNeighbourWordExtractor.Instance.GetWords(page.Letters);
        IReadOnlyList<TextBlock> blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
        return UnsupervisedReadingOrderDetector.Instance.Get(blocks);
    }
}
