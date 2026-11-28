using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EzCompany.Core.Abstractions;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace EzCompany.Modules.Office;

public sealed record PdfInspectionResult(int PageCount, string TextSample);

public sealed record PdfWatermarkOptions(
    string Text,
    bool IncludeTimestamp = true,
    bool IncludeUsername = true,
    double Opacity = 0.25,
    double FontSize = 36,
    string ColorHex = "#B00020",
    double AngleDegrees = -45);

public sealed record PdfOperationResult(
    string OutputPath,
    string? VaultRelativePath,
    string Sha256Hex,
    int PageCount);

public sealed record ManagedPdfFileItem(
    string FilePath,
    string FileName,
    int PageCount,
    long FileSizeBytes,
    string SourceTag,
    DateTimeOffset ModifiedAtUtc,
    string LastOperation)
{
    public string SizeDisplay => FileSizeBytes >= 1024 * 1024
        ? $"{FileSizeBytes / (1024.0 * 1024.0):F2} MB"
        : $"{Math.Max(1, FileSizeBytes / 1024.0):F0} KB";

    public string ModifiedLocalDisplay => ModifiedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
}

public sealed record PdfPageTextBlock(
    int Index,
    string Text,
    double XPercent,
    double YPercent,
    double WidthPercent,
    double HeightPercent,
    double FontSizePt)
{
    public string Preview => Text.Length > 72 ? Text[..72] + "…" : Text;
}

public sealed class LocalPdfStudioService
{
    private readonly IDbContextFactory<AppDbContext> _appDbFactory;
    private readonly ILocalStoragePaths _paths;
    private readonly ISessionContext _session;
    private readonly IAuditLogger _audit;

    public LocalPdfStudioService(
        IDbContextFactory<AppDbContext> appDbFactory,
        ILocalStoragePaths paths,
        ISessionContext session,
        IAuditLogger audit)
    {
        _appDbFactory = appDbFactory;
        _paths = paths;
        _session = session;
        _audit = audit;
    }

    public PdfInspectionResult InspectPdf(string pdfPath)
    {
        using PdfPigDocument doc = PdfPigDocument.Open(pdfPath);
        int count = doc.NumberOfPages;
        var sb = new StringBuilder();
        for (int i = 1; i <= Math.Min(count, 3); i++)
        {
            sb.AppendLine(doc.GetPage(i).Text);
        }

        return new PdfInspectionResult(count, sb.ToString().Trim());
    }

    public static IReadOnlyList<int> ParsePageRanges(string? rangeSpec, int maxPages)
    {
        if (maxPages <= 0)
        {
            throw new ArgumentException("Tệp PDF không có trang nào.", nameof(maxPages));
        }

        if (string.IsNullOrWhiteSpace(rangeSpec))
        {
            return Enumerable.Range(1, maxPages).ToArray();
        }

        var pages = new List<int>();
        string[] tokens = rangeSpec.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            throw new ArgumentException("Khoảng trang không hợp lệ.", nameof(rangeSpec));
        }

        foreach (string token in tokens)
        {
            int dashIdx = token.IndexOf('-');
            if (dashIdx < 0)
            {
                if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int single) ||
                    single < 1 || single > maxPages)
                {
                    throw new ArgumentException($"Số trang '{token}' nằm ngoài phạm vi 1..{maxPages}.", nameof(rangeSpec));
                }

