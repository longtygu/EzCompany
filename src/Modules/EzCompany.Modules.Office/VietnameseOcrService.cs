using System.IO;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;
using Tesseract;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;
using PdfPigPage = UglyToad.PdfPig.Content.Page;

namespace EzCompany.Modules.Office;

public sealed record OcrPageResult(
    int PageNumber,
    string Text,
    double ConfidencePercent,
    string Source);

public sealed record OcrWordBox(
    string Text,
    int LeftPx,
    int TopPx,
    int RightPx,
    int BottomPx);

public sealed record OcrWordLayoutResult(
    IReadOnlyList<OcrWordBox> Words,
    int ImageWidth,
    int ImageHeight,
    string PlainText,
    double ConfidencePercent);

public sealed record OcrDocumentResult(
    IReadOnlyList<OcrPageResult> Pages,
    string CombinedText,
    double AverageConfidencePercent,
    int OcrPageCount,
    int TextLayerPageCount);

/// <summary>
/// Offline Vietnamese + English OCR engine combining PdfPig text-layer extraction with
/// Tesseract 5 LSTM (<c>vie</c>/<c>eng</c>) for scanned PDFs and document photos.
/// </summary>
public sealed class VietnameseOcrService
{
    private readonly PdfPageRendererService _renderer;
    private readonly string _tessDataPath;

    public VietnameseOcrService(PdfPageRendererService renderer)
    {
        _renderer = renderer;
        _tessDataPath = ResolveTessDataDirectory();
    }

    public bool HasVietnameseModel => File.Exists(Path.Combine(_tessDataPath, "vie.traineddata"));
    public string TessDataDirectory => _tessDataPath;

    public Task<OcrPageResult> RecognizeImageBytesAsync(
        byte[] imageBytes,
        int pageNumber = 1,
        string languages = "vie+eng",
        CancellationToken ct = default) =>
        Task.Run(() => RecognizeImageBytesCore(imageBytes, pageNumber, languages), ct);

    public Task<OcrPageResult> RecognizeImageFileAsync(
        string imagePath,
        string languages = "vie+eng",
        CancellationToken ct = default)
    {
        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp ảnh cần quét OCR.", imagePath);
        }

