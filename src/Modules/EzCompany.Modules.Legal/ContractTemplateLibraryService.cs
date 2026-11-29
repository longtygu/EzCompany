using System.IO;
using System.Text;
using EzCompany.Core.Abstractions;
using EzCompany.Modules.Office;

namespace EzCompany.Modules.Legal;

public sealed record ContractTemplateItem(
    string Name,
    string FilePath,
    string Extension,
    DateTimeOffset UpdatedAtUtc)
{
    public string DisplayLabel => $"{Name} ({Extension.TrimStart('.').ToUpperInvariant()})";
}

/// <summary>
/// Manages reusable company contract templates stored locally under <c>Vault/Legal/Templates</c>.
/// </summary>
public sealed class ContractTemplateLibraryService
{
    private readonly ILocalStoragePaths _paths;

    public ContractTemplateLibraryService(ILocalStoragePaths paths)
    {
        _paths = paths;
    }

    public string TemplatesDirectory => Path.Combine(_paths.VaultDirectory, "Legal", "Templates");

    public IReadOnlyList<ContractTemplateItem> ListTemplates()
    {
        if (!Directory.Exists(TemplatesDirectory))
        {
            return [];
        }

        return Directory.EnumerateFiles(TemplatesDirectory, "*.*", SearchOption.TopDirectoryOnly)
            .Select(p =>
            {
                var fi = new FileInfo(p);
                return new ContractTemplateItem(
                    Path.GetFileNameWithoutExtension(fi.Name),
                    fi.FullName,
                    fi.Extension.ToLowerInvariant(),
                    new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
            })
            .OrderByDescending(x => x.UpdatedAtUtc)
            .ToArray();
    }

    public async Task<ContractTemplateItem> SaveTemplateFromFileAsync(
        string sourcePath,
        string templateName,
        CancellationToken ct = default)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp mẫu hợp đồng.", sourcePath);
        }

        Directory.CreateDirectory(TemplatesDirectory);
        string safeName = SanitizeFileName(templateName);
        string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(ext)) ext = ".docx";

        string destPath = Path.Combine(TemplatesDirectory, $"{safeName}{ext}");
        byte[] bytes = await File.ReadAllBytesAsync(sourcePath, ct).ConfigureAwait(false);
        await File.WriteAllBytesAsync(destPath, bytes, ct).ConfigureAwait(false);

        var fi = new FileInfo(destPath);
        return new ContractTemplateItem(safeName, destPath, ext, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
    }

    public async Task<ContractTemplateItem> SaveTemplateFromTextAsync(
        string templateName,
        string content,
        string extension = ".docx",
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(TemplatesDirectory);
        string safeName = SanitizeFileName(templateName);
        string ext = string.IsNullOrWhiteSpace(extension) ? ".docx" : (extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant());
        string destPath = Path.Combine(TemplatesDirectory, $"{safeName}{ext}");

        if (ext == ".docx")
        {
            await Task.Run(() => VietnameseOcrService.ExportTextToDocx(destPath, content, safeName), ct).ConfigureAwait(false);
        }
        else if (ext == ".pdf")
        {
            await Task.Run(() => VietnameseOcrService.ExportTextToPdf(destPath, content, safeName), ct).ConfigureAwait(false);
        }
        else
        {
            await File.WriteAllTextAsync(destPath, content ?? string.Empty, new UTF8Encoding(true), ct).ConfigureAwait(false);
        }

        var fi = new FileInfo(destPath);
        return new ContractTemplateItem(safeName, destPath, ext, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
    }

    public bool DeleteTemplate(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        string fullTarget = Path.GetFullPath(filePath);
        string fullRoot = Path.GetFullPath(TemplatesDirectory);
        if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        File.Delete(fullTarget);
        return true;
    }

    private static string SanitizeFileName(string name)
    {
        string trimmed = string.IsNullOrWhiteSpace(name) ? $"MauHopDong_{DateTime.Now:yyyyMMdd}" : name.Trim();
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(trimmed.Length);
        foreach (char c in trimmed)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        return sb.ToString();
    }
}
