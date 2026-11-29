using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace EzCompany.Modules.Legal;

public sealed partial class ContractCompareEditorViewModel : ObservableObject
{
    private readonly UniversalContractDocumentService _docService;
    private readonly ContractDiffService _diffService;
    private readonly ContractReportExporter _exporter;
    private readonly ContractTemplateLibraryService _templateLibrary;

    private readonly Stack<(string Left, string Right)> _undoHistory = new();
    private List<ContractCompareRow> _allRows = [];
    private IReadOnlyList<int> _changeIndices = [];
    private int _changeCursor = -1;

    public ContractCompareEditorViewModel(
        UniversalContractDocumentService docService,
        ContractDiffService diffService,
        ContractReportExporter exporter,
        ContractTemplateLibraryService templateLibrary)
    {
        _docService = docService;
        _diffService = diffService;
        _exporter = exporter;
        _templateLibrary = templateLibrary;
        RefreshTemplateLibrary();
    }

    public ObservableCollection<ContractCompareRow> VisibleRows { get; } = [];
    public ObservableCollection<ContractTemplateItem> Templates { get; } = [];

    [ObservableProperty] private ContractTemplateItem? _selectedTemplate;
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private bool _canUndoCompare;

    [ObservableProperty] private string _leftFilePath = string.Empty;
    [ObservableProperty] private string _rightFilePath = string.Empty;
    [ObservableProperty] private string _leftFileLabel = "Chưa mở File Mẫu (Trái)";
    [ObservableProperty] private string _rightFileLabel = "Chưa mở File Cần Đối chiếu (Phải)";
    [ObservableProperty] private string _leftMethodBadge = string.Empty;
    [ObservableProperty] private string _rightMethodBadge = string.Empty;

    [ObservableProperty] private string _leftFullText = string.Empty;
    [ObservableProperty] private string _rightFullText = string.Empty;

    [ObservableProperty] private ContractCompareRow? _selectedRow;
    [ObservableProperty] private string _editLeftLineText = string.Empty;
    [ObservableProperty] private string _editRightLineText = string.Empty;

    [ObservableProperty] private int _matchedCount;
    [ObservableProperty] private int _differentCount;
    [ObservableProperty] private int _missingCount;

    [ObservableProperty] private bool _isSyncScrollEnabled = true;
    [ObservableProperty] private bool _showChangesOnly;
    [ObservableProperty] private bool _isFullTextEditMode;
    [ObservableProperty] private double _editorFontSize = 13.0;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "Chọn 2 tệp hợp đồng bất kỳ (.docx, .pdf kể cả bản scan, .txt, .rtf, .html...) để so sánh và chỉnh sửa song song.";

    public string WindowTitle =>
        $"So sánh & Sửa Hợp đồng — {(string.IsNullOrWhiteSpace(LeftFilePath) ? "Mẫu" : Path.GetFileName(LeftFilePath))}  ⇄  {(string.IsNullOrWhiteSpace(RightFilePath) ? "Đối chiếu" : Path.GetFileName(RightFilePath))}";

    partial void OnShowChangesOnlyChanged(bool value) => RebuildVisibleRows();

    partial void OnIsFullTextEditModeChanged(bool value)
    {
        if (!value)
        {
            RecomputeDiff();
        }
    }

    partial void OnSelectedRowChanged(ContractCompareRow? value)
    {
        if (value is null)
        {
            EditLeftLineText = string.Empty;
            EditRightLineText = string.Empty;
            return;
        }

        EditLeftLineText = value.LeftText;
        EditRightLineText = value.RightText;
    }

    public async Task InitializeWithFilesAsync(string? leftPath, string? rightPath)
    {
        bool loadedAny = false;
        if (!string.IsNullOrWhiteSpace(leftPath) && File.Exists(leftPath))
        {
            await LoadLeftFileCoreAsync(leftPath);
            loadedAny = true;
        }

        if (!string.IsNullOrWhiteSpace(rightPath) && File.Exists(rightPath))
        {
            await LoadRightFileCoreAsync(rightPath);
            loadedAny = true;
        }

        if (loadedAny)
        {
            RecomputeDiff();
        }
    }

