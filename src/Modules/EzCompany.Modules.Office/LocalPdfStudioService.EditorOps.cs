using System.IO;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace EzCompany.Modules.Office;

public sealed partial class LocalPdfStudioService
{
    public async Task<PdfOperationResult> CreatePdfAsync(
        string outputPath,
        string? initialText = null,
        string pageSize = "A4Portrait",
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        WindowsPdfFontResolver.EnsureInitialized();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        int pageCount;
        if (!string.IsNullOrWhiteSpace(initialText))
        {
            VietnameseOcrService.ExportTextToPdf(outputPath, initialText, Path.GetFileNameWithoutExtension(outputPath));
            pageCount = TryReadPageCountSafe(outputPath);
        }
        else
        {
            using var doc = new PdfDocument();
            PdfPage page = doc.AddPage();
            ApplyStandardPageSize(page, pageSize);
            doc.Save(outputPath);
            pageCount = 1;
        }

        return await RecordOperationAsync("Create", [], outputPath, pageCount, saveToVault, $"Size={pageSize}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> SaveAtomicCopyAsync(
        string workingPdfPath,
        string targetOutputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        string fullTarget = Path.GetFullPath(targetOutputPath);
        string dir = Path.GetDirectoryName(fullTarget)!;
        Directory.CreateDirectory(dir);

        string tempSibling = Path.Combine(dir, $".{Path.GetFileName(fullTarget)}.tmp.{Guid.NewGuid():N}");
        try
        {
            await using (FileStream src = File.OpenRead(workingPdfPath))
            await using (FileStream dst = File.Create(tempSibling))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }

            File.Move(tempSibling, fullTarget, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempSibling)) File.Delete(tempSibling);
            }
            catch
            {
            }
        }

        int pageCount = TryReadPageCountSafe(fullTarget);
        return await RecordOperationAsync("SaveEdit", [workingPdfPath], fullTarget, pageCount, saveToVault, "AtomicSave", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> DeletePagesAsync(
        string inputPath,
        IReadOnlyCollection<int> pageNumbersOneBased,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        HashSet<int> toRemove = pageNumbersOneBased.ToHashSet();

        using var outputDoc = new PdfDocument();
        for (int i = 0; i < inputDoc.PageCount; i++)
        {
            if (!toRemove.Contains(i + 1))
            {
                outputDoc.AddPage(inputDoc.Pages[i]);
            }
        }

        if (outputDoc.PageCount == 0)
        {
            throw new InvalidOperationException("Không thể xóa toàn bộ các trang của PDF (cần giữ lại ít nhất 1 trang).");
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("DeletePages", [inputPath], outputPath, pageCount, saveToVault, $"Removed={toRemove.Count}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> ReorderPagesAsync(
        string inputPath,
        IReadOnlyList<int> newOneBasedOrder,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        if (newOneBasedOrder is null || newOneBasedOrder.Count == 0)
        {
            throw new ArgumentException("Danh sách thứ tự trang không được rỗng.", nameof(newOneBasedOrder));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        using var outputDoc = new PdfDocument();

        foreach (int pageNumber in newOneBasedOrder)
        {
            if (pageNumber < 1 || pageNumber > inputDoc.PageCount)
            {
                throw new ArgumentOutOfRangeException(nameof(newOneBasedOrder), $"Số trang {pageNumber} vượt quá phạm vi 1..{inputDoc.PageCount}.");
            }

            outputDoc.AddPage(inputDoc.Pages[pageNumber - 1]);
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("ReorderPages", [inputPath], outputPath, pageCount, saveToVault, $"Pages={pageCount}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> InsertBlankPageAsync(
        string inputPath,
        int insertAtOneBased,
        string pageSize,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        using var outputDoc = new PdfDocument();

        int insertIndex = Math.Clamp(insertAtOneBased - 1, 0, inputDoc.PageCount);
        for (int i = 0; i < inputDoc.PageCount; i++)
        {
            if (i == insertIndex)
            {
                PdfPage blank = outputDoc.AddPage();
                ApplyStandardPageSize(blank, pageSize);
            }

            outputDoc.AddPage(inputDoc.Pages[i]);
        }

        if (insertIndex >= inputDoc.PageCount)
        {
            PdfPage blank = outputDoc.AddPage();
            ApplyStandardPageSize(blank, pageSize);
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("InsertBlankPage", [inputPath], outputPath, pageCount, saveToVault, $"At={insertIndex + 1}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> InsertImagePageAsync(
        string inputPath,
        string imagePath,
        int insertAtOneBased,
        bool fitToA4,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp ảnh.", imagePath);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        using var outputDoc = new PdfDocument();

        int insertIndex = Math.Clamp(insertAtOneBased - 1, 0, inputDoc.PageCount);
        for (int i = 0; i < inputDoc.PageCount; i++)
        {
            if (i == insertIndex)
            {
                AddImageAsPage(outputDoc, imagePath, fitToA4);
            }

            outputDoc.AddPage(inputDoc.Pages[i]);
        }

        if (insertIndex >= inputDoc.PageCount)
        {
            AddImageAsPage(outputDoc, imagePath, fitToA4);
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("InsertImagePage", [inputPath, imagePath], outputPath, pageCount, saveToVault, $"At={insertIndex + 1}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> StandardizePageFormatAsync(
        string inputPath,
        string targetSize,
        string? pageRangeSpec,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        HashSet<int> targets = ParsePageRanges(pageRangeSpec, inputDoc.PageCount).ToHashSet();
        using XPdfForm form = XPdfForm.FromFile(inputPath);
        using var outputDoc = new PdfDocument();

        const double margin = 18.0;
        for (int i = 0; i < inputDoc.PageCount; i++)
        {
            int pageNum = i + 1;
            if (!targets.Contains(pageNum))
            {
                outputDoc.AddPage(inputDoc.Pages[i]);
                continue;
            }

            PdfPage page = outputDoc.AddPage();
            ApplyStandardPageSize(page, targetSize);

            form.PageNumber = pageNum;
            double srcW = Math.Max(1.0, form.PointWidth);
            double srcH = Math.Max(1.0, form.PointHeight);
            double availW = Math.Max(36.0, page.Width.Point - margin * 2);
            double availH = Math.Max(36.0, page.Height.Point - margin * 2);
            double scale = Math.Min(availW / srcW, availH / srcH);
            double drawW = srcW * scale;
            double drawH = srcH * scale;
            double drawX = (page.Width.Point - drawW) / 2.0;
            double drawY = (page.Height.Point - drawH) / 2.0;

            using XGraphics gfx = XGraphics.FromPdfPage(page);
            gfx.DrawRectangle(XBrushes.White, 0, 0, page.Width.Point, page.Height.Point);
            gfx.DrawImage(form, drawX, drawY, drawW, drawH);
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("StandardizeFormat", [inputPath], outputPath, pageCount, saveToVault, $"Target={targetSize}", ct)
            .ConfigureAwait(false);
    }

    public IReadOnlyList<PdfPageTextBlock> ExtractPageTextBlocks(string pdfPath, int pageNumberOneBased)
    {
        if (!File.Exists(pdfPath))
        {
            return [];
        }

        using PdfPigDocument doc = PdfPigDocument.Open(pdfPath);
        if (pageNumberOneBased < 1 || pageNumberOneBased > doc.NumberOfPages)
        {
            return [];
        }

        UglyToad.PdfPig.Content.Page page = doc.GetPage(pageNumberOneBased);
        double pageW = Math.Max(1.0, page.Width);
        double pageH = Math.Max(1.0, page.Height);
        var words = page.GetWords().ToList();
        if (words.Count == 0)
        {
            return [];
        }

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

        var blocks = new List<PdfPageTextBlock>();
        int idx = 0;
        foreach (var line in lines.OrderByDescending(l => l.Y))
        {
            var ordered = line.Words.OrderBy(w => w.BoundingBox.Left).ToList();
            string text = string.Join(" ", ordered.Select(w => w.Text)).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            double minLeft = ordered.Min(w => w.BoundingBox.Left);
            double maxRight = ordered.Max(w => w.BoundingBox.Right);
            double minBottom = ordered.Min(w => w.BoundingBox.Bottom);
            double maxTop = ordered.Max(w => w.BoundingBox.Top);
            double avgHeight = Math.Clamp(ordered.Average(w => w.BoundingBox.Height), 7.0, 48.0);

            double xPct = Math.Clamp(minLeft / pageW * 100.0, 0.0, 99.0);
            double yPct = Math.Clamp((pageH - maxTop) / pageH * 100.0, 0.0, 99.0);
            double wPct = Math.Clamp((maxRight - minLeft) / pageW * 100.0, 2.0, 100.0 - xPct);
            double hPct = Math.Clamp((maxTop - minBottom) / pageH * 100.0, 1.2, 100.0 - yPct);

            blocks.Add(new PdfPageTextBlock(idx++, text, xPct, yPct, wPct, hPct, Math.Round(avgHeight, 1)));
        }

        return blocks;
    }

    public async Task<PdfOperationResult> InsertTextOnPdfAsync(
        string inputPath,
        int pageNumberOneBased,
        string text,
        double xPercent,
        double yPercent,
        double fontSize,
        bool bold,
        string colorHex,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Nội dung chữ cần chèn không được để trống.", nameof(text));
        }

        WindowsPdfFontResolver.EnsureInitialized();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        using var outputDoc = new PdfDocument();
        for (int i = 0; i < inputDoc.PageCount; i++)
        {
            outputDoc.AddPage(inputDoc.Pages[i]);
        }

        int targetIdx = Math.Clamp(pageNumberOneBased - 1, 0, Math.Max(0, outputDoc.PageCount - 1));
        PdfPage page = outputDoc.Pages[targetIdx];
        double clampedSize = Math.Clamp(fontSize, 6.0, 96.0);
        var font = new XFont("Arial", clampedSize, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular);
        var brush = new XSolidBrush(ParseHexColor(colorHex, 1.0));

        double drawX = Math.Clamp(xPercent, 1.0, 95.0) / 100.0 * page.Width.Point;
        double drawY = Math.Clamp(yPercent, 1.0, 95.0) / 100.0 * page.Height.Point;
        double maxWidth = Math.Max(40.0, page.Width.Point - drawX - 18.0);
        double lineStep = clampedSize * 1.32;

        using (XGraphics gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append))
        {
            double curY = drawY;
            foreach (string rawLine in text.Replace("\r\n", "\n").Split('\n'))
            {
                foreach (string wrapped in WrapTextForGfx(gfx, rawLine, font, maxWidth))
                {
                    gfx.DrawString(wrapped, font, brush, new XPoint(drawX, curY), XStringFormats.TopLeft);
                    curY += lineStep;
                }
            }
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("InsertText", [inputPath], outputPath, pageCount, saveToVault, $"Page={targetIdx + 1}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> ReplaceTextRegionOnPdfAsync(
        string inputPath,
        int pageNumberOneBased,
        double xPercent,
        double yPercent,
        double widthPercent,
        double heightPercent,
        string newText,
        double fontSize,
        bool bold,
        string textColorHex,
        string coverColorHex,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        WindowsPdfFontResolver.EnsureInitialized();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        using var outputDoc = new PdfDocument();
        for (int i = 0; i < inputDoc.PageCount; i++)
        {
            outputDoc.AddPage(inputDoc.Pages[i]);
        }

        int targetIdx = Math.Clamp(pageNumberOneBased - 1, 0, Math.Max(0, outputDoc.PageCount - 1));
        PdfPage page = outputDoc.Pages[targetIdx];

        double rectX = Math.Max(0, Math.Clamp(xPercent, 0, 99) / 100.0 * page.Width.Point - 2.0);
        double rectY = Math.Max(0, Math.Clamp(yPercent, 0, 99) / 100.0 * page.Height.Point - 2.0);
        double rectW = Math.Clamp(widthPercent, 2, 100) / 100.0 * page.Width.Point + 6.0;
        double rectH = Math.Clamp(heightPercent, 1.2, 100) / 100.0 * page.Height.Point + 5.0;

        var coverBrush = new XSolidBrush(ParseHexColor(coverColorHex, 1.0));
        double clampedSize = Math.Clamp(fontSize, 6.0, 96.0);
        var font = new XFont("Arial", clampedSize, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular);
        var textBrush = new XSolidBrush(ParseHexColor(textColorHex, 1.0));

        using (XGraphics gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append))
        {
            gfx.DrawRectangle(coverBrush, rectX, rectY, rectW, rectH);
            if (!string.IsNullOrEmpty(newText))
            {
                double maxW = Math.Max(rectW, page.Width.Point - rectX - 18.0);
                double curY = rectY + 1.0;
                foreach (string rawLine in newText.Replace("\r\n", "\n").Split('\n'))
                {
                    foreach (string wrapped in WrapTextForGfx(gfx, rawLine, font, maxW))
                    {
                        gfx.DrawString(wrapped, font, textBrush, new XPoint(rectX + 1.5, curY), XStringFormats.TopLeft);
                        curY += clampedSize * 1.28;
                    }
                }
            }
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("EditText", [inputPath], outputPath, pageCount, saveToVault, $"Page={targetIdx + 1}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> ReplacePageWithImageAsync(
        string inputPath,
        int pageNumberOneBased,
        byte[] pngBytes,
        string outputPath,
        bool landscape = false,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        int targetIdx = Math.Clamp(pageNumberOneBased - 1, 0, Math.Max(0, inputDoc.PageCount - 1));

        string tempImg = Path.Combine(Path.GetTempPath(), $"ezpdf_a4_{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(tempImg, pngBytes, ct).ConfigureAwait(false);

            using var outputDoc = new PdfDocument();
            for (int i = 0; i < inputDoc.PageCount; i++)
            {
                if (i != targetIdx)
                {
                    outputDoc.AddPage(inputDoc.Pages[i]);
                    continue;
                }

                PdfPage page = outputDoc.AddPage();
                page.Size = PdfSharp.PageSize.A4;
                page.Orientation = landscape ? PdfSharp.PageOrientation.Landscape : PdfSharp.PageOrientation.Portrait;

                using XImage xImg = XImage.FromFile(tempImg);
                using XGraphics gfx = XGraphics.FromPdfPage(page);
                gfx.DrawImage(xImg, 0, 0, page.Width.Point, page.Height.Point);
            }

            int pageCount = outputDoc.PageCount;
            outputDoc.Save(outputPath);
            return await RecordOperationAsync("StraightenA4", [inputPath], outputPath, pageCount, saveToVault, $"Page={targetIdx + 1}", ct)
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (File.Exists(tempImg)) File.Delete(tempImg);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Creates a Searchable Dual-Layer PDF: keeps each page's original scanned visual fidelity
    /// while embedding an invisible Vietnamese OCR text layer aligned word-for-word for search and copy.
    /// </summary>
    public async Task<PdfOperationResult> ExportSearchablePdfAsync(
        string inputPdfPath,
        string outputPath,
        VietnameseOcrService ocrService,
        PdfPageRendererService renderer,
        string languages = "vie+eng",
        bool saveToVault = false,
        IProgress<(int Current, int Total)>? progress = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(inputPdfPath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp PDF nguồn.", inputPdfPath);
        }

        WindowsPdfFontResolver.EnsureInitialized();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        byte[] pdfBytes = await File.ReadAllBytesAsync(inputPdfPath, ct).ConfigureAwait(false);
        int pageCount = await Task.Run(() => renderer.GetPageCount(pdfBytes), ct).ConfigureAwait(false);
        if (pageCount <= 0)
        {
            throw new InvalidOperationException("Tệp PDF không có trang nào.");
        }

        var tempImages = new List<string>(pageCount);
        try
        {
            await Task.Run(() =>
            {
                using PdfPigDocument pigDoc = PdfPigDocument.Open(inputPdfPath);
                using var outputDoc = new PdfDocument();
                using Tesseract.TesseractEngine engine = ocrService.CreateEngine(languages);
                var hiddenBrush = new XSolidBrush(XColor.FromArgb(1, 255, 255, 255));

                for (int p = 1; p <= pageCount; p++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report((p, pageCount));

                    byte[] pagePng = renderer.RenderPageToPngBytes(pdfBytes, p, dpi: 200);
                    string tmpImg = Path.Combine(Path.GetTempPath(), $"ezpdf_srch_{Guid.NewGuid():N}.png");
                    tempImages.Add(tmpImg);
                    File.WriteAllBytes(tmpImg, pagePng);

                    OcrWordLayoutResult layout = ocrService.RecognizeImageWithWordBoxes(pagePng, languages, engine);

                    PdfPage page = outputDoc.AddPage();
                    if (p <= pigDoc.NumberOfPages)
                    {
                        UglyToad.PdfPig.Content.Page pigPage = pigDoc.GetPage(p);
                        page.Width = XUnit.FromPoint(Math.Max(72, pigPage.Width));
                        page.Height = XUnit.FromPoint(Math.Max(72, pigPage.Height));
                    }
                    else
                    {
                        page.Size = PdfSharp.PageSize.A4;
                    }

                    double pageW = page.Width.Point;
                    double pageH = page.Height.Point;
                    double imgW = Math.Max(1.0, layout.ImageWidth);
                    double imgH = Math.Max(1.0, layout.ImageHeight);

                    using XGraphics gfx = XGraphics.FromPdfPage(page);
                    // Draw nearly-invisible aligned OCR words FIRST behind or atop image; drawing on top with alpha=1 keeps PdfPig extraction clean
                    using XImage xImg = XImage.FromFile(tmpImg);
                    gfx.DrawImage(xImg, 0, 0, pageW, pageH);

                    foreach (OcrWordBox w in layout.Words)
                    {
                        double x = Math.Clamp(w.LeftPx / imgW * pageW, 0, Math.Max(0, pageW - 4));
                        double y = Math.Clamp(w.TopPx / imgH * pageH, 0, Math.Max(0, pageH - 4));
                        double hPt = Math.Clamp((w.BottomPx - w.TopPx) / imgH * pageH * 0.85, 5.0, 44.0);
                        var font = new XFont("Arial", hPt, XFontStyleEx.Regular);
                        gfx.DrawString(w.Text, font, hiddenBrush, new XPoint(x, y), XStringFormats.TopLeft);
                    }
                }

                outputDoc.Save(outputPath);
            }, ct).ConfigureAwait(false);

            return await RecordOperationAsync("SearchablePdf", [inputPdfPath], outputPath, pageCount, saveToVault, $"Pages={pageCount}", ct)
                .ConfigureAwait(false);
        }
        finally
        {
            foreach (string tmp in tempImages)
            {
                try
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                catch
                {
                }
            }
        }
    }

    private static void ApplyStandardPageSize(PdfPage page, string sizeName)
    {
        switch ((sizeName ?? "A4Portrait").Trim())
        {
            case "A4Landscape":
                page.Size = PdfSharp.PageSize.A4;
                page.Orientation = PdfSharp.PageOrientation.Landscape;
                break;
            case "Letter":
                page.Size = PdfSharp.PageSize.Letter;
                page.Orientation = PdfSharp.PageOrientation.Portrait;
                break;
            default:
                page.Size = PdfSharp.PageSize.A4;
                page.Orientation = PdfSharp.PageOrientation.Portrait;
                break;
        }
    }

    private static void AddImageAsPage(PdfDocument doc, string imagePath, bool fitToA4)
    {
        PdfPage page = doc.AddPage();
        using XImage xImg = XImage.FromFile(imagePath);
        if (fitToA4)
        {
            page.Size = PdfSharp.PageSize.A4;
            double maxW = page.Width.Point - 28;
            double maxH = page.Height.Point - 28;
            double scale = Math.Min(maxW / xImg.PointWidth, maxH / xImg.PointHeight);
            double drawW = xImg.PointWidth * scale;
            double drawH = xImg.PointHeight * scale;
            double x = (page.Width.Point - drawW) / 2.0;
            double y = (page.Height.Point - drawH) / 2.0;
            using XGraphics gfx = XGraphics.FromPdfPage(page);
            gfx.DrawImage(xImg, x, y, drawW, drawH);
        }
        else
        {
            page.Width = XUnit.FromPoint(Math.Max(72, xImg.PointWidth));
            page.Height = XUnit.FromPoint(Math.Max(72, xImg.PointHeight));
            using XGraphics gfx = XGraphics.FromPdfPage(page);
            gfx.DrawImage(xImg, 0, 0, page.Width.Point, page.Height.Point);
        }
    }

    private static IEnumerable<string> WrapTextForGfx(XGraphics gfx, string line, XFont font, double maxWidth)
    {
        if (string.IsNullOrEmpty(line))
        {
            yield return string.Empty;
            yield break;
        }

        string[] words = line.Split(' ');
        var sb = new StringBuilder();
        foreach (string word in words)
        {
            string probe = sb.Length == 0 ? word : $"{sb} {word}";
            if (gfx.MeasureString(probe, font).Width <= maxWidth || sb.Length == 0)
            {
                sb.Clear();
                sb.Append(probe);
            }
            else
            {
                yield return sb.ToString();
                sb.Clear();
                sb.Append(word);
            }
        }

        if (sb.Length > 0)
        {
            yield return sb.ToString();
        }
    }
}
