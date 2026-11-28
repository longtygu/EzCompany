using System.IO;
using EzCompany.Core.Abstractions;
using EzCompany.Core.Data;
using EzCompany.Modules.Legal;
using EzCompany.Modules.Office;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using Xunit;

namespace EzCompany.Tests;

public sealed class Milestone12DocumentStudiosTests : IAsyncLifetime
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "EzCompanyTests_M12_" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempRoot);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Ignore transient file lock cleanup in temp dir
            }
        }

        return Task.CompletedTask;
    }

    [Fact]
    public void ContractDiffService_CompareForStudio_ClassifiesMatchedDifferentAndMissingRows()
    {
        var diffService = new ContractDiffService(new DocxTextExtractor());
        string template = string.Join("\n",
        [
            "HỢP ĐỒNG CUNG CẤP DỊCH VỤ",
            "Điều 1: Giá trị hợp đồng là 100.000.000 VNĐ.",
            "Điều 2: Thời hạn thanh toán trong vòng 15 ngày.",
            "Điều 3: Điều khoản bảo mật thông tin tuyệt đối."
        ]);

        string candidate = string.Join("\n",
        [
            "HỢP ĐỒNG CUNG CẤP DỊCH VỤ",
            "Điều 1: Giá trị hợp đồng là 120.000.000 VNĐ.",
            "Điều 2: Thời hạn thanh toán trong vòng 15 ngày.",
            "Điều 4: Bổ sung phạt chậm tiến độ 2%."
        ]);

        ContractStudioDiffResult result = diffService.CompareForStudio(template, candidate);

        Assert.Equal(2, result.MatchedCount); // Title + Điều 2
        Assert.True(result.DifferentCount >= 1); // Điều 1 changed amount
        Assert.Contains(result.Rows, r => r.Status == ContractCompareStatus.Matched && r.LeftText.Contains("HỢP ĐỒNG"));
        Assert.Contains(result.Rows, r =>
            r.Status == ContractCompareStatus.Different &&
            r.LeftText.Contains("100.000.000") &&
            r.RightText.Contains("120.000.000") &&
            r.RightSegments.Any(s => s.IsEmphasized));
        Assert.NotEmpty(result.ChangeIndices);
    }

    [Fact]
    public void ContractDiffService_CompareForStudio_FlagsMissingInLeftAndMissingInRightAsYellow()
    {
        var diffService = new ContractDiffService(new DocxTextExtractor());
        string left = "Dòng 1 chung\nDòng chỉ có bên Mẫu\nDòng 3 chung";
        string right = "Dòng 1 chung\nDòng 3 chung\nDòng mới thêm bên Phải";

        ContractStudioDiffResult result = diffService.CompareForStudio(left, right);

        Assert.Contains(result.Rows, r => r.Status == ContractCompareStatus.MissingInRight && r.LeftText == "Dòng chỉ có bên Mẫu");
        Assert.Contains(result.Rows, r => r.Status == ContractCompareStatus.MissingInLeft && r.RightText == "Dòng mới thêm bên Phải");
        Assert.Equal(2, result.MissingCount);
    }

    [Fact]
    public async Task UniversalContractDocumentService_LoadsAndSavesAllDocumentTypesAndPdf()
    {
        var renderer = new PdfPageRendererService();
        var ocr = new VietnameseOcrService(renderer);
        var docService = new UniversalContractDocumentService(new DocxTextExtractor(), ocr);

        string sample = "CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM\nĐiều 1: Phạm vi hợp đồng kinh tế\nĐiều 2: Thanh toán chuyển khoản";

        string txtPath = Path.Combine(_tempRoot, "contract.txt");
        string docxPath = Path.Combine(_tempRoot, "contract.docx");
        string pdfPath = Path.Combine(_tempRoot, "contract.pdf");
        string htmlPath = Path.Combine(_tempRoot, "contract.html");
        string rtfPath = Path.Combine(_tempRoot, "contract.rtf");

        await docService.SaveDocumentAsync(txtPath, sample);
        await docService.SaveDocumentAsync(docxPath, sample);
        await docService.SaveDocumentAsync(pdfPath, sample);
        await File.WriteAllTextAsync(htmlPath, "<html><body><h1>CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM</h1><p>Điều 1: Hợp đồng</p></body></html>");
        await File.WriteAllTextAsync(rtfPath, @"{\rtf1\ansi\deff0 Hop dong kinh te\par Dieu 1: Thanh toan}");

        ExtractedContractDocument txtDoc = await docService.LoadDocumentAsync(txtPath);
        ExtractedContractDocument docxDoc = await docService.LoadDocumentAsync(docxPath);
        ExtractedContractDocument pdfDoc = await docService.LoadDocumentAsync(pdfPath);
        ExtractedContractDocument htmlDoc = await docService.LoadDocumentAsync(htmlPath);
        ExtractedContractDocument rtfDoc = await docService.LoadDocumentAsync(rtfPath);

        Assert.Contains("VIỆT NAM", txtDoc.JoinedText);
        Assert.Contains("Phạm vi hợp đồng kinh tế", docxDoc.JoinedText);
        Assert.Contains("Phạm vi hợp đồng kinh tế", pdfDoc.JoinedText);
        Assert.Contains("Hợp đồng", htmlDoc.JoinedText);
        Assert.Contains("Thanh toan", rtfDoc.JoinedText);
    }

    [Fact]
    public async Task VietnameseOcrService_And_PdfPageRenderer_RecognizesVietnameseTextFromScannedPdf()
    {
        var renderer = new PdfPageRendererService();
        var ocr = new VietnameseOcrService(renderer);

        Assert.True(ocr.HasVietnameseModel, $"Expected vie.traineddata in {ocr.TessDataDirectory}");

        string pdfPath = Path.Combine(_tempRoot, "vietnamese_scan_test.pdf");
        VietnameseOcrService.ExportTextToPdf(
            pdfPath,
            "CONG HOA XA HOI CHU NGHIA VIET NAM\nHỢP ĐỒNG LAO ĐỘNG CHÍNH THỨC\nCông ty Cổ phần Ez Company Việt Nam",
            "Vietnamese OCR Test");

        byte[] renderedPng = renderer.RenderPageToPngBytes(pdfPath, pageNumberOneBased: 1, dpi: 200);
        Assert.True(renderedPng.Length > 1000);

        OcrPageResult ocrResult = await ocr.ExtractPdfPageAsync(pdfPath, pageNumberOneBased: 1, forceOcr: true);
        Assert.Equal("OcrVietnamese", ocrResult.Source);
        Assert.True(ocrResult.ConfidencePercent > 25.0, $"Unexpected low OCR confidence: {ocrResult.ConfidencePercent}");
        Assert.Contains("Ez Company", ocrResult.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DocumentPerspectiveService_AutoDetectsSkewedPaperAndWarpsToStandardA4()
    {
        var svc = new DocumentPerspectiveService();

        // Synthesize a 900x1200 dark desktop background with a tilted white A4 sheet inside
        byte[] skewedPhotoPng;
        using (var bmp = new SKBitmap(900, 1200, SKColorType.Bgra8888, SKAlphaType.Premul))
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(28, 32, 38));

            using var paperPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var pathBuilder = new SKPathBuilder();
            pathBuilder.MoveTo(140, 130);
            pathBuilder.LineTo(770, 180);
            pathBuilder.LineTo(740, 1080);
            pathBuilder.LineTo(110, 1030);
            pathBuilder.Close();
            using SKPath path = pathBuilder.Detach();
            canvas.DrawPath(path, paperPaint);

            using var linePaint = new SKPaint { Color = new SKColor(30, 30, 30), StrokeWidth = 5, IsAntialias = true };
            for (int y = 260; y <= 900; y += 80)
            {
                canvas.DrawLine(200, y, 680, y + 25, linePaint);
            }

            using SKImage img = SKImage.FromBitmap(bmp);
            using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
            skewedPhotoPng = data.ToArray();
        }

        DocumentQuad detected = svc.AutoDetectDocumentQuad(skewedPhotoPng);
        Assert.InRange(detected.TopLeft.X, 0.05, 0.30);
        Assert.InRange(detected.TopRight.X, 0.70, 0.95);
        Assert.InRange(detected.BottomRight.Y, 0.75, 0.98);

        double skewAngle = svc.DetectSkewAngleDegrees(skewedPhotoPng);
        Assert.InRange(skewAngle, -15.0, 15.0);

        byte[] warpedA4Png = svc.WarpQuadToStandardA4(skewedPhotoPng, detected, landscape: false, fineRotateDegrees: 0, enhanceScan: true, dpi: 150);
        using SKBitmap? a4Bmp = SKBitmap.Decode(warpedA4Png);
        Assert.NotNull(a4Bmp);
        Assert.Equal(1240, a4Bmp!.Width);
        Assert.Equal(1754, a4Bmp.Height);

        // Corners of warped A4 should now be white paper instead of dark desk background
        SKColor sampleCorner = a4Bmp.GetPixel(40, 40);
        Assert.True(sampleCorner.Red > 190 && sampleCorner.Green > 190 && sampleCorner.Blue > 190);
    }

    [Fact]
    public async Task LocalPdfStudioService_EditorOperations_WorkEndToEndAndListHistory()
    {
        var dbFactory = await CreateDbFactoryAsync();
        var paths = new LocalStoragePaths("m12test", _tempRoot);
        paths.EnsureDirectoriesExist();
        var session = new SessionContext(paths);
        session.SetCompanyContext(Guid.NewGuid(), "Ez Company", "0101234567", isDirectorNode: true);
        session.SetAuthenticatedUser(Guid.NewGuid(), "tester", "Tester", CompanyRoles.Director);
        var audit = new TestAuditLogger();
        var pdfService = new LocalPdfStudioService(dbFactory, paths, session, audit);

        string createdPath = Path.Combine(_tempRoot, "doc_base.pdf");
        PdfOperationResult created = await pdfService.CreatePdfAsync(
            createdPath,
            "Hợp đồng dịch vụ Ez Company\nĐiều 1: Giá trị thanh toán ban đầu",
            "A4Portrait",
            saveToVault: true);
        Assert.Equal(1, created.PageCount);

        IReadOnlyList<PdfPageTextBlock> blocks = pdfService.ExtractPageTextBlocks(createdPath, 1);
        Assert.NotEmpty(blocks);

        string editedTextPath = Path.Combine(_tempRoot, "doc_edited.pdf");
        await pdfService.ReplaceTextRegionOnPdfAsync(
            createdPath, 1,
            blocks[0].XPercent, blocks[0].YPercent, blocks[0].WidthPercent, blocks[0].HeightPercent,
            "Hợp đồng dịch vụ Ez Company (Đã sửa)", 12, bold: true, "#111827", "#FFFFFF",
            editedTextPath);

        string insertedTextPath = Path.Combine(_tempRoot, "doc_inserted.pdf");
        await pdfService.InsertTextOnPdfAsync(
            editedTextPath, 1, "Ghi chú mới từ trình chỉnh sửa PDF", 15, 65, 13, bold: false, "#B00020", insertedTextPath);

        string twoPagePath = Path.Combine(_tempRoot, "doc_2pages.pdf");
        PdfOperationResult blankAdded = await pdfService.InsertBlankPageAsync(insertedTextPath, 2, "A4Portrait", twoPagePath);
        Assert.Equal(2, blankAdded.PageCount);

        string reorderedPath = Path.Combine(_tempRoot, "doc_reordered.pdf");
        PdfOperationResult reordered = await pdfService.ReorderPagesAsync(twoPagePath, [2, 1], reorderedPath);
        Assert.Equal(2, reordered.PageCount);

        string deletedPath = Path.Combine(_tempRoot, "doc_deleted.pdf");
        PdfOperationResult deleted = await pdfService.DeletePagesAsync(reorderedPath, [1], deletedPath);
        Assert.Equal(1, deleted.PageCount);

        string standardizedPath = Path.Combine(_tempRoot, "doc_std_a4.pdf");
        PdfOperationResult std = await pdfService.StandardizePageFormatAsync(deletedPath, "A4Landscape", null, standardizedPath, saveToVault: true);
        Assert.Equal(1, std.PageCount);

        IReadOnlyList<ManagedPdfFileItem> managed = await pdfService.ListManagedPdfFilesAsync();
        Assert.NotEmpty(managed);
        Assert.Contains(managed, m => m.FileName.Contains("doc_std_a4", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<IDbContextFactory<AppDbContext>> CreateDbFactoryAsync()
    {
        string dbPath = Path.Combine(_tempRoot, "m12_test.db");
        DbContextOptions<AppDbContext> opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

        var factory = new SimpleDbContextFactory(opts);
        await using AppDbContext db = factory.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        return factory;
    }

    private sealed class SimpleDbContextFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }

    private sealed class TestAuditLogger : IAuditLogger
    {
        public Task LogAsync(
            string action,
            string moduleId,
            string? targetEntity = null,
            string? detailsJson = null,
            string severity = "Info",
            CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<AuditEntryDto>> GetRecentAsync(int limit = 200, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AuditEntryDto>>([]);
    }
}
