using EzCompany.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace EzCompany.Modules.Office;

public sealed class OfficeModule : IAppModule
{
    public ModuleMetadata Metadata { get; } = new(
        ModuleId: ModuleIds.OfficePdfStudio,
        DisplayName: "Văn phòng PDF Studio",
        Description: "Chỉnh sửa, tạo mới PDF, quét OCR Tiếng Việt offline, căn chỉnh ảnh chụp thành A4 chuẩn, gộp/tách/xoay trang và đóng dấu Watermark.",
        IconGlyph: "DocumentPdf24",
        Version: "0.2.0",
        Category: "Văn phòng",
        DisplayOrder: 30,
        RequiredPermissions: ["office.pdf.use"]);

    public void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<PdfPageRendererService>();
        services.AddSingleton<VietnameseOcrService>();
        services.AddSingleton<DocumentPerspectiveService>();
        services.AddSingleton<LocalPdfStudioService>();
        services.AddTransient<PdfEditorViewModel>();
        services.AddTransient<PdfEditorWindow>();
        services.AddTransient<OfficePdfStudioViewModel>();
        services.AddTransient<OfficePdfStudioView>();
    }

    public object CreateView(IServiceProvider serviceProvider) =>
        serviceProvider.GetRequiredService<OfficePdfStudioView>();

    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
}
