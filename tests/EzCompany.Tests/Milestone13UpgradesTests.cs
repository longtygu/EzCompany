using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using EzCompany.App.Controls;
using EzCompany.App.Services;
using EzCompany.Core.Abstractions;
using EzCompany.Core.Crypto;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using EzCompany.Core.LanAgent;
using EzCompany.Core.LanAgent.Collaboration;
using EzCompany.Core.LanAgent.Models;
using EzCompany.Core.LanAgent.Pairing;
using EzCompany.Core.LanAgent.Security;
using EzCompany.Core.Ui;
using EzCompany.Modules.Legal;
using EzCompany.Modules.Office;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;
using Xunit;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace EzCompany.Tests;

public sealed class Milestone13UpgradesTests : IAsyncLifetime
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "EzCompanyTests_M13_" + Guid.NewGuid().ToString("N"));
    private readonly List<IAsyncDisposable> _disposables = [];

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempRoot);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (IAsyncDisposable d in _disposables)
        {
            await d.DisposeAsync();
        }

        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public async Task ForgedPeerWithoutRootSignedDeviceCert_IsRejectedWith401_WhilePairedPeerSucceeds()
    {
        (ServiceProvider dirSp, _, string dirEndpoint) = await StartNodeAsync("dir_cert", isDirector: true);
        (ServiceProvider empSp, _, string empEndpoint) = await StartNodeAsync("emp_cert", isDirector: false);
        await PairNodesAsync(dirSp, dirEndpoint, empSp, "Nhân viên Cert", "empcert", "Pass123!", CompanyRoles.Staff);

        var empPaths = empSp.GetRequiredService<ILocalStoragePaths>();
        var empKeyStore = empSp.GetRequiredService<LocalKeyStore>();
        var empSession = empSp.GetRequiredService<ISessionContext>();
        var ed25519 = empSp.GetRequiredService<Ed25519Service>();
        var deviceSigner = new DeviceRequestSigner(ed25519);

        byte[] empPriv = empKeyStore.LoadDevicePrivateKey()!;
        byte[] empPub = empKeyStore.LoadDevicePublicKey()!;
        byte[] syncBody = "{}"u8.ToArray();

        using var http = new HttpClient();

        // 1) Stolen/forged peer signing with device key WITHOUT X-Ez-Device-Cert -> 401
        using (var noCertReq = new HttpRequestMessage(HttpMethod.Post, $"{dirEndpoint}/api/v1/chat/sync"))
        {
            noCertReq.Content = new ByteArrayContent(syncBody);
            noCertReq.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            deviceSigner.SignHttpRequest(
                noCertReq,
                syncBody,
                empPriv,
                empPub,
                empSession.CompanyId,
                empPaths.MachineId,
                signedPolicyLicenseJson: null);

            using HttpResponseMessage noCertResp = await http.SendAsync(noCertReq);
            Assert.Equal(HttpStatusCode.Unauthorized, noCertResp.StatusCode);
        }

        // 2) Forged X-Ez-Device-Cert signed by a rogue Root key -> 401
        (byte[] roguePriv, _) = ed25519.GenerateKeyPair();
        var policyEngine = empSp.GetRequiredService<PolicyEngine>();
        var fakePayload = new PolicyPayload(
            empSession.CompanyId,
            empPaths.MachineId,
            Convert.ToBase64String(empPub),
            string.Empty,
            Guid.NewGuid(),
            "empcert",
            "Forged",
            CompanyRoles.Staff,
            [ModuleIds.OfficePdfStudio],
            [],
            999,
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(30),
            "stable",
            "99.0.0",
            "Rogue");
        string forgedCert = policyEngine.SerializeDocument(policyEngine.IssueSignedPolicy(fakePayload, roguePriv));

        using (var forgedCertReq = new HttpRequestMessage(HttpMethod.Post, $"{dirEndpoint}/api/v1/chat/sync"))
        {
            forgedCertReq.Content = new ByteArrayContent(syncBody);
            forgedCertReq.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            deviceSigner.SignHttpRequest(
                forgedCertReq,
                syncBody,
                empPriv,
                empPub,
                empSession.CompanyId,
                empPaths.MachineId,
                signedPolicyLicenseJson: forgedCert);

            using HttpResponseMessage forgedResp = await http.SendAsync(forgedCertReq);
            Assert.Equal(HttpStatusCode.Unauthorized, forgedResp.StatusCode);
        }

        // 3) Valid paired peer with genuine Root-signed policy.lic succeeds (200 OK)
        string? realCert = empKeyStore.LoadPolicyLicenseJson();
        Assert.False(string.IsNullOrWhiteSpace(realCert));
        var validDto = new ChatSyncEnvelopeDto(
            Guid.NewGuid(),
            empSession.CompanyId,
            "Group",
            "Test Cert",
            "[]",
            "[]",
            null,
            null,
            Guid.NewGuid(),
            empPaths.MachineId,
            "empcert",
            "Nhân viên Cert",
            "Ping X-Ez-Device-Cert",
            null,
            null,
            null,
            0L,
            null,
            DateTimeOffset.UtcNow,
            realCert);
        byte[] validSyncBody = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(validDto);
        using (var validReq = new HttpRequestMessage(HttpMethod.Post, $"{dirEndpoint}/api/v1/chat/sync"))
        {
            validReq.Content = new ByteArrayContent(validSyncBody);
            validReq.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            deviceSigner.SignHttpRequest(
                validReq,
                validSyncBody,
                empPriv,
                empPub,
                empSession.CompanyId,
                empPaths.MachineId,
                signedPolicyLicenseJson: realCert);

            using HttpResponseMessage okResp = await http.SendAsync(validReq);
            Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        }

        // Verify reverse endpoint on employee host works too via LanCollaborationClient
        int pulled = await dirSp.GetRequiredService<LanCollaborationClient>()
            .PullChatHistoryFromPeerAsync(empEndpoint, DateTimeOffset.UtcNow.AddMinutes(-10));
        Assert.True(pulled >= 0);
    }

    [Fact]
    public async Task LanTransportCipher_EncryptDecrypt_RoundTrip_DetectsTampering_AndWorksLiveOverLanHost()
    {
        var cipher = new LanTransportCipher(new AesGcmService());
        Guid companyId = Guid.NewGuid();
        byte[] rootPub = RandomNumberGenerator.GetBytes(Ed25519Service.KeySizeBytes);
        byte[] transitKey = LanTransportCipher.DeriveCompanyTransitKey(companyId, rootPub);
        byte[] plaintext = Encoding.UTF8.GetBytes("""{"title":"Mật","amount":123456}""");

        AesGcmEnvelope env = cipher.EncryptPayload(transitKey, plaintext, "POST", "/api/v1/notices", companyId);
        byte[] decrypted = cipher.DecryptPayload(
            transitKey,
            env.Ciphertext,
            Convert.ToBase64String(env.Nonce),
            Convert.ToBase64String(env.Tag),
            "POST",
            "/api/v1/notices",
            companyId);
        Assert.Equal(plaintext, decrypted);

        // Tamper 1 ciphertext byte -> AuthenticationTagMismatchException
        byte[] tampered = env.Ciphertext.ToArray();
        tampered[0] ^= 0xFF;
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            cipher.DecryptPayload(
                transitKey,
                tampered,
                Convert.ToBase64String(env.Nonce),
                Convert.ToBase64String(env.Tag),
                "POST",
                "/api/v1/notices",
                companyId));

        // Live end-to-end encrypted request + response over LanAgentHost
        (ServiceProvider dirSp, _, string dirEndpoint) = await StartNodeAsync("dir_enc", isDirector: true);
        (ServiceProvider empSp, _, string empEndpoint) = await StartNodeAsync("emp_enc", isDirector: false);
        await PairNodesAsync(dirSp, dirEndpoint, empSp, "Nhân viên Enc", "empenc", "Pass123!", CompanyRoles.Staff);

        var directorClient = dirSp.GetRequiredService<DirectorLanClient>();
        await directorClient.SendNoticeAsync(empEndpoint, "Kiểm tra mã hóa", "Thông điệp AES-256-GCM");
        WorkstationHealthDto health = await directorClient.GetHealthAsync(empEndpoint);
        Assert.Equal(empSp.GetRequiredService<ILocalStoragePaths>().MachineId, health.MachineId);
    }

    [Fact]
    public async Task LanRateLimitMiddleware_ExceedingWindowLimit_Returns429WithRetryAfter()
    {
        var middleware = new LanRateLimitMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            },
            new LanAgentOptions { BindLoopbackOnly = false },
            pairingMaxPerMinute: 2,
            apiMaxPerMinute: 3,
            bypassLoopbackOverride: false);

        var audit = new StubAuditLogger();
        TimeProvider tp = TimeProvider.System;

        for (int i = 0; i < 3; i++)
        {
            var ctx = new DefaultHttpContext();
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.42");
            ctx.Request.Path = "/api/v1/health";
            await middleware.InvokeAsync(ctx, audit, tp);
            Assert.Equal(StatusCodes.Status200OK, ctx.Response.StatusCode);
        }

        var blockedCtx = new DefaultHttpContext();
        blockedCtx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.42");
        blockedCtx.Request.Path = "/api/v1/health";
        await middleware.InvokeAsync(blockedCtx, audit, tp);
        Assert.Equal(StatusCodes.Status429TooManyRequests, blockedCtx.Response.StatusCode);
        Assert.Equal("60", blockedCtx.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task AuditLogRetentionService_PruneAsync_RemovesExpiredAndExcessRows()
    {
        var paths = new LocalStoragePaths("audit_prune", _tempRoot);
        var services = new ServiceCollection();
        services.AddSingleton<ILocalStoragePaths>(paths);
        services.AddSingleton<IEventBus, InMemoryEventBus>();
        services.AddSingleton<ISessionContext, SessionContext>();
        services.AddEzCrypto();
        services.AddEzData(paths);

        using ServiceProvider sp = services.BuildServiceProvider();
        var dbFactory = sp.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();

            for (int i = 0; i < 3; i++)
            {
                db.AuditLogs.Add(new AuditLogEntity
                {
                    Id = Guid.NewGuid(),
                    TimestampUtc = DateTimeOffset.UtcNow.AddDays(-200 - i),
                    MachineId = paths.MachineId,
                    Username = "tester",
                    ModuleId = "core.test",
                    Action = $"EXPIRED_{i}",
                    Severity = "Info"
                });
            }

            for (int i = 0; i < 8; i++)
            {
                db.AuditLogs.Add(new AuditLogEntity
                {
                    Id = Guid.NewGuid(),
                    TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-i),
                    MachineId = paths.MachineId,
                    Username = "tester",
                    ModuleId = "core.test",
                    Action = $"RECENT_{i}",
                    Severity = "Info"
                });
            }

            await db.SaveChangesAsync();
        }

        var retention = sp.GetRequiredService<AuditLogRetentionService>();
        int deleted = await retention.PruneAsync(maxAgeDays: 90, maxRows: 5);
        Assert.Equal(6, deleted);

        await using AppDbContext verifyDb = await dbFactory.CreateDbContextAsync();
        List<AuditLogEntity> remaining = await verifyDb.AuditLogs.OrderByDescending(x => x.TimestampUtc).ToListAsync();
        Assert.Equal(5, remaining.Count);
        Assert.DoesNotContain(remaining, x => x.Action.StartsWith("EXPIRED_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ContractReportExporter_ExportTrackChangesDocxAsync_PreservesOriginalAndEmitsRevisions()
    {
        string origDocx = Path.Combine(_tempRoot, "contract_orig.docx");
        string trackDocx = Path.Combine(_tempRoot, "contract_tracked.docx");

        using (WordprocessingDocument doc = WordprocessingDocument.Create(origDocx, WordprocessingDocumentType.Document))
        {
            MainDocumentPart mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document(new Body(
                new Paragraph(
                    new Run(
                        new RunProperties(new Bold()),
                        new Text("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM"))),
                new Paragraph(new Run(new Text("Điều 1: Giá trị hợp đồng là 100 triệu đồng.")))));
            mainPart.Document.Save();
        }

        var paths = new LocalStoragePaths("legal_track", _tempRoot);
        var services = new ServiceCollection();
        services.AddSingleton<ILocalStoragePaths>(paths);
        services.AddSingleton<IEventBus, InMemoryEventBus>();
        services.AddSingleton<ISessionContext, SessionContext>();
        services.AddEzCrypto();
        services.AddEzData(paths);
        using ServiceProvider sp = services.BuildServiceProvider();

        var diffService = new ContractDiffService(new DocxTextExtractor());
        var exporter = new ContractReportExporter(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            paths,
            sp.GetRequiredService<ISessionContext>(),
            new StubAuditLogger(),
            diffService);

        await exporter.ExportTrackChangesDocxAsync(
            origDocx,
            trackDocx,
            "Điều 1: Giá trị hợp đồng là 100 triệu đồng.",
            "Điều 1: Giá trị hợp đồng là 120 triệu đồng.",
            author: "Pháp chế Test");

        Assert.True(File.Exists(trackDocx));
        using WordprocessingDocument verifyDoc = WordprocessingDocument.Open(trackDocx, false);
        Body body = verifyDoc.MainDocumentPart!.Document!.Body!;
        Assert.True(body.Descendants<DeletedRun>().Any());
        Assert.True(body.Descendants<InsertedRun>().Any());
        Assert.Contains(body.Descendants<Bold>(), _ => true);
    }

    [Fact]
    public async Task ContractTemplateLibraryService_SaveListDelete_RoundTrip()
    {
        var paths = new LocalStoragePaths("tpl_lib", _tempRoot);
        var svc = new ContractTemplateLibraryService(paths);

        ContractTemplateItem saved = await svc.SaveTemplateFromTextAsync(
            "HĐ Dịch Vụ Chuẩn",
            "Điều 1: Phạm vi công việc\nĐiều 2: Thanh toán",
            ".docx");

        Assert.True(File.Exists(saved.FilePath));
        IReadOnlyList<ContractTemplateItem> listed = svc.ListTemplates();
        ContractTemplateItem found = Assert.Single(listed);
        Assert.Equal("HĐ Dịch Vụ Chuẩn", found.Name);

        bool deleted = svc.DeleteTemplate(found.FilePath);
        Assert.True(deleted);
        Assert.Empty(svc.ListTemplates());
    }

    [Fact]
    public async Task LocalPdfStudioService_ExportSearchablePdfAsync_EmbedsExtractableText()
    {
        var paths = new LocalStoragePaths("searchable_pdf", _tempRoot);
        var services = new ServiceCollection();
        services.AddSingleton<ILocalStoragePaths>(paths);
        services.AddSingleton<IEventBus, InMemoryEventBus>();
        services.AddSingleton<ISessionContext, SessionContext>();
        services.AddEzCrypto();
        services.AddEzData(paths);
        using ServiceProvider sp = services.BuildServiceProvider();

        await using (AppDbContext db = await sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
        }

        var renderer = new PdfPageRendererService();
        var ocr = new VietnameseOcrService(renderer);
        Assert.True(ocr.HasVietnameseModel);

        // Render high-contrast text ONLY as a raster image inside an image-only PDF (zero text layer initially)
        string scanImgPath = Path.Combine(_tempRoot, "scan_source.png");
        using (var surface = SKSurface.Create(new SKImageInfo(1240, 420, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            using var typeface = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold);
            using var font = new SKFont(typeface, 54);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            canvas.DrawText("HOP DONG CUNG CAP DICH VU", 60, 140, SKTextAlign.Left, font, paint);
            canvas.DrawText("EZ COMPANY CONTRACT 2026", 60, 240, SKTextAlign.Left, font, paint);
            using SKImage img = surface.Snapshot();
            using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(scanImgPath, data.ToArray());
        }

        string scanPdfPath = Path.Combine(_tempRoot, "scan_only.pdf");
        string searchableOutPath = Path.Combine(_tempRoot, "searchable_out.pdf");

        WindowsPdfFontResolver.EnsureInitialized();
        using (var imgDoc = new PdfDocument())
        {
            PdfPage page = imgDoc.AddPage();
            page.Width = XUnit.FromPoint(595);
            page.Height = XUnit.FromPoint(210);
            using XGraphics gfx = XGraphics.FromPdfPage(page);
            using XImage xImg = XImage.FromFile(scanImgPath);
            gfx.DrawImage(xImg, 0, 0, page.Width.Point, page.Height.Point);
            imgDoc.Save(scanPdfPath);
        }

        using (PdfPigDocument beforePig = PdfPigDocument.Open(scanPdfPath))
        {
            Assert.True(string.IsNullOrWhiteSpace(beforePig.GetPage(1).Text));
        }

        var studio = new LocalPdfStudioService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            paths,
            sp.GetRequiredService<ISessionContext>(),
            sp.GetRequiredService<IAuditLogger>());

        PdfOperationResult result = await studio.ExportSearchablePdfAsync(
            scanPdfPath,
            searchableOutPath,
            ocr,
            renderer,
            languages: "vie+eng",
            saveToVault: false);

        Assert.True(File.Exists(result.OutputPath));
        using PdfPigDocument afterPig = PdfPigDocument.Open(searchableOutPath);
        string extracted = afterPig.GetPage(1).Text;
        Assert.False(string.IsNullOrWhiteSpace(extracted));
        Assert.Contains("CONTRACT", extracted, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DocumentPerspectiveService_RemoveWhiteBackgroundToTransparentPng_ClearsWhiteAndKeepsRedSeal()
    {
        byte[] inputPng;
        using (var bmp = new SKBitmap(40, 40, SKColorType.Bgra8888, SKAlphaType.Unpremul))
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var redPaint = new SKPaint { Color = new SKColor(220, 20, 20, 255) };
            canvas.DrawRect(12, 12, 16, 16, redPaint);
            using SKImage img = SKImage.FromBitmap(bmp);
            using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
            inputPng = data.ToArray();
        }

        var svc = new DocumentPerspectiveService();
        byte[] outputPng = svc.RemoveWhiteBackgroundToTransparentPng(inputPng);

        using SKBitmap? decoded = SKBitmap.Decode(outputPng);
        Assert.NotNull(decoded);
        Assert.Equal(0, decoded.GetPixel(0, 0).Alpha);
        SKColor center = decoded.GetPixel(20, 20);
        Assert.Equal(255, center.Alpha);
        Assert.True(center.Red > 180);
    }

    [Fact]
    public async Task GlobalQuickSearchService_SearchAsync_FindsModulesAndMultiEntityRecords()
    {
        var paths = new LocalStoragePaths("quick_search", _tempRoot);
        var services = new ServiceCollection();
        services.AddSingleton<ILocalStoragePaths>(paths);
        services.AddSingleton<IEventBus, InMemoryEventBus>();
        services.AddSingleton<ISessionContext, SessionContext>();
        services.AddEzCrypto();
        services.AddEzData(paths);
        using ServiceProvider sp = services.BuildServiceProvider();

        Guid companyId = Guid.NewGuid();
        var session = sp.GetRequiredService<ISessionContext>();
        session.SetCompanyContext(companyId, "Ez Search Corp", "0318889999", isDirectorNode: true);
        session.SetAuthenticatedUser(Guid.NewGuid(), "director", "Giám đốc", CompanyRoles.Director);

        var permissions = new PermissionService(sp.GetRequiredService<IEventBus>());
        permissions.ApplyPolicySnapshot(new PolicySnapshot(
            companyId,
            paths.MachineId,
            "pub",
            "enc",
            session.UserId,
            "director",
            "Giám đốc",
            CompanyRoles.Director,
            ModuleIds.All,
            [],
            1,
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(30),
            "stable",
            "99.0.0",
            "Root"));

        var dbFactory = sp.GetRequiredService<IDbContextFactory<AppDbContext>>();
        Guid chatConvId = Guid.NewGuid();
        await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();

            db.EmployeeProfiles.Add(new EmployeeProfileEntity
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                EmployeeCode = "NV099",
                FullName = "Nguyễn Văn Tùng",
                Department = "Pháp chế",
                PositionTitle = "Trưởng phòng",
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            db.ContractRecords.Add(new ContractRecordEntity
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                ContractNumber = "HD-99/2026",
                Title = "Hợp đồng Nguyên tắc Phần mềm",
                CounterpartyName = "Đối tác Alpha",
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            db.AccountingInvoices.Add(new AccountingInvoiceEntity
            {
                Id = Guid.NewGuid(),
                InvoiceSeries = "1C26T",
                InvoiceNumber = "000888",
                IssueDate = DateTimeOffset.UtcNow,
                SellerTaxCode = "0101234567",
                SellerName = "Công ty Phần mềm Việt",
                BuyerTaxCodeOrCccd = "0318889999",
                BuyerName = "Ez Search Corp",
                TotalAmount = 25_000_000m,
                ImportedAtUtc = DateTimeOffset.UtcNow
            });
            db.WorkTasks.Add(new WorkTaskEntity
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                Title = "Kiểm tra nghiệm thu quý IV",
                AssigneeFullName = "Nguyễn Văn Tùng",
                Status = "InProgress",
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            db.SharedDocuments.Add(new SharedDocumentEntity
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                Title = "Quy chế bảo mật nội bộ",
                FileName = "quy-che-bao-mat.pdf",
                Category = "Policy",
                UploadedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            db.ChatConversations.Add(new ChatConversationEntity
            {
                Id = chatConvId,
                CompanyId = companyId,
                ConversationType = "Group",
                Name = "Nhóm Ban Điều Hành",
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var search = new GlobalQuickSearchService(dbFactory, session, permissions);

        IReadOnlyList<QuickSearchItem> emptyResults = await search.SearchAsync(string.Empty);
        Assert.Contains(emptyResults, x => x.NavigationKey == ModuleIds.LegalContractDiff);

        // Diacritic-insensitive queries across Vietnamese records
        IReadOnlyList<QuickSearchItem> empHits = await search.SearchAsync("nguyen van tung");
        Assert.Contains(empHits, x => x.Category == "Nhân sự" && x.NavigationKey == "core.hr.profiles");

        IReadOnlyList<QuickSearchItem> contractHits = await search.SearchAsync("hop dong nguyen tac");
        Assert.Contains(contractHits, x => x.Category == "Hợp đồng" && x.NavigationKey == ModuleIds.LegalContractDiff);

        IReadOnlyList<QuickSearchItem> invHits = await search.SearchAsync("000888");
        Assert.Contains(invHits, x => x.Category == "Hóa đơn" && x.NavigationKey == ModuleIds.AccountingInvoiceXml);

        IReadOnlyList<QuickSearchItem> chatHits = await search.SearchAsync("ban dieu hanh");
        Assert.Contains(chatHits, x => x.Category == "Chat nội bộ" && x.ChatConversationId == chatConvId);
    }

    [Fact]
    public void EzFluentWindowBase_PerPixelTransparency_AppliedToContractAndPdfStudioWindows()
    {
        Assert.True(typeof(EzFluentWindow).IsSubclassOf(typeof(EzFluentWindowBase)));
        Assert.True(typeof(ContractCompareEditorWindow).IsSubclassOf(typeof(EzFluentWindowBase)));
        Assert.True(typeof(PdfEditorWindow).IsSubclassOf(typeof(EzFluentWindowBase)));

        Exception? staException = null;
        bool contractTransparent = false;
        bool pdfTransparent = false;
        WindowStyle contractStyle = WindowStyle.SingleBorderWindow;
        WindowStyle pdfStyle = WindowStyle.SingleBorderWindow;

        var thread = new Thread(() =>
        {
            try
            {
                var paths = new LocalStoragePaths("ui_sta", _tempRoot);
                var services = new ServiceCollection();
                services.AddSingleton<ILocalStoragePaths>(paths);
                services.AddSingleton<IEventBus, InMemoryEventBus>();
                services.AddSingleton<ISessionContext, SessionContext>();
                services.AddEzCrypto();
                services.AddEzData(paths);
                using ServiceProvider sp = services.BuildServiceProvider();

                var renderer = new PdfPageRendererService();
                var ocr = new VietnameseOcrService(renderer);
                var docxExtractor = new DocxTextExtractor();
                var diff = new ContractDiffService(docxExtractor);
                var legalVm = new ContractCompareEditorViewModel(
                    new UniversalContractDocumentService(docxExtractor, ocr),
                    diff,
                    new ContractReportExporter(
                        sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                        paths,
                        sp.GetRequiredService<ISessionContext>(),
                        sp.GetRequiredService<IAuditLogger>(),
                        diff),
                    new ContractTemplateLibraryService(paths));
                var contractWin = new ContractCompareEditorWindow(legalVm);
                contractTransparent = contractWin.AllowsTransparency;
                contractStyle = contractWin.WindowStyle;
                contractWin.Close();

                var officeVm = new PdfEditorViewModel(
                    new LocalPdfStudioService(
                        sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                        paths,
                        sp.GetRequiredService<ISessionContext>(),
                        sp.GetRequiredService<IAuditLogger>()),
                    renderer,
                    ocr,
                    new DocumentPerspectiveService());
                var pdfWin = new PdfEditorWindow(officeVm);
                pdfTransparent = pdfWin.AllowsTransparency;
                pdfStyle = pdfWin.WindowStyle;
                pdfWin.Close();
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(staException);
        Assert.True(contractTransparent);
        Assert.Equal(WindowStyle.None, contractStyle);
        Assert.True(pdfTransparent);
        Assert.Equal(WindowStyle.None, pdfStyle);
    }

    private async Task<(ServiceProvider Sp, LanAgentHost Host, string Endpoint)> StartNodeAsync(string profile, bool isDirector)
    {
        var paths = new LocalStoragePaths(profile, _tempRoot);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILocalStoragePaths>(paths);
        services.AddSingleton<IEventBus, InMemoryEventBus>();
        services.AddSingleton<ISessionContext, SessionContext>();
        services.AddEzCrypto();
        services.AddEzData(paths);
        services.AddEzLanAgent(bindLoopbackOnly: true);

        ServiceProvider sp = services.BuildServiceProvider();
        _disposables.Add(sp);

        await using (AppDbContext appDb = await sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            await appDb.Database.MigrateAsync();
        }

        if (isDirector)
        {
            string recoveryPath = Path.Combine(_tempRoot, $"{profile}_master.recovery");
            await sp.GetRequiredService<GenesisBootstrapService>().InitializeGenesisDirectorAsync(
                "Ez Upgrade M13 Corp",
                "0319997713",
                "Giám đốc Gốc",
                "director",
                "AdminPass123!",
                "RecoveryPass123!",
                recoveryPath);
        }

        var host = sp.GetRequiredService<LanAgentHost>();
        await host.StartAsync(CancellationToken.None);
        return (sp, host, $"http://127.0.0.1:{host.BoundPort}");
    }

    private static async Task PairNodesAsync(
        ServiceProvider dirSp,
        string dirEndpoint,
        ServiceProvider empSp,
        string fullName,
        string username,
        string localPassword,
        string role)
    {
        var pairingMgr = dirSp.GetRequiredService<PairingSessionManager>();
        pairingMgr.OpenPairingWindow(TimeSpan.FromMinutes(2));

        var empClient = empSp.GetRequiredService<LanPairingClient>();
        StartedPairingSession started = await empClient.InitiatePairingAsync(dirEndpoint, fullName, username);

        IReadOnlyList<string> mods = CompanyRoles.GetDefaultModulesForRole(role);
        await pairingMgr.ApproveRequestAsync(started.RequestId, role, mods, "0.8.0", "stable", "director");

        PairingStatusResponse final = await empClient.WaitAndCompleteOnboardingAsync(
            dirEndpoint,
            started,
            fullName,
            username,
            localPassword,
            TimeSpan.FromSeconds(10));

        Assert.Equal(PairingRequestState.Approved, final.State);
    }

    private sealed class StubAuditLogger : IAuditLogger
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
