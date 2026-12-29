using System.Reflection;
using SkiaSharp;

namespace CoopMarket.Api.Documents;

/// <summary>Writes text and tables from top to bottom on A4 pages, and starts a new page when one is full.</summary>
/// <param name="footer">What the bottom of each page says, before the page number.</param>
/// <param name="pageCount">How many pages there will be, or null while that is still being found out.</param>
internal sealed class PdfDocument(SKDocument document, string footer, int? pageCount) : IDisposable
{
    public const float Width = PageWidth - 2 * Margin;
    public const float TextSize = 9;
    private const float PageWidth = 595;
    private const float PageHeight = 842;
    private const float Margin = 48;
    private const float FooterHeight = 24;
    private const float LineSpacing = 1.4f;
    private static readonly SKTypeface Regular = Load("DejaVuSans.ttf");
    private static readonly SKTypeface Bold = Load("DejaVuSans-Bold.ttf");
    private static readonly SKColor Ink = new(0x1f, 0x29, 0x33);
    private static readonly SKColor Faint = new(0x55, 0x60, 0x6b);

    private readonly SKPaint _paint = new() { IsAntialias = true, Color = Ink };
    private readonly Dictionary<(float Size, bool Bold), SKFont> _fonts = [];
    private SKCanvas? _canvas;
    private int _page;

    /// <summary>How far down the page the next text goes.</summary>
    public float Top { get; set; }

    /// <summary>Draws a document, twice, because the first page already says how many there are.</summary>
    public static byte[] Create(string title, string author, string footer, DateTimeOffset createdAt, Action<PdfDocument> draw)
    {
        int pages = Draw(Stream.Null, null);
        using var content = new MemoryStream();
        Draw(content, pages);
        return content.ToArray();

        int Draw(Stream target, int? pageCount)
        {
            using SKDocument document = SKDocument.CreatePdf(target, new SKDocumentPdfMetadata
            {
                Title = title, Author = author, Creator = "coop-market", Creation = createdAt.UtcDateTime, Modified = createdAt.UtcDateTime,
                RasterDpi = SKDocument.DefaultRasterDpi, EncodingQuality = 100
            });
            using var pdf = new PdfDocument(document, footer, pageCount);
            pdf.StartPage();
            draw(pdf);
            pdf.EndPage();
            document.Close();
            return pdf._page;
        }
    }

    /// <summary>Starts a new page when less than this height is left.</summary>
    /// <returns>Whether it did.</returns>
    public bool Reserve(float height)
    {
        if (Top + height <= PageHeight - Margin - FooterHeight)
            return false;
        EndPage();
        StartPage();
        return true;
    }

    public void Text(string text, float size = TextSize, bool isBold = false)
    {
        foreach (string line in Wrap(text, Width, Font(size, isBold)))
        {
            Reserve(size * LineSpacing);
            Write(line, 0, Width, Top, size, isBold);
            Top += size * LineSpacing;
        }
    }

    public void Line()
    {
        using var stroke = new SKPaint { Color = new SKColor(0xc9, 0xd0, 0xd6), StrokeWidth = 0.75f, IsStroke = true };
        _canvas!.DrawLine(Margin, Top, Margin + Width, Top, stroke);
        Top += 6;
    }

    /// <summary>Writes cells next to each other, as high as the highest one. A row is never split over two pages.</summary>
    /// <param name="startedPage">Called when the row didn't fit any more, to repeat the head of a table.</param>
    public void Row(PdfCell[] cells, Action? startedPage = null)
    {
        (PdfCell Cell, List<(string Text, bool IsFaint)> Lines)[] wrapped =
        [
            .. cells.Select(cell => (cell, (List<(string, bool)>)
            [
                .. Wrap(cell.Text, cell.Width, Font(TextSize, cell.IsBold)).Select(line => (line, false)),
                .. cell.Note is { } note ? Wrap(note, cell.Width, Font(TextSize, false)).Select(line => (line, true)) : []
            ]))
        ];
        float height = wrapped.Max(cell => cell.Lines.Count) * TextSize * LineSpacing;
        if (Reserve(height))
            startedPage?.Invoke();
        foreach ((PdfCell cell, List<(string Text, bool IsFaint)> lines) in wrapped)
            for (int index = 0; index < lines.Count; index++)
                Write(
                    lines[index].Text, cell.Left, cell.Width, Top + index * TextSize * LineSpacing, TextSize, cell.IsBold && !lines[index].IsFaint,
                    cell.IsRight, lines[index].IsFaint);
        Top += height;
    }

    public void Dispose()
    {
        foreach (SKFont font in _fonts.Values)
            font.Dispose();
        _paint.Dispose();
    }

    private SKFont Font(float size, bool isBold)
    {
        if (!_fonts.TryGetValue((size, isBold), out SKFont? font))
            _fonts[(size, isBold)] = font = CreateFont(size, isBold);
        return font;
    }

    private void StartPage()
    {
        _canvas = document.BeginPage(PageWidth, PageHeight);
        _page++;
        Top = Margin;
    }

    private void EndPage()
    {
        float top = PageHeight - Margin - TextSize;
        Write(footer, 0, Width - 80, top, TextSize - 1, isFaint: true);
        Write($"Page {_page} of {pageCount ?? _page}", Width - 80, 80, top, TextSize - 1, isRight: true, isFaint: true);
        document.EndPage();
    }

    private void Write(
        string text, float left, float width, float top, float size, bool isBold = false, bool isRight = false, bool isFaint = false)
    {
        SKFont font = Font(size, isBold);
        _paint.Color = isFaint ? Faint : Ink;
        float x = Margin + left + (isRight ? width : 0);
        _canvas!.DrawText(text, x, top + size, isRight ? SKTextAlign.Right : SKTextAlign.Left, font, _paint);
    }

    /// <summary>Breaks text between words where it can, and inside a word that is too long for a line.</summary>
    internal static List<string> Wrap(string text, float width, float size, bool isBold)
    {
        using SKFont font = CreateFont(size, isBold);
        return Wrap(text, width, font);
    }

    private static List<string> Wrap(string text, float width, SKFont font)
    {
        List<string> lines = [];
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string rest = paragraph.Trim();
            while (rest.Length > 0 && font.MeasureText(rest) > width)
            {
                int fits = Math.Max(1, font.BreakText(rest, width));
                int space = rest.LastIndexOf(' ', Math.Min(fits, rest.Length - 1));
                int end = space > 0 ? space : char.IsHighSurrogate(rest[fits - 1]) ? fits + 1 : fits;
                lines.Add(rest[..end].TrimEnd());
                rest = rest[end..].TrimStart();
            }

            lines.Add(rest);
        }

        return lines;
    }

    private static SKFont CreateFont(float size, bool isBold) => new(isBold ? Bold : Regular, size) { Subpixel = true, LinearMetrics = true, Hinting = SKFontHinting.None };

    /// <summary>The fonts come along, because a server may have none.</summary>
    private static SKTypeface Load(string file)
    {
        using Stream font = Assembly.GetExecutingAssembly().GetManifestResourceStream($"CoopMarket.Api.Documents.Fonts.{file}")
                            ?? throw new InvalidOperationException($"The font {file} is missing.");
        return SKTypeface.FromStream(font);
    }
}

/// <param name="Left">Where the cell starts, from the left margin.</param>
/// <param name="Note">Smaller matters, written below the text in a lighter colour.</param>
internal sealed record PdfCell(
    string Text, float Left, float Width, bool IsRight = false, bool IsBold = false, string? Note = null);
