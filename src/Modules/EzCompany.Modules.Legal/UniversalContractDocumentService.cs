using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using EzCompany.Modules.Office;

namespace EzCompany.Modules.Legal;

public sealed record ExtractedContractDocument(
    string FilePath,
    string FileName,
    IReadOnlyList<string> Lines,
    string JoinedText,
    string ExtractionMethod);

/// <summary>
/// Universal offline document loader &amp; writer supporting .docx, .pdf (text-layer + automatic
/// Vietnamese OCR fallback for scanned PDFs), .rtf, .html, .md, .xml, .csv, .txt and more.
/// </summary>
public sealed partial class UniversalContractDocumentService
{
    private readonly DocxTextExtractor _docxExtractor;
    private readonly VietnameseOcrService _ocrService;

    public const string SupportedOpenFilter =
        "Tất cả tài liệu & PDF (*.docx;*.pdf;*.txt;*.md;*.rtf;*.html;*.htm;*.xml;*.csv;*.json)|*.docx;*.pdf;*.txt;*.md;*.rtf;*.html;*.htm;*.xml;*.csv;*.json|" +
        "Word Document (*.docx)|*.docx|" +
        "PDF Document (*.pdf)|*.pdf|" +
        "Văn bản (*.txt;*.md;*.rtf)|*.txt;*.md;*.rtf|" +
        "Tất cả tệp (*.*)|*.*";

    public const string SupportedSaveFilter =
        "Word Document (*.docx)|*.docx|PDF Document (*.pdf)|*.pdf|Văn bản thuần UTF-8 (*.txt)|*.txt";

    public UniversalContractDocumentService(
        DocxTextExtractor docxExtractor,
        VietnameseOcrService ocrService)
    {
        _docxExtractor = docxExtractor;
        _ocrService = ocrService;
    }

