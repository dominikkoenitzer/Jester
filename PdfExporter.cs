using System.Globalization;
using System.IO;
using System.Text;
using QuestPDF.Drawing;
using QuestPDF.Drawing.Exceptions;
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

    // Guards the global glyph check, which the probe for missing letters turns on for a moment.
    private static readonly object GlyphCheck = new();

    /// <summary>Writes the PDF, its text bold or italic as the editor's; true when the font lacks a character of the text or title,
    /// which the PDF then shows as a box or a blank.</summary>
    public static bool Export(string path, string text, string documentTitle, string fontFamily, double fontSizePoints,
        bool bold = false, bool italic = false) =>
        Export(path, text, documentTitle, fontFamily, fontSizePoints, FileOps.Real, bold, italic);

    internal static bool Export(string path, string text, string documentTitle, string fontFamily, double fontSizePoints,
        FileOps files, bool bold = false, bool italic = false)
    {
        string family = string.IsNullOrWhiteSpace(fontFamily) ? "Consolas" : fontFamily;
        float size = (float)Math.Clamp(fontSizePoints, 6, 24);

        // Map the editor's logical lines onto PDF lines; long lines wrap to the page.
        // QuestPDF ends a text at a NUL, which would lose the rest of its line, so a NUL is drawn as U+FFFD.
        string[] lines = Array.ConvertAll(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\0', '\uFFFD').Split('\n'), ExpandTabs);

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
                        Styled(column.Item().Text(line.Length == 0 ? " " : line), bold, italic);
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
        try
        {
            MainWindow.SafeWrite(path, temp =>
            {
                using var stream = files.Create(temp);
                lock (GlyphCheck)
                    document.GeneratePdf(stream);
                stream.Flush(flushToDisk: true);
            }, files);
        }
        catch (DocumentDrawingException ex) when (!Available(family))
        {
            throw new FontNotForPdfException(family, ex);
        }

        return Lacks(documentTitle, lines, family, size, bold, italic);
    }

    // The body text in the editor's style; the heading and the page numbers keep their own.
    private static void Styled(TextBlockDescriptor text, bool bold, bool italic)
    {
        if (bold)
            text.Bold();
        if (italic)
            text.Italic();
    }

    // Whether QuestPDF finds the family among its own and the installed fonts; WPF lists some it does not, such as its composite fonts.
    private static bool Available(string family) =>
        FontManager.GetRegisteredFonts().Concat(FontManager.GetSystemFonts())
            .Any(f => string.Equals(f.FamilyName, family, StringComparison.OrdinalIgnoreCase));

    // The editor keeps AvalonEdit's tab stops of four columns; QuestPDF draws a tab as one blank.
    private const int TabSize = 4;

    /// <summary>The line with each tab turned into the blanks up to the next tab stop, so an indent keeps its depth.</summary>
    private static string ExpandTabs(string line)
    {
        if (!line.Contains('\t'))
            return line;

        var expanded = new StringBuilder(line.Length + TabSize);
        int column = 0;
        var e = StringInfo.GetTextElementEnumerator(line);
        while (e.MoveNext())
        {
            string element = e.GetTextElement();
            if (element == "\t")
            {
                int blanks = TabSize - column % TabSize;
                expanded.Append(' ', blanks);
                column += blanks;
            }
            else
            {
                expanded.Append(element);
                column++;
            }
        }
        return expanded.ToString();
    }

    /// <summary>Whether the font lacks a character of the title or lines: each distinct character once, in the face it is drawn in,
    /// laid out with QuestPDF's glyph check on.</summary>
    private static bool Lacks(string title, string[] lines, string family, float size, bool bold, bool italic)
    {
        string titleSample = Distinct([title]);
        string textSample = Distinct(lines);

        var probe = Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.DefaultTextStyle(t => t.FontFamily(family).FontSize(size));
            page.Content().Column(column =>
            {
                if (titleSample.Length > 0)
                    column.Item().Text(titleSample).SemiBold().FontSize(size + 2);
                if (textSample.Length > 0)
                    Styled(column.Item().Text(textSample), bold, italic);
            });
        }));

        lock (GlyphCheck)
        {
            QuestPDF.Settings.ThrowOnMissingTextGlyphs = true;
            try
            {
                probe.GeneratePdf(Stream.Null);
                return false;
            }
            catch (DocumentDrawingException)
            {
                // The family was found by the export itself, so what is not drawable here is a missing glyph.
                return true;
            }
            catch (Exception)
            {
                // The PDF is written by now; a probe that fails for another reason cannot tell, so it says nothing.
                return false;
            }
            finally
            {
                QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
            }
        }
    }

    // Each text element of the texts once, apart by blanks; whole elements, so an emoji with its modifier or a letter with its marks is looked up as drawn.
    private static string Distinct(IEnumerable<string> texts)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string t in texts)
        {
            var e = StringInfo.GetTextElementEnumerator(t);
            while (e.MoveNext())
                seen.Add(e.GetTextElement());
        }
        return string.Join(" ", seen);
    }
}

/// <summary>The PDF cannot be drawn in the editor's font, because QuestPDF does not find that family.</summary>
internal sealed class FontNotForPdfException(string family, Exception inner)
    : Exception("The font " + family + " is not available for the PDF.", inner)
{
    public string Family { get; } = family;
}
