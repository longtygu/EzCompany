using SkiaSharp;

namespace EzCompany.Modules.Office;

public readonly record struct NormalizedPoint(double X, double Y);

public readonly record struct DocumentQuad(
    NormalizedPoint TopLeft,
    NormalizedPoint TopRight,
    NormalizedPoint BottomRight,
    NormalizedPoint BottomLeft)
{
    public static DocumentQuad FullFrame { get; } = new(
        new NormalizedPoint(0.0, 0.0),
        new NormalizedPoint(1.0, 0.0),
        new NormalizedPoint(1.0, 1.0),
        new NormalizedPoint(0.0, 1.0));

    public static DocumentQuad DefaultInset { get; } = new(
        new NormalizedPoint(0.05, 0.05),
        new NormalizedPoint(0.95, 0.05),
        new NormalizedPoint(0.95, 0.95),
        new NormalizedPoint(0.05, 0.95));
}

/// <summary>
/// Pure C# document geometry processor for straightening skewed A4 phone photos inside PDFs:
/// automatic paper-quad detection, exact 4-point projective Homography warp to standard A4 (210×297mm),
/// projection-profile auto-deskew rotation, and scanned-paper contrast enhancement.
/// </summary>
public sealed class DocumentPerspectiveService
{
    public DocumentQuad AutoDetectDocumentQuad(byte[] imageBytes)
    {
        using SKBitmap? decoded = SKBitmap.Decode(imageBytes);
        if (decoded is null || decoded.Width < 16 || decoded.Height < 16)
        {
            return DocumentQuad.DefaultInset;
        }

        const int maxDim = 320;
        double scale = Math.Min(1.0, (double)maxDim / Math.Max(decoded.Width, decoded.Height));
        int w = Math.Max(16, (int)Math.Round(decoded.Width * scale));
        int h = Math.Max(16, (int)Math.Round(decoded.Height * scale));

        using var small = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(small))
        using (var decodedImg = SKImage.FromBitmap(decoded))
        {
            canvas.DrawImage(decodedImg, new SKRect(0, 0, w, h), SKSamplingOptions.Default);
        }

        ReadOnlySpan<byte> bytes = small.GetPixelSpan();
        double[] lum = new double[w * h];
        double borderSum = 0;
        int borderCount = 0;
        double centerSum = 0;
        int centerCount = 0;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = (y * w + x) * 4;
                double v = 0.114 * bytes[idx] + 0.587 * bytes[idx + 1] + 0.299 * bytes[idx + 2];
                lum[y * w + x] = v;

                bool isBorder = x < w / 12 || x >= w - w / 12 || y < h / 12 || y >= h - h / 12;
                if (isBorder)
                {
                    borderSum += v;
                    borderCount++;
                }