    [RelayCommand]
    private async Task BrowseLeftFileAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Chọn File Hợp đồng Mẫu / Gốc (Trái)",
            Filter = UniversalContractDocumentService.SupportedOpenFilter
        };

        if (dlg.ShowDialog() != true) return;
        await LoadLeftFileCoreAsync(dlg.FileName);
        RecomputeDiff();
    }

    [RelayCommand]
    private async Task BrowseRightFileAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Chọn File Hợp đồng Cần Đối chiếu / Sửa (Phải)",
            Filter = UniversalContractDocumentService.SupportedOpenFilter
        };

        if (dlg.ShowDialog() != true) return;
        await LoadRightFileCoreAsync(dlg.FileName);
        RecomputeDiff();
    }

    [RelayCommand]
    private void SwapSides()
    {
        (LeftFilePath, RightFilePath) = (RightFilePath, LeftFilePath);
        (LeftFileLabel, RightFileLabel) = (RightFileLabel, LeftFileLabel);
        (LeftMethodBadge, RightMethodBadge) = (RightMethodBadge, LeftMethodBadge);
        (LeftFullText, RightFullText) = (RightFullText, LeftFullText);
        OnPropertyChanged(nameof(WindowTitle));
        RecomputeDiff();
        StatusMessage = "Đã hoán đổi vị trí File Trái và File Phải.";
    }

    [RelayCommand]
    public void RecomputeDiff()
    {
        int prevRowIdx = SelectedRow?.RowIndex ?? -1;
        ContractStudioDiffResult result = _diffService.CompareForStudio(LeftFullText, RightFullText);
        _allRows = result.Rows.ToList();
        _changeIndices = result.ChangeIndices;
        _changeCursor = -1;

        MatchedCount = result.MatchedCount;
        DifferentCount = result.DifferentCount;
        MissingCount = result.MissingCount;

        RebuildVisibleRows();

        if (prevRowIdx >= 0)
        {
            SelectedRow = VisibleRows.FirstOrDefault(r => r.RowIndex == prevRowIdx)
                          ?? VisibleRows.FirstOrDefault();
        }

        StatusMessage = $"Đối chiếu hoàn tất: {MatchedCount} dòng giống nhau (xanh), {DifferentCount} dòng khác nhau (đỏ), {MissingCount} dòng thiếu 1 bên (vàng).";
    }

    public Task LoadDroppedFileAsync(bool isLeft, string filePath) =>
        isLeft ? LoadLeftAndRecompareAsync(filePath) : LoadRightAndRecompareAsync(filePath);

    private async Task LoadLeftAndRecompareAsync(string filePath)
    {
        await LoadLeftFileCoreAsync(filePath);
        _undoHistory.Clear();
        CanUndoCompare = false;
        HasUnsavedChanges = false;
        RecomputeDiff();
    }

    private async Task LoadRightAndRecompareAsync(string filePath)
    {
        await LoadRightFileCoreAsync(filePath);
        _undoHistory.Clear();
        CanUndoCompare = false;
        HasUnsavedChanges = false;
        RecomputeDiff();
    }

    [RelayCommand]
    public void RefreshTemplateLibrary()
    {
        Templates.Clear();
        foreach (ContractTemplateItem t in _templateLibrary.ListTemplates())
        {
            Templates.Add(t);
        }

        if (SelectedTemplate is null && Templates.Count > 0)
        {
            SelectedTemplate = Templates[0];
        }
    }

    [RelayCommand]
    private async Task LoadSelectedTemplateToLeftAsync()
    {
        if (SelectedTemplate is null || !File.Exists(SelectedTemplate.FilePath))
        {
            StatusMessage = "Chọn một hợp đồng mẫu trong thư viện trước khi nạp.";
            return;
        }

        await LoadLeftAndRecompareAsync(SelectedTemplate.FilePath);
    }

    [RelayCommand]
    private async Task SaveLeftAsTemplateAsync()
    {
        if (string.IsNullOrWhiteSpace(LeftFullText))
        {
            StatusMessage = "Khung Trái chưa có nội dung để lưu làm Mẫu công ty.";
            return;
        }

        string baseName = string.IsNullOrWhiteSpace(LeftFilePath)
            ? $"MauHopDong_{DateTime.Now:yyyyMMdd_HHmm}"
            : Path.GetFileNameWithoutExtension(LeftFilePath);

        ContractTemplateItem saved = File.Exists(LeftFilePath)
            ? await _templateLibrary.SaveTemplateFromFileAsync(LeftFilePath, baseName)
            : await _templateLibrary.SaveTemplateFromTextAsync(baseName, LeftFullText);

        RefreshTemplateLibrary();
        SelectedTemplate = Templates.FirstOrDefault(x => string.Equals(x.FilePath, saved.FilePath, StringComparison.OrdinalIgnoreCase));
        StatusMessage = $"Đã lưu mẫu '{saved.DisplayLabel}' vào Thư viện Mẫu Pháp chế.";
    }

    [RelayCommand]
    private void DeleteSelectedTemplate()
    {
        if (SelectedTemplate is null) return;
        string name = SelectedTemplate.DisplayLabel;
        if (_templateLibrary.DeleteTemplate(SelectedTemplate.FilePath))
        {
            RefreshTemplateLibrary();
            StatusMessage = $"Đã xóa mẫu '{name}' khỏi Thư viện Mẫu.";
        }
    }

    [RelayCommand]
    private void UndoCompareEdit()
    {
        if (_undoHistory.Count == 0) return;
        (string left, string right) = _undoHistory.Pop();
        CanUndoCompare = _undoHistory.Count > 0;
        LeftFullText = left;
        RightFullText = right;
        HasUnsavedChanges = true;
        RecomputeDiff();
        StatusMessage = "Đã hoàn tác chỉnh sửa hợp đồng gần nhất.";
    }

    private void PushUndoSnapshot()
    {
        _undoHistory.Push((LeftFullText, RightFullText));
        CanUndoCompare = true;
        HasUnsavedChanges = true;
    }

    [RelayCommand]
    private void NextChange() => JumpChange(1);

    [RelayCommand]
    private void PreviousChange() => JumpChange(-1);

    [RelayCommand]
    private void ApplyLeftRowEdit()
    {
        if (SelectedRow is null)
        {
            StatusMessage = "Chọn một dòng trên khung so sánh để chỉnh sửa.";
            return;
        }

        PushUndoSnapshot();
        LeftFullText = ApplyLineMutation(LeftFullText, SelectedRow.LeftLineNumber, EditLeftLineText, insertAtEndIfMissing: true);
        RecomputeDiff();
        StatusMessage = "Đã cập nhật nội dung dòng ở File Trái và đối chiếu lại.";
    }

    [RelayCommand]
    private void ApplyRightRowEdit()
    {
        if (SelectedRow is null)
        {
            StatusMessage = "Chọn một dòng trên khung so sánh để chỉnh sửa.";
            return;
        }

        PushUndoSnapshot();
        RightFullText = ApplyLineMutation(RightFullText, SelectedRow.RightLineNumber, EditRightLineText, insertAtEndIfMissing: true);
        RecomputeDiff();
        StatusMessage = "Đã cập nhật nội dung dòng ở File Phải và đối chiếu lại.";
    }

    [RelayCommand]
    private void CopyLeftToRight()
    {
        if (SelectedRow is null)
        {
            return;
        }

        PushUndoSnapshot();
        if (SelectedRow.Status == ContractCompareStatus.MissingInLeft)
        {
            RightFullText = RemoveLine(RightFullText, SelectedRow.RightLineNumber);
        }
        else if (SelectedRow.Status == ContractCompareStatus.MissingInRight)
        {
            RightFullText = InsertLineNear(RightFullText, SelectedRow.LeftLineNumber ?? 1, SelectedRow.LeftText);
        }
        else
        {
            RightFullText = ApplyLineMutation(RightFullText, SelectedRow.RightLineNumber, SelectedRow.LeftText, insertAtEndIfMissing: true);
        }

        RecomputeDiff();
        StatusMessage = "Đã đồng bộ điều khoản từ File Mẫu (Trái) sang File Phải.";
    }

    [RelayCommand]
    private void CopyRightToLeft()
    {
        if (SelectedRow is null)
        {
            return;
        }

        PushUndoSnapshot();
        if (SelectedRow.Status == ContractCompareStatus.MissingInRight)
        {
            LeftFullText = RemoveLine(LeftFullText, SelectedRow.LeftLineNumber);
        }
        else if (SelectedRow.Status == ContractCompareStatus.MissingInLeft)
        {
            LeftFullText = InsertLineNear(LeftFullText, SelectedRow.RightLineNumber ?? 1, SelectedRow.RightText);
        }
        else
        {
            LeftFullText = ApplyLineMutation(LeftFullText, SelectedRow.LeftLineNumber, SelectedRow.RightText, insertAtEndIfMissing: true);
        }

        RecomputeDiff();
        StatusMessage = "Đã đồng bộ điều khoản từ File Phải sang File Mẫu (Trái).";
    }

    [RelayCommand]
    private void DeleteRightRow()
    {
        if (SelectedRow is null || SelectedRow.RightLineNumber is null)
        {
            StatusMessage = "Dòng đang chọn không tồn tại ở File Phải.";
            return;
        }

        PushUndoSnapshot();
        RightFullText = RemoveLine(RightFullText, SelectedRow.RightLineNumber);
        RecomputeDiff();
        StatusMessage = "Đã xóa dòng đang chọn ở File Phải.";
    }

    [RelayCommand]
    private async Task SaveLeftFileAsync()
    {
        await SaveSideFileAsync(isLeft: true);
    }

    [RelayCommand]
    private async Task SaveRightFileAsync()
    {
        await SaveSideFileAsync(isLeft: false);
    }

    [RelayCommand]
    private async Task ExportTrackChangesDocxAsync()
    {
        var dlg = new SaveFileDialog
        {
            Title = "Xuất Word Track Changes giữ định dạng (Redline Pháp chế)",
            Filter = "Word Document (*.docx)|*.docx",
            FileName = $"TrackChanges_{DateTime.Now:yyyyMMdd_HHmm}.docx"
        };

        if (dlg.ShowDialog() != true) return;
        IsBusy = true;
        try
        {
            await _exporter.ExportTrackChangesDocxAsync(
                LeftFilePath,
                dlg.FileName,
                LeftFullText,
                RightFullText);
            StatusMessage = $"Đã xuất Word Track Changes (giữ nguyên định dạng gốc): {dlg.FileName}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi xuất Track Changes: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportCompareHtmlAsync()
    {
        ContractDiffResult legacy = _diffService.CompareTexts(LeftFullText, RightFullText);
        var dlg = new SaveFileDialog
        {
            Title = "Xuất Báo cáo Đối chiếu Hợp đồng (HTML)",
            Filter = "HTML Report (*.html)|*.html",
            FileName = $"DoiChieuHopDong_{DateTime.Now:yyyyMMdd_HHmm}.html"
        };

        if (dlg.ShowDialog() != true) return;
        await _exporter.ExportHtmlReportAsync(
            dlg.FileName,
            WindowTitle,
            LeftFileLabel,
            RightFileLabel,
            legacy,
            $"Giống: {MatchedCount} | Khác: {DifferentCount} | Thiếu 1 bên: {MissingCount}");

        StatusMessage = $"Đã xuất báo cáo HTML: {dlg.FileName}";
    }

    [RelayCommand]
    private async Task ExportCompareDocxAsync()
    {
        ContractDiffResult legacy = _diffService.CompareTexts(LeftFullText, RightFullText);
        var dlg = new SaveFileDialog
        {
            Title = "Xuất Báo cáo Đối chiếu Hợp đồng (Word .docx)",
            Filter = "Word Document (*.docx)|*.docx",
            FileName = $"DoiChieuHopDong_{DateTime.Now:yyyyMMdd_HHmm}.docx"
        };

        if (dlg.ShowDialog() != true) return;
        await _exporter.ExportDocxReportAsync(
            dlg.FileName,
            WindowTitle,
            LeftFileLabel,
            RightFileLabel,
            legacy,
            $"Giống: {MatchedCount} | Khác: {DifferentCount} | Thiếu 1 bên: {MissingCount}");

        StatusMessage = $"Đã xuất báo cáo Word (.docx): {dlg.FileName}";
    }

    private async Task LoadLeftFileCoreAsync(string filePath)
    {
        IsBusy = true;
        StatusMessage = $"Đang đọc File Mẫu: {Path.GetFileName(filePath)} (tự động OCR tiếng Việt nếu là PDF scan)...";
        try
        {
            ExtractedContractDocument doc = await _docService.LoadDocumentAsync(filePath);
            LeftFilePath = doc.FilePath;
            LeftFileLabel = doc.FileName;
            LeftMethodBadge = doc.ExtractionMethod;
            LeftFullText = doc.JoinedText;
            OnPropertyChanged(nameof(WindowTitle));
            StatusMessage = $"Đã tải File Mẫu ({doc.ExtractionMethod}): {doc.FileName}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Không đọc được File Trái: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadRightFileCoreAsync(string filePath)
    {
        IsBusy = true;
        StatusMessage = $"Đang đọc File Đối chiếu: {Path.GetFileName(filePath)} (tự động OCR tiếng Việt nếu là PDF scan)...";
        try
        {
            ExtractedContractDocument doc = await _docService.LoadDocumentAsync(filePath);
            RightFilePath = doc.FilePath;
            RightFileLabel = doc.FileName;
            RightMethodBadge = doc.ExtractionMethod;
            RightFullText = doc.JoinedText;
            OnPropertyChanged(nameof(WindowTitle));
            StatusMessage = $"Đã tải File Đối chiếu ({doc.ExtractionMethod}): {doc.FileName}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Không đọc được File Phải: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveSideFileAsync(bool isLeft)
    {
        string existing = isLeft ? LeftFilePath : RightFilePath;
        string content = isLeft ? LeftFullText : RightFullText;
        string defaultName = string.IsNullOrWhiteSpace(existing)
            ? (isLeft ? $"HopDongMau_{DateTime.Now:yyyyMMdd}.docx" : $"HopDongDaSua_{DateTime.Now:yyyyMMdd}.docx")
            : $"{Path.GetFileNameWithoutExtension(existing)}_edited{GetPreferredSaveExtension(existing)}";

        var dlg = new SaveFileDialog
        {
            Title = isLeft ? "Lưu File Hợp đồng Trái" : "Lưu File Hợp đồng Phải",
            Filter = UniversalContractDocumentService.SupportedSaveFilter,
            FileName = defaultName
        };

        if (dlg.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            await _docService.SaveDocumentAsync(dlg.FileName, content, Path.GetFileNameWithoutExtension(dlg.FileName));
            if (isLeft)
            {
                LeftFilePath = dlg.FileName;
                LeftFileLabel = Path.GetFileName(dlg.FileName);
            }
            else
            {
                RightFilePath = dlg.FileName;
                RightFileLabel = Path.GetFileName(dlg.FileName);
            }

            HasUnsavedChanges = false;
            OnPropertyChanged(nameof(WindowTitle));
            StatusMessage = $"Đã lưu tệp thành công: {dlg.FileName}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi lưu tệp: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RebuildVisibleRows()
    {
        VisibleRows.Clear();
        IEnumerable<ContractCompareRow> seq = ShowChangesOnly
            ? _allRows.Where(r => r.Status != ContractCompareStatus.Matched)
            : _allRows;

        foreach (ContractCompareRow row in seq)
        {
            VisibleRows.Add(row);
        }
    }

    private void JumpChange(int step)
    {
        if (_changeIndices.Count == 0)
        {
            StatusMessage = "Không có điểm khác biệt nào giữa 2 hợp đồng.";
            return;
        }

        if (_changeCursor < 0)
        {
            _changeCursor = step > 0 ? 0 : _changeIndices.Count - 1;
        }
        else
        {
            _changeCursor = (_changeCursor + step + _changeIndices.Count) % _changeIndices.Count;
        }

        int targetRowIndex = _changeIndices[_changeCursor];
        ContractCompareRow? match = VisibleRows.FirstOrDefault(r => r.RowIndex == targetRowIndex);
        if (match is not null)
        {
            SelectedRow = match;
            StatusMessage = $"Khác biệt {_changeCursor + 1}/{_changeIndices.Count} — Dòng #{match.RowIndex + 1} ({match.StatusBadge}).";
        }
    }

    private static string ApplyLineMutation(string fullText, int? oneBasedLineNumber, string newLineText, bool insertAtEndIfMissing)
    {
        var lines = UniversalContractDocumentService.SplitNormalizedLines(fullText).ToList();
        if (oneBasedLineNumber is int ln && ln >= 1 && ln <= lines.Count)
        {
            lines[ln - 1] = newLineText ?? string.Empty;
        }
        else if (insertAtEndIfMissing)
        {
            lines.Add(newLineText ?? string.Empty);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string InsertLineNear(string fullText, int preferredOneBasedLine, string text)
    {
        var lines = UniversalContractDocumentService.SplitNormalizedLines(fullText).ToList();
        int idx = Math.Clamp(preferredOneBasedLine - 1, 0, lines.Count);
        lines.Insert(idx, text ?? string.Empty);
        return string.Join(Environment.NewLine, lines);
    }

    private static string RemoveLine(string fullText, int? oneBasedLineNumber)
    {
        if (oneBasedLineNumber is not int ln)
        {
            return fullText;
        }

        var lines = UniversalContractDocumentService.SplitNormalizedLines(fullText).ToList();
        if (ln >= 1 && ln <= lines.Count)
        {
            lines.RemoveAt(ln - 1);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string GetPreferredSaveExtension(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".docx" or ".pdf" or ".txt" ? ext : ".docx";
    }
}