    public async Task<ExtractedContractDocument> LoadDocumentAsync(
        string filePath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp hợp đồng.", filePath);
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string fileName = Path.GetFileName(filePath);

        if (ext == ".docx")
        {
            IReadOnlyList<string> lines = await Task.Run(() => _docxExtractor.ExtractLines(filePath), ct).ConfigureAwait(false);
            return new ExtractedContractDocument(filePath, fileName, lines, string.Join(Environment.NewLine, lines), "DOCX (OpenXML)");
        }

        if (ext == ".pdf")
        {
            OcrDocumentResult pdfRes = await _ocrService.ExtractPdfDocumentAsync(filePath, forceOcr: false, ct: ct).ConfigureAwait(false);
            string[] lines = SplitNormalizedLines(pdfRes.CombinedText);
            string method = pdfRes.OcrPageCount > 0
                ? $"PDF + OCR Tiếng Việt ({pdfRes.OcrPageCount}/{pdfRes.Pages.Count} trang scan, độ tin cậy {pdfRes.AverageConfidencePercent:F0}%)"
                : $"PDF Text-Layer ({pdfRes.Pages.Count} trang)";
            return new ExtractedContractDocument(filePath, fileName, lines, string.Join(Environment.NewLine, lines), method);
        }

        if (ext == ".rtf")
        {
            string raw = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
            string plain = StripRtfToPlainText(raw);
            string[] lines = SplitNormalizedLines(plain);
            return new ExtractedContractDocument(filePath, fileName, lines, string.Join(Environment.NewLine, lines), "RTF");
        }

        if (ext is ".html" or ".htm")
        {
            string raw = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
            string plain = StripHtmlToPlainText(raw);
            string[] lines = SplitNormalizedLines(plain);
            return new ExtractedContractDocument(filePath, fileName, lines, string.Join(Environment.NewLine, lines), "HTML");
        }

        // Plain text / Markdown / XML / CSV / JSON / any text-based document
        string text = await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct).ConfigureAwait(false);
        string[] textLines = SplitNormalizedLines(text);
        string label = string.IsNullOrWhiteSpace(ext) ? "TEXT" : ext.TrimStart('.').ToUpperInvariant();
        return new ExtractedContractDocument(filePath, fileName, textLines, string.Join(Environment.NewLine, textLines), label);
    }

    public async Task SaveDocumentAsync(
        string outputPath,
        string content,
        string? title = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Đường dẫn tệp lưu không hợp lệ.", nameof(outputPath));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        string ext = Path.GetExtension(outputPath).ToLowerInvariant();
        string docTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(outputPath) : title;
        string normalized = (content ?? string.Empty).Replace("\r\n", "\n");

        if (ext == ".docx")
        {
            await Task.Run(() => VietnameseOcrService.ExportTextToDocx(outputPath, normalized, docTitle), ct).ConfigureAwait(false);
            return;
        }

        if (ext == ".pdf")
        {
            await Task.Run(() => VietnameseOcrService.ExportTextToPdf(outputPath, normalized, docTitle), ct).ConfigureAwait(false);
            return;
        }

        await File.WriteAllTextAsync(outputPath, normalized.Replace("\n", Environment.NewLine), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct)
            .ConfigureAwait(false);
    }

    public static string[] SplitNormalizedLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }

    private static string StripHtmlToPlainText(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        string cleaned = ScriptStyleRegex().Replace(html, string.Empty);
        cleaned = BlockTagRegex().Replace(cleaned, "\n");
        cleaned = HtmlTagRegex().Replace(cleaned, string.Empty);
        cleaned = WebUtility.HtmlDecode(cleaned);
        return MultiBlankLineRegex().Replace(cleaned, "\n\n").Trim();
    }

    private static string StripRtfToPlainText(string rtf)
    {
        if (string.IsNullOrWhiteSpace(rtf))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(rtf.Length);
        int i = 0;
        int skipGroupDepth = 0;
        int depth = 0;

        while (i < rtf.Length)
        {
            char c = rtf[i];
            if (c == '{')
            {
                depth++;
                if (skipGroupDepth == 0 && IsRtfMetadataGroup(rtf, i + 1))
                {
                    skipGroupDepth = depth;
                }

                i++;
                continue;
            }

            if (c == '}')
            {
                if (skipGroupDepth == depth)
                {
                    skipGroupDepth = 0;
                }

                depth = Math.Max(0, depth - 1);
                i++;
                continue;
            }

            if (skipGroupDepth > 0)
            {
                i++;
                continue;
            }

            if (c == '\\')
            {
                i++;
                if (i >= rtf.Length) break;

                char next = rtf[i];
                if (next is '\\' or '{' or '}')
                {
                    sb.Append(next);
                    i++;
                    continue;
                }

                if (next == '\'')
                {
                    // Hex escape \'hh
                    if (i + 2 < rtf.Length &&
                        byte.TryParse(rtf.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out byte hexByte))
                    {
                        sb.Append((char)hexByte);
                        i += 3;
                        continue;
                    }
                }

                if (next == 'u' && i + 1 < rtf.Length && (char.IsDigit(rtf[i + 1]) || rtf[i + 1] == '-'))
                {
                    int start = i + 1;
                    int end = start + (rtf[start] == '-' ? 1 : 0);
                    while (end < rtf.Length && char.IsDigit(rtf[end])) end++;
                    if (int.TryParse(rtf.AsSpan(start, end - start), out int codeUnit))
                    {
                        if (codeUnit < 0) codeUnit += 65536;
                        sb.Append((char)codeUnit);
                    }

                    i = end;
                    if (i < rtf.Length && rtf[i] == ' ') i++;
                    if (i < rtf.Length && rtf[i] == '?') i++;
                    continue;
                }

                int wordStart = i;
                while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
                string word = rtf[wordStart..i];
                if (i < rtf.Length && rtf[i] == '-') i++;
                while (i < rtf.Length && char.IsDigit(rtf[i])) i++;
                if (i < rtf.Length && rtf[i] == ' ') i++;

                if (word is "par" or "line")
                {
                    sb.AppendLine();
                }
                else if (word == "tab")
                {
                    sb.Append('\t');
                }

                continue;
            }

            if (c != '\r' && c != '\n')
            {
                sb.Append(c);
            }

            i++;
        }

        return sb.ToString().Trim();
    }

    private static bool IsRtfMetadataGroup(string rtf, int index)
    {
        if (index >= rtf.Length) return false;
        string slice = rtf.Substring(index, Math.Min(24, rtf.Length - index));
        return slice.StartsWith(@"\fonttbl", StringComparison.Ordinal) ||
               slice.StartsWith(@"\colortbl", StringComparison.Ordinal) ||
               slice.StartsWith(@"\stylesheet", StringComparison.Ordinal) ||
               slice.StartsWith(@"\info", StringComparison.Ordinal) ||
               slice.StartsWith(@"\*", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"<(script|style)[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"</?(p|div|br|li|tr|h[1-6]|section|article|header|footer)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTagRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiBlankLineRegex();
}
