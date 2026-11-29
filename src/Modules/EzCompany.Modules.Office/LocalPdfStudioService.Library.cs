using System.Collections.Concurrent;
using System.IO;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace EzCompany.Modules.Office;

public sealed partial class LocalPdfStudioService
{
    private readonly ConcurrentDictionary<string, (DateTime LastWriteUtc, long Size, int PageCount)> _pdfMetaCache =
        new(StringComparer.OrdinalIgnoreCase);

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
            int pages = rec.PageCount > 0 ? rec.PageCount : GetCachedPageCount(fullPath, fi);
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
                    GetCachedPageCount(fullPath, fi),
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

    private int GetCachedPageCount(string fullPath, FileInfo fi)
    {
        if (_pdfMetaCache.TryGetValue(fullPath, out var cached) &&
            cached.LastWriteUtc == fi.LastWriteTimeUtc &&
            cached.Size == fi.Length)
        {
            return cached.PageCount;
        }

        int pages = TryReadPageCountSafe(fullPath);
        _pdfMetaCache[fullPath] = (fi.LastWriteTimeUtc, fi.Length, pages);
        return pages;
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
}
