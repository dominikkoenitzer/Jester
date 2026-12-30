using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Jester;

/// <summary>Renders the editor's text to a paginated A4 PDF document.</summary>
internal static class PdfExporter
{
    // QuestPDF always writes two dates, by itself those of the export, so every PDF gets the same.
    private static readonly DateTime AnyDate = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    static PdfExporter()
    {
        // QuestPDF Community licence: free for individuals and small businesses.
        QuestPDF.Settings.License = LicenseType.Community;
        // The PDF uses the editor's font, which is installed on the PC rather than shipped
        // with Jester. QuestPDF only looks at installed fonts when asked to.
        QuestPDF.Settings.UseSystemFonts = true;
        // Since QuestPDF 2026.9 one letter the font lacks stops the whole export; it is drawn as a box instead.
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
    }

    public static void Export(string path, string text, string documentTitle, string fontFamily, double fontSizePoints) =>
        Export(path, text, documentTitle, fontFamily, fontSizePoints, FileOps.Real);

    internal static void Export(string path, string text, string documentTitle, string fontFamily, double fontSizePoints,
        FileOps files)
    {
        string family = string.IsNullOrWhiteSpace(fontFamily) ? "Consolas" : fontFamily;
        float size = (float)Math.Clamp(fontSizePoints, 6, 24);

        // Map the editor's logical lines onto PDF lines; long lines wrap to the page.
        // QuestPDF ends a text at a NUL, which would lose the rest of its line, so a NUL is drawn as U+FFFD.
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\0', '\uFFFD').Split('\n');

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(2, Unit.Centimetre);
                page.DefaultTextStyle(t => t.FontFamily(family).FontSize(size).LineHeight(1.35f));

                page.Header()
                    .PaddingBottom(6)
                    .BorderBottom(1).BorderColor("#E8B53D")
                    .PaddingBottom(6)
                    .Text(documentTitle)
                    .SemiBold().FontSize(size + 2).FontColor("#4A1D6A");

                page.Content().PaddingVertical(10).Column(column =>
                {
                    foreach (string line in lines)
                        column.Item().Text(line.Length == 0 ? " " : line);
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(9).FontColor(Colors.Grey.Medium));
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).WithMetadata(new DocumentMetadata
        {
            CreationDate = AnyDate,
            ModifiedDate = AnyDate,
        });

        // GeneratePdf(path) deletes the old file before it renders, so a failed render would leave an empty one.
        MainWindow.SafeWrite(path, temp =>
        {
            using var stream = files.Create(temp);
            document.GeneratePdf(stream);
            stream.Flush(flushToDisk: true);
        }, files);
    }
}