                pages.Add(single);
            }
            else
            {
                string left = token[..dashIdx].Trim();
                string right = token[(dashIdx + 1)..].Trim();
                if (!int.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) ||
                    !int.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out int end) ||
                    start < 1 || end > maxPages || start > end)
                {
                    throw new ArgumentException($"Khoảng trang '{token}' không hợp lệ (1..{maxPages}).", nameof(rangeSpec));
                }

                for (int p = start; p <= end; p++)
                {
                    pages.Add(p);
                }
            }
        }

        return pages;
    }

    public async Task<PdfOperationResult> MergePdfsAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        if (inputPaths is null || inputPaths.Count == 0)
        {
            throw new ArgumentException("Chọn ít nhất 1 tệp PDF để gộp.", nameof(inputPaths));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using var outputDoc = new PdfDocument();

        foreach (string path in inputPaths)
        {
            using PdfDocument inputDoc = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            for (int i = 0; i < inputDoc.PageCount; i++)
            {
                outputDoc.AddPage(inputDoc.Pages[i]);
            }
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("Merge", inputPaths, outputPath, pageCount, saveToVault, string.Empty, ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> SplitPdfAsync(
        string inputPath,
        string pageRangeSpec,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        IReadOnlyList<int> selectedPages = ParsePageRanges(pageRangeSpec, inputDoc.PageCount);

        using var outputDoc = new PdfDocument();
        foreach (int pageNumber in selectedPages)
        {
            outputDoc.AddPage(inputDoc.Pages[pageNumber - 1]);
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("Split", [inputPath], outputPath, pageCount, saveToVault, $"Pages={pageRangeSpec}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> RotatePdfAsync(
        string inputPath,
        int degrees,
        string? pageRangeSpec,
        string outputPath,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        if (degrees is not (90 or 180 or 270))
        {
            throw new ArgumentException("Góc xoay phải là 90, 180 hoặc 270 độ.", nameof(degrees));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        HashSet<int> targets = ParsePageRanges(pageRangeSpec, inputDoc.PageCount).ToHashSet();

        using var outputDoc = new PdfDocument();
        for (int i = 0; i < inputDoc.PageCount; i++)
        {
            PdfPage added = outputDoc.AddPage(inputDoc.Pages[i]);
            if (targets.Contains(i + 1))
            {
                added.Rotate = (added.Rotate + degrees) % 360;
            }
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("Rotate", [inputPath], outputPath, pageCount, saveToVault, $"Deg={degrees}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> WatermarkPdfAsync(
        string inputPath,
        PdfWatermarkOptions options,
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

        string stampText = BuildWatermarkText(options);
        XColor color = ParseHexColor(options.ColorHex, options.Opacity);
        var brush = new XSolidBrush(color);
        var font = new XFont("Arial", Math.Clamp(options.FontSize, 10, 120), XFontStyleEx.Bold);

        foreach (PdfPage page in outputDoc.Pages)
        {
            using XGraphics gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            double cx = page.Width.Point / 2.0;
            double cy = page.Height.Point / 2.0;

            gfx.TranslateTransform(cx, cy);
            gfx.RotateTransform(options.AngleDegrees);

            XSize size = gfx.MeasureString(stampText, font);
            gfx.DrawString(
                stampText,
                font,
                brush,
                new XPoint(-size.Width / 2.0, size.Height / 4.0));
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("Watermark", [inputPath], outputPath, pageCount, saveToVault, stampText, ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> ConvertImagesToPdfAsync(
        IReadOnlyList<string> imagePaths,
        string outputPath,
        bool fitToA4 = true,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        if (imagePaths is null || imagePaths.Count == 0)
        {
            throw new ArgumentException("Vui lòng chọn ít nhất 1 tệp ảnh.", nameof(imagePaths));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using var doc = new PdfDocument();

        foreach (string imgPath in imagePaths)
        {
            if (!File.Exists(imgPath))
            {
                throw new FileNotFoundException("Không tìm thấy tệp ảnh.", imgPath);
            }

            PdfPage page = doc.AddPage();
            using XImage xImg = XImage.FromFile(imgPath);
            if (fitToA4)
            {
                page.Size = PdfSharp.PageSize.A4;
                double maxW = page.Width.Point - 36;
                double maxH = page.Height.Point - 36;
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

        int pageCount = doc.PageCount;
        doc.Save(outputPath);
        return await RecordOperationAsync("ImagesToPdf", imagePaths, outputPath, pageCount, saveToVault, $"Images={imagePaths.Count}", ct)
            .ConfigureAwait(false);
    }

    public async Task<PdfOperationResult> StampImageOnPdfAsync(
        string inputPdfPath,
        string imagePath,
        string outputPath,
        int pageNumber,
        double xPercent,
        double yPercent,
        double widthPercent,
        bool saveToVault = false,
        CancellationToken ct = default)
    {
        if (!File.Exists(inputPdfPath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp PDF nguồn.", inputPdfPath);
        }

        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp ảnh chữ ký / con dấu.", imagePath);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using PdfDocument inputDoc = PdfReader.Open(inputPdfPath, PdfDocumentOpenMode.Import);
        using var outputDoc = new PdfDocument();
        for (int i = 0; i < inputDoc.PageCount; i++)
        {
            outputDoc.AddPage(inputDoc.Pages[i]);
        }

        int targetIndex = Math.Clamp(pageNumber - 1, 0, Math.Max(0, outputDoc.PageCount - 1));
        PdfPage targetPage = outputDoc.Pages[targetIndex];
        using XImage stamp = XImage.FromFile(imagePath);

        double drawW = Math.Clamp(widthPercent, 3.0, 80.0) / 100.0 * targetPage.Width.Point;
        double aspect = stamp.PointWidth > 0 ? stamp.PointHeight / stamp.PointWidth : 1.0;
        double drawH = drawW * aspect;
        double drawX = Math.Clamp(xPercent, 0.0, 95.0) / 100.0 * targetPage.Width.Point;
        double drawY = Math.Clamp(yPercent, 0.0, 95.0) / 100.0 * targetPage.Height.Point;

        using (XGraphics gfx = XGraphics.FromPdfPage(targetPage, XGraphicsPdfPageOptions.Append))
        {
            gfx.DrawImage(stamp, drawX, drawY, drawW, drawH);
        }

        int pageCount = outputDoc.PageCount;
        outputDoc.Save(outputPath);
        return await RecordOperationAsync("StampImage", [inputPdfPath, imagePath], outputPath, pageCount, saveToVault, $"Page={targetIndex + 1}", ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ManagedPdfFileItem>> ListManagedPdfFilesAsync(CancellationToken ct = default)
    {
        var found = new Dictionary<string, ManagedPdfFileItem>(StringComparer.OrdinalIgnoreCase);

        await using AppDbContext db = await _appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<OfficeDocumentRecordEntity> records = await db.OfficeDocumentRecords
            .AsNoTracking()
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(150)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (OfficeDocumentRecordEntity rec in records)
        {
            if (string.IsNullOrWhiteSpace(rec.OutputVaultPath))
            {
                continue;
            }

            string candidate = Path.IsPathRooted(rec.OutputVaultPath)
                ? rec.OutputVaultPath
                : Path.Combine(_paths.VaultDirectory, rec.OutputVaultPath.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(candidate) || !candidate.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(candidate);
            if (found.ContainsKey(fullPath))
            {
                continue;
            }

            var fi = new FileInfo(fullPath);
            int pages = rec.PageCount > 0 ? rec.PageCount : TryReadPageCountSafe(fullPath);
            string tag = fullPath.StartsWith(_paths.VaultDirectory, StringComparison.OrdinalIgnoreCase) ? "Vault / Lịch sử" : "Lịch sử xử lý";
            found[fullPath] = new ManagedPdfFileItem(
                fullPath,
                fi.Name,
                pages,
                fi.Length,
                tag,
                new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero),
                rec.Operation);
        }

        string[] vaultDirs =
        [
            Path.Combine(_paths.VaultDirectory, "Office"),
            Path.Combine(_paths.VaultDirectory, "SharedDocs"),
            Path.Combine(_paths.VaultDirectory, "Legal")
        ];

        foreach (string dir in vaultDirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            string tag = $"Vault/{Path.GetFileName(dir)}";
            foreach (string file in Directory.EnumerateFiles(dir, "*.pdf", SearchOption.AllDirectories))
            {
                string fullPath = Path.GetFullPath(file);
                if (found.ContainsKey(fullPath))
                {
                    continue;
                }

                var fi = new FileInfo(fullPath);
                found[fullPath] = new ManagedPdfFileItem(
                    fullPath,
                    fi.Name,
                    TryReadPageCountSafe(fullPath),
                    fi.Length,
                    tag,
                    new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero),
                    "Lưu trữ");
            }
        }

        return found.Values
            .OrderByDescending(x => x.ModifiedAtUtc)
            .ToArray();
    }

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
                // Ignore temp cleanup contention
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

    private static int TryReadPageCountSafe(string pdfPath)
    {
        try
        {
            using PdfPigDocument doc = PdfPigDocument.Open(pdfPath);
            return doc.NumberOfPages;
        }
        catch
        {
            return 0;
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

    private string BuildWatermarkText(PdfWatermarkOptions options)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(options.Text))
        {
            parts.Add(options.Text.Trim());
        }

        if (options.IncludeUsername && !string.IsNullOrWhiteSpace(_session.Username))
        {
            parts.Add(_session.Username);
        }

        if (options.IncludeTimestamp)
        {
            parts.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        }

        return parts.Count == 0 ? "CONFIDENTIAL" : string.Join(" • ", parts);
    }

    private static XColor ParseHexColor(string hex, double opacity)
    {
        byte alpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(opacity, 0.05, 1.0) * 255), 10, 255);
        string clean = (hex ?? "#B00020").Trim().TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return XColor.FromArgb(alpha, r, g, b);
        }

        return XColor.FromArgb(alpha, 176, 0, 32);
    }

    private async Task<PdfOperationResult> RecordOperationAsync(
        string operation,
        IReadOnlyList<string> sources,
        string outputPath,
        int pageCount,
        bool saveToVault,
        string notes,
        CancellationToken ct)
    {
        byte[] outBytes = await File.ReadAllBytesAsync(outputPath, ct).ConfigureAwait(false);
        string shaHex = Convert.ToHexString(SHA256.HashData(outBytes)).ToLowerInvariant();

        string? vaultRel = null;
        if (saveToVault)
        {
            string monthDir = DateTime.UtcNow.ToString("yyyyMM");
            vaultRel = $"Office/{monthDir}/{Path.GetFileNameWithoutExtension(outputPath)}_{shaHex[..8]}.pdf";
            string vaultFull = Path.Combine(_paths.VaultDirectory, vaultRel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(vaultFull)!);
            await File.WriteAllBytesAsync(vaultFull, outBytes, ct).ConfigureAwait(false);
        }

        await using AppDbContext db = await _appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.OfficeDocumentRecords.Add(new OfficeDocumentRecordEntity
        {
            Id = Guid.NewGuid(),
            Operation = operation,
            SourceFilesJson = JsonSerializer.Serialize(sources.Select(Path.GetFileName)),
            OutputVaultPath = vaultRel ?? outputPath,
            OutputSha256 = shaHex,
            PageCount = pageCount,
            Notes = notes,
            CreatedByUsername = string.IsNullOrWhiteSpace(_session.Username) ? "system" : _session.Username,
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        await _audit.LogAsync(
            $"OFFICE_PDF_{operation.ToUpperInvariant()}",
            ModuleIds.OfficePdfStudio,
            Path.GetFileName(outputPath),
            $"Pages={pageCount};Vault={vaultRel ?? "local"};Sha={shaHex[..12]}",
            "Info",
            ct).ConfigureAwait(false);

        return new PdfOperationResult(outputPath, vaultRel, shaHex, pageCount);
    }
}