        return Task.Run(() => RecognizeImageBytesCore(File.ReadAllBytes(imagePath), 1, languages), ct);
    }

    public async Task<OcrPageResult> ExtractPdfPageAsync(
        string pdfPath,
        int pageNumberOneBased,
        bool forceOcr = false,
        string languages = "vie+eng",
        CancellationToken ct = default)
    {
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp PDF.", pdfPath);
        }

        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!forceOcr)
            {
                string layerText = ExtractTextLayerLinesFromPdfPage(pdfPath, pageNumberOneBased);
                if (HasMeaningfulText(layerText))
                {
                    return new OcrPageResult(pageNumberOneBased, layerText, 100.0, "TextLayer");
                }
            }

            byte[] pngBytes = _renderer.RenderPageToPngBytes(pdfPath, pageNumberOneBased, dpi: 260);
            return RecognizeImageBytesCore(pngBytes, pageNumberOneBased, languages);
        }, ct).ConfigureAwait(false);
    }

    public async Task<OcrDocumentResult> ExtractPdfDocumentAsync(
        string pdfPath,
        bool forceOcr = false,
        string languages = "vie+eng",
        IProgress<(int Current, int Total)>? progress = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp PDF.", pdfPath);
        }

        int totalPages = _renderer.GetPageCount(pdfPath);
        if (totalPages <= 0)
        {
            return new OcrDocumentResult([], string.Empty, 0, 0, 0);
        }

        var pages = new List<OcrPageResult>(totalPages);
        byte[] pdfBytes = await File.ReadAllBytesAsync(pdfPath, ct).ConfigureAwait(false);
        string resolvedLang = ResolveAvailableLanguageSpec(languages);

        await Task.Run(() =>
        {
            TesseractEngine? sharedEngine = null;
            try
            {
                for (int p = 1; p <= totalPages; p++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report((p, totalPages));

                    if (!forceOcr)
                    {
                        string layerText = ExtractTextLayerLinesFromPdfPage(pdfPath, p);
                        if (HasMeaningfulText(layerText))
                        {
                            pages.Add(new OcrPageResult(p, layerText, 100.0, "TextLayer"));
                            continue;
                        }
                    }

                    sharedEngine ??= CreateEngine(resolvedLang);
                    byte[] pngBytes = _renderer.RenderPageToPngBytes(pdfBytes, p, dpi: 240);
                    pages.Add(RecognizeImageBytesWithEngine(pngBytes, p, sharedEngine));
                }
            }
            finally
            {
                sharedEngine?.Dispose();
            }
        }, ct).ConfigureAwait(false);

        var sb = new StringBuilder();
        for (int i = 0; i < pages.Count; i++)
        {
            if (pages.Count > 1)
            {
                if (i > 0) sb.AppendLine();
                sb.AppendLine($"--- Trang {pages[i].PageNumber} ---");
            }

            sb.AppendLine(pages[i].Text);
        }

        double avgConf = pages.Count > 0 ? Math.Round(pages.Average(x => x.ConfidencePercent), 1) : 0;
        int ocrCount = pages.Count(x => x.Source == "OcrVietnamese");
        int textCount = pages.Count(x => x.Source == "TextLayer");

        return new OcrDocumentResult(pages, sb.ToString().Trim(), avgConf, ocrCount, textCount);
    }

    public static string ExtractTextLayerLinesFromPdfPage(string pdfPath, int pageNumberOneBased)
    {
        using PdfPigDocument doc = PdfPigDocument.Open(pdfPath);
        if (pageNumberOneBased < 1 || pageNumberOneBased > doc.NumberOfPages)
        {
            return string.Empty;
        }

        PdfPigPage page = doc.GetPage(pageNumberOneBased);
        var words = page.GetWords().ToList();
        if (words.Count == 0)
        {
            return (page.Text ?? string.Empty).Trim();
        }

        // Group words into visual lines by baseline Y coordinate (top-to-bottom in PDF points)
        var lines = new List<(double Y, List<UglyToad.PdfPig.Content.Word> Words)>();
        foreach (var word in words.OrderByDescending(w => w.BoundingBox.Bottom).ThenBy(w => w.BoundingBox.Left))
        {
            double y = word.BoundingBox.Bottom;
            double tol = Math.Max(3.5, word.BoundingBox.Height * 0.55);
            int matchIdx = lines.FindIndex(l => Math.Abs(l.Y - y) <= tol);
            if (matchIdx >= 0)
            {
                lines[matchIdx].Words.Add(word);
            }
            else
            {
                lines.Add((y, [word]));
            }
        }

        var sb = new StringBuilder();
        foreach (var line in lines.OrderByDescending(l => l.Y))
        {
            string joined = string.Join(" ", line.Words.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)).Trim();
            if (!string.IsNullOrWhiteSpace(joined))
            {
                sb.AppendLine(joined);
            }
        }

        return sb.ToString().Trim();
    }

    public static void ExportTextToDocx(string outputPath, string text, string title = "Văn bản quét OCR")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using WordprocessingDocument doc = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document);
        MainDocumentPart mainPart = doc.AddMainDocumentPart();
        mainPart.Document = new Document();
        Body body = mainPart.Document.AppendChild(new Body());

        string[] lines = (text ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        foreach (string line in lines)
        {
            var p = new Paragraph();
            var run = new Run();
            run.AppendChild(new RunProperties(new RunFonts { Ascii = "Arial", HighAnsi = "Arial", ComplexScript = "Arial" }));
            run.AppendChild(new Text(line) { Space = SpaceProcessingModeValues.Preserve });
            p.AppendChild(run);
            body.AppendChild(p);
        }

        mainPart.Document.Save();
    }

    public static void ExportTextToPdf(string outputPath, string text, string title = "Văn bản PDF")
    {
        WindowsPdfFontResolver.EnsureInitialized();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        using var doc = new PdfDocument();
        doc.Info.Title = title;

        var font = new XFont("Arial", 11, XFontStyleEx.Regular);
        const double margin = 48;
        const double lineHeight = 16.5;

        PdfPage page = doc.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        XGraphics gfx = XGraphics.FromPdfPage(page);
        double maxWidth = page.Width.Point - margin * 2;
        double y = margin;

        try
        {
            string[] rawLines = (text ?? string.Empty).Replace("\r\n", "\n").Split('\n');
            foreach (string raw in rawLines)
            {
                if (string.IsNullOrEmpty(raw))
                {
                    y += lineHeight * 0.7;
                    if (y > page.Height.Point - margin)
                    {
                        gfx.Dispose();
                        page = doc.AddPage();
                        page.Size = PdfSharp.PageSize.A4;
                        gfx = XGraphics.FromPdfPage(page);
                        y = margin;
                    }

                    continue;
                }

                foreach (string wrapped in WrapLine(gfx, raw, font, maxWidth))
                {
                    if (y > page.Height.Point - margin)
                    {
                        gfx.Dispose();
                        page = doc.AddPage();
                        page.Size = PdfSharp.PageSize.A4;
                        gfx = XGraphics.FromPdfPage(page);
                        y = margin;
                    }

                    gfx.DrawString(wrapped, font, XBrushes.Black, new XPoint(margin, y));
                    y += lineHeight;
                }
            }
        }
        finally
        {
            gfx.Dispose();
        }

        doc.Save(outputPath);
    }

    public TesseractEngine CreateEngine(string languages = "vie+eng")
    {
        string lang = ResolveAvailableLanguageSpec(languages);
        var engine = new TesseractEngine(_tessDataPath, lang, EngineMode.LstmOnly);
        engine.SetVariable("preserve_interword_spaces", "1");
        return engine;
    }

    public OcrWordLayoutResult RecognizeImageWithWordBoxes(
        byte[] imageBytes,
        string languages = "vie+eng",
        TesseractEngine? reusableEngine = null)
    {
        TesseractEngine? ownedEngine = null;
        try
        {
            TesseractEngine engine = reusableEngine ?? (ownedEngine = CreateEngine(languages));
            byte[] preprocessed = PreprocessForOcr(imageBytes);
            using Pix pix = Pix.LoadFromMemory(preprocessed);
            using Page page = engine.Process(pix, PageSegMode.Auto);

            string text = (page.GetText() ?? string.Empty).Replace("\r\n", "\n").Trim();
            double confidence = Math.Round(Math.Clamp(page.GetMeanConfidence() * 100.0, 0.0, 100.0), 1);

            var boxes = new List<OcrWordBox>();
            using ResultIterator iter = page.GetIterator();
            iter.Begin();
            do
            {
                string? word = iter.GetText(PageIteratorLevel.Word);
                if (string.IsNullOrWhiteSpace(word))
                {
                    continue;
                }

                if (iter.TryGetBoundingBox(PageIteratorLevel.Word, out Tesseract.Rect rect))
                {
                    boxes.Add(new OcrWordBox(word.Trim(), rect.X1, rect.Y1, rect.X2, rect.Y2));
                }
            }
            while (iter.Next(PageIteratorLevel.Word));

            return new OcrWordLayoutResult(boxes, pix.Width, pix.Height, text, confidence);
        }
        finally
        {
            ownedEngine?.Dispose();
        }
    }

    private OcrPageResult RecognizeImageBytesCore(byte[] imageBytes, int pageNumber, string requestedLanguages)
    {
        using TesseractEngine engine = CreateEngine(requestedLanguages);
        return RecognizeImageBytesWithEngine(imageBytes, pageNumber, engine);
    }

    private static OcrPageResult RecognizeImageBytesWithEngine(byte[] imageBytes, int pageNumber, TesseractEngine engine)
    {
        byte[] preprocessed = PreprocessForOcr(imageBytes);
        using Pix pix = Pix.LoadFromMemory(preprocessed);
        using Page page = engine.Process(pix, PageSegMode.Auto);
        string text = (page.GetText() ?? string.Empty).Replace("\r\n", "\n").Trim();
        double confidence = Math.Round(Math.Clamp(page.GetMeanConfidence() * 100.0, 0.0, 100.0), 1);
        return new OcrPageResult(pageNumber, text, confidence, "OcrVietnamese");
    }

    private string ResolveAvailableLanguageSpec(string requested)
    {
        bool hasVie = File.Exists(Path.Combine(_tessDataPath, "vie.traineddata"));
        bool hasEng = File.Exists(Path.Combine(_tessDataPath, "eng.traineddata"));
        if (!hasVie && !hasEng)
        {
            throw new FileNotFoundException(
                $"Không tìm thấy gói dữ liệu OCR tiếng Việt (vie.traineddata) trong thư mục: {_tessDataPath}");
        }

        if (requested.Contains("vie", StringComparison.OrdinalIgnoreCase) &&
            requested.Contains("eng", StringComparison.OrdinalIgnoreCase) &&
            hasVie && hasEng)
        {
            return "vie+eng";
        }

        if (requested.Contains("vie", StringComparison.OrdinalIgnoreCase) && hasVie)
        {
            return "vie";
        }

        return hasVie ? "vie" : "eng";
    }

    private static byte[] PreprocessForOcr(byte[] imageBytes)
    {
        using SKBitmap? src = SKBitmap.Decode(imageBytes);
        if (src is null)
        {
            return imageBytes;
        }

        // Convert to crisp high-contrast grayscale bitmap for sharper Vietnamese diacritics
        int w = src.Width;
        int h = src.Height;
        using var gray = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(gray))
        using (var srcImg = SKImage.FromBitmap(src))
        using (var paint = new SKPaint())
        {
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                0.299f, 0.587f, 0.114f, 0, 0,
                0.299f, 0.587f, 0.114f, 0, 0,
                0.299f, 0.587f, 0.114f, 0, 0,
                0,      0,      0,      1, 0
            ]);
            canvas.Clear(SKColors.White);
            canvas.DrawImage(srcImg, 0, 0, SKSamplingOptions.Default, paint);
        }

        using SKImage img = SKImage.FromBitmap(gray);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static bool HasMeaningfulText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        int lettersOrDigits = text.Count(char.IsLetterOrDigit);
        return lettersOrDigits >= 12;
    }

    private static string ResolveTessDataDirectory()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "tessdata"),
            Path.Combine(baseDir, "Assets", "tessdata"),
            Path.Combine(Directory.GetCurrentDirectory(), "tessdata")
        ];

        foreach (string dir in candidates)
        {
            if (Directory.Exists(dir) &&
                (File.Exists(Path.Combine(dir, "vie.traineddata")) || File.Exists(Path.Combine(dir, "eng.traineddata"))))
            {
                return dir;
            }
        }

        return Path.Combine(baseDir, "tessdata");
    }

    private static IEnumerable<string> WrapLine(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        string[] words = text.Split(' ');
        var current = new StringBuilder();
        foreach (string word in words)
        {
            string probe = current.Length == 0 ? word : $"{current} {word}";
            if (gfx.MeasureString(probe, font).Width <= maxWidth || current.Length == 0)
            {
                current.Clear();
                current.Append(probe);
            }
            else
            {
                yield return current.ToString();
                current.Clear();
                current.Append(word);
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }
}