                if (x >= w / 4 && x < 3 * w / 4 && y >= h / 4 && y < 3 * h / 4)
                {
                    centerSum += v;
                    centerCount++;
                }
            }
        }

        double borderAvg = borderCount > 0 ? borderSum / borderCount : 0;
        double centerAvg = centerCount > 0 ? centerSum / centerCount : 255;

        // If the page is already bright border-to-border (clean scan), return full frame
        if (centerAvg - borderAvg < 18.0)
        {
            return DocumentQuad.FullFrame;
        }

        double threshold = borderAvg + (centerAvg - borderAvg) * 0.45;

        // Collect foreground paper pixels ignoring 2px outer noise
        int minSum = int.MaxValue, maxSum = int.MinValue;
        int maxDiff = int.MinValue, minDiff = int.MaxValue;
        int tlX = 0, tlY = 0, trX = w - 1, trY = 0, brX = w - 1, brY = h - 1, blX = 0, blY = h - 1;
        int fgCount = 0;

        for (int y = 2; y < h - 2; y++)
        {
            for (int x = 2; x < w - 2; x++)
            {
                if (lum[y * w + x] < threshold)
                {
                    continue;
                }

                // Require at least 5 of 8 neighbors bright to reject isolated glare speckles
                int brightNeighbors = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        if (lum[(y + dy) * w + (x + dx)] >= threshold) brightNeighbors++;
                    }
                }

                if (brightNeighbors < 5)
                {
                    continue;
                }

                fgCount++;
                int sum = x + y;
                int diff = x - y;
                if (sum < minSum) { minSum = sum; tlX = x; tlY = y; }
                if (sum > maxSum) { maxSum = sum; brX = x; brY = y; }
                if (diff > maxDiff) { maxDiff = diff; trX = x; trY = y; }
                if (diff < minDiff) { minDiff = diff; blX = x; blY = y; }
            }
        }

        double coverage = (double)fgCount / (w * h);
        if (coverage < 0.12 || coverage > 0.98)
        {
            return DocumentQuad.DefaultInset;
        }

        double nTlX = Math.Clamp((double)tlX / (w - 1), 0.0, 1.0);
        double nTlY = Math.Clamp((double)tlY / (h - 1), 0.0, 1.0);
        double nTrX = Math.Clamp((double)trX / (w - 1), 0.0, 1.0);
        double nTrY = Math.Clamp((double)trY / (h - 1), 0.0, 1.0);
        double nBrX = Math.Clamp((double)brX / (w - 1), 0.0, 1.0);
        double nBrY = Math.Clamp((double)brY / (h - 1), 0.0, 1.0);
        double nBlX = Math.Clamp((double)blX / (w - 1), 0.0, 1.0);
        double nBlY = Math.Clamp((double)blY / (h - 1), 0.0, 1.0);

        // Validate convex non-degenerate ordering
        if (nTrX - nTlX < 0.15 || nBrX - nBlX < 0.15 || nBlY - nTlY < 0.15 || nBrY - nTrY < 0.15)
        {
            return DocumentQuad.DefaultInset;
        }

        return new DocumentQuad(
            new NormalizedPoint(nTlX, nTlY),
            new NormalizedPoint(nTrX, nTrY),
            new NormalizedPoint(nBrX, nBrY),
            new NormalizedPoint(nBlX, nBlY));
    }

    public double DetectSkewAngleDegrees(byte[] imageBytes)
    {
        using SKBitmap? decoded = SKBitmap.Decode(imageBytes);
        if (decoded is null || decoded.Width < 32 || decoded.Height < 32)
        {
            return 0.0;
        }

        const int maxDim = 420;
        double scale = Math.Min(1.0, (double)maxDim / Math.Max(decoded.Width, decoded.Height));
        int w = Math.Max(32, (int)Math.Round(decoded.Width * scale));
        int h = Math.Max(32, (int)Math.Round(decoded.Height * scale));

        using var small = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(small))
        using (var decodedImg = SKImage.FromBitmap(decoded))
        {
            canvas.DrawImage(decodedImg, new SKRect(0, 0, w, h), SKSamplingOptions.Default);
        }

        ReadOnlySpan<byte> px = small.GetPixelSpan();
        byte[] ink = new byte[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            double v = 0.114 * px[o] + 0.587 * px[o + 1] + 0.299 * px[o + 2];
            ink[i] = v < 165 ? (byte)1 : (byte)0;
        }

        double bestAngle = 0.0;
        double bestScore = EvaluateProjectionVariance(ink, w, h, 0.0);

        for (double angle = -12.0; angle <= 12.0; angle += 1.0)
        {
            double score = EvaluateProjectionVariance(ink, w, h, angle);
            if (score > bestScore)
            {
                bestScore = score;
                bestAngle = angle;
            }
        }

        double coarseBest = bestAngle;
        for (double angle = coarseBest - 1.0; angle <= coarseBest + 1.0; angle += 0.25)
        {
            double score = EvaluateProjectionVariance(ink, w, h, angle);
            if (score > bestScore)
            {
                bestScore = score;
                bestAngle = angle;
            }
        }

        return Math.Round(bestAngle, 2);
    }

    public byte[] WarpQuadToStandardA4(
        byte[] imageBytes,
        DocumentQuad quad,
        bool landscape = false,
        double fineRotateDegrees = 0.0,
        bool enhanceScan = false,
        int dpi = 180)
    {
        using SKBitmap? raw = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidOperationException("Không thể đọc dữ liệu ảnh để căn chỉnh A4.");

        using var src = new SKBitmap(raw.Width, raw.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(src))
        using (var rawImg = SKImage.FromBitmap(raw))
        {
            c.Clear(SKColors.White);
            c.DrawImage(rawImg, 0, 0, SKSamplingOptions.Default);
        }

        int clampedDpi = Math.Clamp(dpi, 96, 300);
        int a4Short = (int)Math.Round(210.0 / 25.4 * clampedDpi);
        int a4Long = (int)Math.Round(297.0 / 25.4 * clampedDpi);
        int dstW = landscape ? a4Long : a4Short;
        int dstH = landscape ? a4Short : a4Long;

        double srcW = src.Width - 1;
        double srcH = src.Height - 1;

        double[] dstX = [0, dstW - 1, dstW - 1, 0];
        double[] dstY = [0, 0, dstH - 1, dstH - 1];
        double[] sX =
        [
            Math.Clamp(quad.TopLeft.X, 0.0, 1.0) * srcW,
            Math.Clamp(quad.TopRight.X, 0.0, 1.0) * srcW,
            Math.Clamp(quad.BottomRight.X, 0.0, 1.0) * srcW,
            Math.Clamp(quad.BottomLeft.X, 0.0, 1.0) * srcW
        ];
        double[] sY =
        [
            Math.Clamp(quad.TopLeft.Y, 0.0, 1.0) * srcH,
            Math.Clamp(quad.TopRight.Y, 0.0, 1.0) * srcH,
            Math.Clamp(quad.BottomRight.Y, 0.0, 1.0) * srcH,
            Math.Clamp(quad.BottomLeft.Y, 0.0, 1.0) * srcH
        ];

        double[] hMat = ComputeHomography(dstX, dstY, sX, sY);

        using var warped = new SKBitmap(dstW, dstH, SKColorType.Bgra8888, SKAlphaType.Premul);
        ReadOnlySpan<byte> srcSpan = src.GetPixelSpan();
        Span<byte> dstSpan = warped.GetPixelSpan();

        int sWidth = src.Width;
        int sHeight = src.Height;
        int sMaxX = sWidth - 2;
        int sMaxY = sHeight - 2;

        double h0 = hMat[0], h1 = hMat[1], h2 = hMat[2];
        double h3 = hMat[3], h4 = hMat[4], h5 = hMat[5];
        double h6 = hMat[6], h7 = hMat[7];

        for (int y = 0; y < dstH; y++)
        {
            double baseX = h1 * y + h2;
            double baseY = h4 * y + h5;
            double baseW = h7 * y + 1.0;
            int rowOffset = y * dstW * 4;

            for (int x = 0; x < dstW; x++)
            {
                double denom = h6 * x + baseW;
                if (Math.Abs(denom) < 1e-9)
                {
                    int o = rowOffset + x * 4;
                    dstSpan[o] = 255; dstSpan[o + 1] = 255; dstSpan[o + 2] = 255; dstSpan[o + 3] = 255;
                    continue;
                }

                double u = (h0 * x + baseX) / denom;
                double v = (h3 * x + baseY) / denom;

                int oDst = rowOffset + x * 4;
                if (u < 0 || v < 0 || u > sMaxX || v > sMaxY)
                {
                    int cx = Math.Clamp((int)Math.Round(u), 0, sWidth - 1);
                    int cy = Math.Clamp((int)Math.Round(v), 0, sHeight - 1);
                    int oS = (cy * sWidth + cx) * 4;
                    dstSpan[oDst] = srcSpan[oS];
                    dstSpan[oDst + 1] = srcSpan[oS + 1];
                    dstSpan[oDst + 2] = srcSpan[oS + 2];
                    dstSpan[oDst + 3] = 255;
                    continue;
                }

                int x0 = (int)u;
                int y0 = (int)v;
                double fx = u - x0;
                double fy = v - y0;
                double w00 = (1.0 - fx) * (1.0 - fy);
                double w10 = fx * (1.0 - fy);
                double w01 = (1.0 - fx) * fy;
                double w11 = fx * fy;

                int i00 = (y0 * sWidth + x0) * 4;
                int i10 = i00 + 4;
                int i01 = i00 + sWidth * 4;
                int i11 = i01 + 4;

                dstSpan[oDst] = (byte)(srcSpan[i00] * w00 + srcSpan[i10] * w10 + srcSpan[i01] * w01 + srcSpan[i11] * w11);
                dstSpan[oDst + 1] = (byte)(srcSpan[i00 + 1] * w00 + srcSpan[i10 + 1] * w10 + srcSpan[i01 + 1] * w01 + srcSpan[i11 + 1] * w11);
                dstSpan[oDst + 2] = (byte)(srcSpan[i00 + 2] * w00 + srcSpan[i10 + 2] * w10 + srcSpan[i01 + 2] * w01 + srcSpan[i11 + 2] * w11);
                dstSpan[oDst + 3] = 255;
            }
        }

        SKBitmap finalBmp = warped;
        SKBitmap? rotated = null;
        try
        {
            if (Math.Abs(fineRotateDegrees) >= 0.1)
            {
                rotated = RotateBitmapOnWhite(warped, (float)fineRotateDegrees);
                finalBmp = rotated;
            }

            if (enhanceScan)
            {
                EnhanceScannedDocumentInPlace(finalBmp);
            }

            using SKImage img = SKImage.FromBitmap(finalBmp);
            using SKData data = img.Encode(SKEncodedImageFormat.Png, 95);
            return data.ToArray();
        }
        finally
        {
            rotated?.Dispose();
        }
    }

    public byte[] EnhanceScannedDocument(byte[] imageBytes)
    {
        using SKBitmap? raw = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidOperationException("Không thể đọc ảnh để xử lý.");

        using var bmp = new SKBitmap(raw.Width, raw.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp))
        using (var rawImg = SKImage.FromBitmap(raw))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(rawImg, 0, 0, SKSamplingOptions.Default);
        }

        EnhanceScannedDocumentInPlace(bmp);
        using SKImage img = SKImage.FromBitmap(bmp);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 95);
        return data.ToArray();
    }

    /// <summary>
    /// Removes white/neutral paper background from photographed signatures or red/blue company stamps,
    /// outputting a crisp transparent PNG with smooth anti-aliased edges.
    /// </summary>
    public byte[] RemoveWhiteBackgroundToTransparentPng(byte[] imageBytes, byte whiteThreshold = 215)
    {
        using SKBitmap? raw = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidOperationException("Không thể đọc ảnh chữ ký / con dấu.");

        using var bmp = new SKBitmap(raw.Width, raw.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using (var canvas = new SKCanvas(bmp))
        using (var rawImg = SKImage.FromBitmap(raw))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(rawImg, 0, 0, SKSamplingOptions.Default);
        }

        Span<byte> px = bmp.GetPixelSpan();
        int total = bmp.Width * bmp.Height;
        int softStart = Math.Max(0, whiteThreshold - 32);

        for (int i = 0; i < total; i++)
        {
            int o = i * 4;
            byte a = px[o + 3];
            if (a == 0)
            {
                continue;
            }

            byte b = px[o];
            byte g = px[o + 1];
            byte r = px[o + 2];

            int minC = Math.Min(r, Math.Min(g, b));
            int maxC = Math.Max(r, Math.Max(g, b));
            int chroma = maxC - minC;

            // Keep vibrant red/blue stamps/signatures completely opaque
            if (chroma > 30 && maxC < 245)
            {
                continue;
            }

            if (minC >= whiteThreshold && chroma <= 28)
            {
                px[o + 3] = 0;
            }
            else if (minC >= softStart && chroma <= 32)
            {
                double t = (whiteThreshold - minC) / (double)Math.Max(1, whiteThreshold - softStart);
                px[o + 3] = (byte)Math.Clamp((int)Math.Round(a * t), 0, 255);
            }
        }

        using SKImage outImg = SKImage.FromBitmap(bmp);
        using SKData data = outImg.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static SKBitmap RotateBitmapOnWhite(SKBitmap src, float degrees)
    {
        var dst = new SKBitmap(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dst);
        using var srcImg = SKImage.FromBitmap(src);
        canvas.Clear(SKColors.White);
        canvas.Translate(src.Width / 2f, src.Height / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Translate(-src.Width / 2f, -src.Height / 2f);
        canvas.DrawImage(srcImg, 0, 0, SKSamplingOptions.Default);
        return dst;
    }

    private static void EnhanceScannedDocumentInPlace(SKBitmap bmp)
    {
        Span<byte> px = bmp.GetPixelSpan();
        int[] hist = new int[256];
        int total = bmp.Width * bmp.Height;

        for (int i = 0; i < total; i++)
        {
            int o = i * 4;
            int lum = (int)(0.114 * px[o] + 0.587 * px[o + 1] + 0.299 * px[o + 2]);
            hist[Math.Clamp(lum, 0, 255)]++;
        }

        int lowTarget = (int)(total * 0.03);
        int highTarget = (int)(total * 0.84);
        int acc = 0, low = 0, high = 255;
        for (int i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= lowTarget) { low = i; break; }
        }

        acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= highTarget) { high = i; break; }
        }

        if (high - low < 20)
        {
            low = 15;
            high = 235;
        }

        double invSpan = 255.0 / (high - low);
        for (int i = 0; i < total; i++)
        {
            int o = i * 4;
            int b = (int)Math.Clamp((px[o] - low) * invSpan, 0, 255);
            int g = (int)Math.Clamp((px[o + 1] - low) * invSpan, 0, 255);
            int r = (int)Math.Clamp((px[o + 2] - low) * invSpan, 0, 255);

            // Whiten near-white paper shadows while preserving colored stamps/signatures
            int minC = Math.Min(r, Math.Min(g, b));
            int maxC = Math.Max(r, Math.Max(g, b));
            if (minC > 215 && maxC - minC < 24)
            {
                r = g = b = 255;
            }

            px[o] = (byte)b;
            px[o + 1] = (byte)g;
            px[o + 2] = (byte)r;
            px[o + 3] = 255;
        }
    }

    private static double EvaluateProjectionVariance(byte[] ink, int w, int h, double angleDegrees)
    {
        double rad = angleDegrees * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double cx = w / 2.0;
        double cy = h / 2.0;

        int[] proj = new int[h];
        for (int y = 0; y < h; y += 2)
        {
            for (int x = 0; x < w; x += 2)
            {
                if (ink[y * w + x] == 0) continue;
                int ry = (int)Math.Round(-(x - cx) * sin + (y - cy) * cos + cy);
                if (ry >= 0 && ry < h)
                {
                    proj[ry]++;
                }
            }
        }

        double mean = 0;
        for (int i = 0; i < h; i++) mean += proj[i];
        mean /= h;

        double varSum = 0;
        for (int i = 0; i < h; i++)
        {
            double d = proj[i] - mean;
            varSum += d * d;
        }

        return varSum / h;
    }

    /// <summary>
    /// Solves the 8-DOF projective homography matrix mapping <c>(x_i, y_i) -> (u_i, v_i)</c>.
    /// </summary>
    private static double[] ComputeHomography(double[] x, double[] y, double[] u, double[] v)
    {
        double[,] a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            int r1 = i * 2;
            a[r1, 0] = x[i];
            a[r1, 1] = y[i];
            a[r1, 2] = 1;
            a[r1, 3] = 0;
            a[r1, 4] = 0;
            a[r1, 5] = 0;
            a[r1, 6] = -x[i] * u[i];
            a[r1, 7] = -y[i] * u[i];
            a[r1, 8] = u[i];

            int r2 = r1 + 1;
            a[r2, 0] = 0;
            a[r2, 1] = 0;
            a[r2, 2] = 0;
            a[r2, 3] = x[i];
            a[r2, 4] = y[i];
            a[r2, 5] = 1;
            a[r2, 6] = -x[i] * v[i];
            a[r2, 7] = -y[i] * v[i];
            a[r2, 8] = v[i];
        }

        for (int col = 0; col < 8; col++)
        {
            int pivot = col;
            double maxVal = Math.Abs(a[col, col]);
            for (int r = col + 1; r < 8; r++)
            {
                double val = Math.Abs(a[r, col]);
                if (val > maxVal)
                {
                    maxVal = val;
                    pivot = r;
                }
            }

            if (pivot != col)
            {
                for (int c = col; c <= 8; c++)
                {
                    (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);
                }
            }

            double diag = a[col, col];
            if (Math.Abs(diag) < 1e-12)
            {
                diag = 1e-12;
            }

            for (int c = col; c <= 8; c++)
            {
                a[col, c] /= diag;
            }

            for (int r = 0; r < 8; r++)
            {
                if (r == col) continue;
                double factor = a[r, col];
                for (int c = col; c <= 8; c++)
                {
                    a[r, c] -= factor * a[col, c];
                }
            }
        }

        double[] h = new double[8];
        for (int i = 0; i < 8; i++)
        {
            h[i] = a[i, 8];
        }

        return h;
    }
}
