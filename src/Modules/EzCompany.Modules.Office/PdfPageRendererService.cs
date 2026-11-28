using System.IO;
using System.Windows.Media.Imaging;
using PDFtoImage;
using SkiaSharp;

namespace EzCompany.Modules.Office;

/// <summary>
/// Renders PDF pages offline to PNG bytes and WPF <see cref="BitmapImage"/> via PDFium/SkiaSharp (<c>PDFtoImage</c>).
/// </summary>
public sealed class PdfPageRendererService
{
    public int GetPageCount(string pdfPath)
    {
        if (!File.Exists(pdfPath))
        {
            return 0;
        }

        byte[] bytes = File.ReadAllBytes(pdfPath);
        return Conversion.GetPageCount(bytes);
    }

    public int GetPageCount(byte[] pdfBytes) => Conversion.GetPageCount(pdfBytes);

    public byte[] RenderPageToPngBytes(string pdfPath, int pageNumberOneBased, int dpi = 150)
    {
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp PDF.", pdfPath);
        }

        byte[] pdfBytes = File.ReadAllBytes(pdfPath);
        return RenderPageToPngBytes(pdfBytes, pageNumberOneBased, dpi);
    }

    public byte[] RenderPageToPngBytes(byte[] pdfBytes, int pageNumberOneBased, int dpi = 150)
    {
        int clampedDpi = Math.Clamp(dpi, 48, 400);
        int pageIndex = Math.Max(0, pageNumberOneBased - 1);
        using SKBitmap bitmap = Conversion.ToImage(pdfBytes, page: pageIndex, options: new RenderOptions(Dpi: clampedDpi));
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 95);
        return data.ToArray();
    }

    public Task<byte[]> RenderPageToPngBytesAsync(string pdfPath, int pageNumberOneBased, int dpi = 150, CancellationToken ct = default) =>
        Task.Run(() => RenderPageToPngBytes(pdfPath, pageNumberOneBased, dpi), ct);

    public static BitmapImage DecodeToBitmapImage(byte[] imageBytes)
    {
        using var ms = new MemoryStream(imageBytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
