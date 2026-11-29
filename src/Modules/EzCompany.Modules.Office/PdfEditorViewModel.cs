using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace EzCompany.Modules.Office;

public sealed record PdfThumbnailItem(
    int PageNumber,
    BitmapImage? Thumbnail,
    string Label);

public sealed partial class PdfEditorViewModel : ObservableObject
{
    private readonly LocalPdfStudioService _pdfService;
    private readonly PdfPageRendererService _renderer;
    private readonly VietnameseOcrService _ocrService;
    private readonly DocumentPerspectiveService _perspective;

    private string _workingPdfPath = string.Empty;
    private readonly Stack<string> _undoSnapshots = new();
    private readonly List<string> _tempFilesToClean = [];
    private CancellationTokenSource? _ocrCts;

    public PdfEditorViewModel(
        LocalPdfStudioService pdfService,
        PdfPageRendererService renderer,
        VietnameseOcrService ocrService,
        DocumentPerspectiveService perspective)
    {
        _pdfService = pdfService;
        _renderer = renderer;
        _ocrService = ocrService;
        _perspective = perspective;
    }

    public event EventHandler? QuadGeometryChanged;
    public event EventHandler? TextOverlaysChanged;

    public ObservableCollection<PdfThumbnailItem> Pages { get; } = [];
    public ObservableCollection<PdfPageTextBlock> TextBlocks { get; } = [];

    public IReadOnlyList<string> StandardPageSizes { get; } = ["A4Portrait", "A4Landscape", "Letter"];

    [ObservableProperty] private string _originalFilePath = string.Empty;
    [ObservableProperty] private bool _saveToVault = true;
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isOcrRunning;
    [ObservableProperty] private bool _showTextBlockOverlays = true;
    [ObservableProperty] private string _statusMessage = "Đang khởi tạo trình chỉnh sửa PDF...";

    [ObservableProperty] private PdfThumbnailItem? _selectedPage;
    [ObservableProperty] private BitmapImage? _currentPageImage;
    [ObservableProperty] private double _zoomPercent = 100.0;

    // Placement coordinates (0..100%)
    [ObservableProperty] private double _placementXPercent = 12.0;
    [ObservableProperty] private double _placementYPercent = 12.0;

    // Tab 1: Text Edit & Insert
    [ObservableProperty] private PdfPageTextBlock? _selectedTextBlock;
    [ObservableProperty] private string _editBlockText = string.Empty;
    [ObservableProperty] private double _editBlockFontSize = 12.0;
    [ObservableProperty] private bool _editBlockBold;
    [ObservableProperty] private string _editBlockTextColorHex = "#111827";
    [ObservableProperty] private string _editBlockCoverColorHex = "#FFFFFF";

    [ObservableProperty] private string _insertTextContent = string.Empty;
    [ObservableProperty] private double _insertTextFontSize = 13.0;
    [ObservableProperty] private bool _insertTextBold;
    [ObservableProperty] private string _insertTextColorHex = "#111827";

    // Tab 2: Insert Image / Signature
    [ObservableProperty] private string _insertImagePath = string.Empty;
    [ObservableProperty] private double _insertImageWidthPercent = 24.0;
    [ObservableProperty] private bool _removeStampWhiteBackground = true;

    public event EventHandler<int>? RequestInspectorTabSwitch;

    // Tab 3: Perspective & A4 Straighten
    [ObservableProperty] private bool _isPerspectiveMode;
    [ObservableProperty] private double _quadTopLeftX = 0.05;
    [ObservableProperty] private double _quadTopLeftY = 0.05;
    [ObservableProperty] private double _quadTopRightX = 0.95;
    [ObservableProperty] private double _quadTopRightY = 0.05;
    [ObservableProperty] private double _quadBottomRightX = 0.95;
    [ObservableProperty] private double _quadBottomRightY = 0.95;
    [ObservableProperty] private double _quadBottomLeftX = 0.05;
    [ObservableProperty] private double _quadBottomLeftY = 0.95;
    [ObservableProperty] private double _fineRotationDegrees;
    [ObservableProperty] private bool _enhanceWhitePaper = true;
    [ObservableProperty] private bool _straightenToLandscape;

    // Tab 4: Format, Watermark & Cut
    [ObservableProperty] private string _selectedTargetPageSize = "A4Portrait";
    [ObservableProperty] private bool _standardizeAllPages = true;
    [ObservableProperty] private string _watermarkText = "TÀI LIỆU NỘI BỘ";
    [ObservableProperty] private double _watermarkOpacity = 0.25;
    [ObservableProperty] private string _extractRangeSpec = "1";

    // Tab 5: Offline Vietnamese OCR
    [ObservableProperty] private bool _forceOcrScan;
    [ObservableProperty] private string _ocrResultText = string.Empty;
    [ObservableProperty] private string _ocrSummaryBadge = "Sẵn sàng quét OCR Tiếng Việt (Tesseract 5 LSTM Offline)";

    public string WindowTitle =>
        $"Trình chỉnh sửa PDF — {(string.IsNullOrWhiteSpace(OriginalFilePath) ? "Tài liệu mới" : Path.GetFileName(OriginalFilePath))}{(HasUnsavedChanges ? " *" : string.Empty)}";

    public double RenderDisplayWidth => Math.Round(595.0 * (ZoomPercent / 100.0), 1);

    partial void OnZoomPercentChanged(double value)
    {
        OnPropertyChanged(nameof(RenderDisplayWidth));
        QuadGeometryChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnHasUnsavedChangesChanged(bool value) => OnPropertyChanged(nameof(WindowTitle));
    partial void OnOriginalFilePathChanged(string value) => OnPropertyChanged(nameof(WindowTitle));

    partial void OnIsPerspectiveModeChanged(bool value) => QuadGeometryChanged?.Invoke(this, EventArgs.Empty);

    partial void OnSelectedPageChanged(PdfThumbnailItem? value)
    {
        if (value is not null)
        {
            ExtractRangeSpec = value.PageNumber.ToString();
            _ = LoadCurrentPageDetailAsync(value.PageNumber);
        }
    }

    partial void OnSelectedTextBlockChanged(PdfPageTextBlock? value)
    {
        if (value is null) return;
        EditBlockText = value.Text;
        EditBlockFontSize = Math.Clamp(Math.Round(value.FontSizePt, 1), 8.0, 48.0);
        PlacementXPercent = Math.Round(value.XPercent, 1);
        PlacementYPercent = Math.Round(value.YPercent, 1);
    }

    public async Task LoadPdfAsync(string filePath)
    {
        if (!File.Exists(filePath))
        {
            StatusMessage = $"Không tìm thấy tệp PDF: {filePath}";
            return;
        }

        IsBusy = true;
        StatusMessage = $"Đang mở {Path.GetFileName(filePath)}...";
        try
        {
            OriginalFilePath = Path.GetFullPath(filePath);
            _workingPdfPath = CreateTempPdfPath("work");
            File.Copy(OriginalFilePath, _workingPdfPath, overwrite: true);
            _undoSnapshots.Clear();
            CanUndo = false;
            HasUnsavedChanges = false;

            await ReloadPagesAndSelectAsync(preferredPageOneBased: 1);
            StatusMessage = $"Đã mở {Path.GetFileName(OriginalFilePath)} ({Pages.Count} trang). Nhấn lên trang để chọn vị trí chèn chữ/ảnh hoặc bật khung 4 góc để căn chỉnh A4.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi mở PDF: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void SetPlacementFromClick(double normalizedX, double normalizedY)
    {
        PlacementXPercent = Math.Round(Math.Clamp(normalizedX * 100.0, 1.0, 95.0), 1);
        PlacementYPercent = Math.Round(Math.Clamp(normalizedY * 100.0, 1.0, 95.0), 1);
        StatusMessage = $"Đã chọn vị trí chèn tại X={PlacementXPercent:F1}%, Y={PlacementYPercent:F1}%.";
    }

    public void UpdateQuadCorner(int cornerIndex, double normalizedX, double normalizedY)
    {
        double nx = Math.Clamp(normalizedX, 0.0, 1.0);
        double ny = Math.Clamp(normalizedY, 0.0, 1.0);
        switch (cornerIndex)
        {
            case 0: QuadTopLeftX = nx; QuadTopLeftY = ny; break;
            case 1: QuadTopRightX = nx; QuadTopRightY = ny; break;
            case 2: QuadBottomRightX = nx; QuadBottomRightY = ny; break;
            case 3: QuadBottomLeftX = nx; QuadBottomLeftY = ny; break;
        }

        QuadGeometryChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task AddBlankPageAsync()
    {
        if (!EnsureWorkingFile()) return;
        int insertAt = (SelectedPage?.PageNumber ?? Pages.Count) + 1;
        await RunMutationAsync(
            nextOut => _pdfService.InsertBlankPageAsync(_workingPdfPath, insertAt, SelectedTargetPageSize, nextOut, saveToVault: false),
            preferredPage: insertAt,
            successMessage: $"Đã thêm 1 trang trắng ({SelectedTargetPageSize}) tại trang {insertAt}.");
    }

    [RelayCommand]
    private async Task MergeAnotherPdfAsync()
    {
        if (!EnsureWorkingFile()) return;
        var dlg = new OpenFileDialog
        {
            Title = "Chọn 1 hoặc nhiều tệp PDF để gộp thêm vào cuối",
            Filter = "PDF Files (*.pdf)|*.pdf",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;

        var inputs = new List<string> { _workingPdfPath };
        inputs.AddRange(dlg.FileNames);

        await RunMutationAsync(
            nextOut => _pdfService.MergePdfsAsync(inputs, nextOut, saveToVault: false),
            preferredPage: SelectedPage?.PageNumber ?? 1,
            successMessage: $"Đã gộp thêm {dlg.FileNames.Length} tệp PDF.");
    }

    [RelayCommand]
    private async Task AddImagePagesAsync()
    {
        if (!EnsureWorkingFile()) return;
        var dlg = new OpenFileDialog
        {
            Title = "Chọn ảnh chụp / scan (PNG/JPG) thêm thành trang PDF",
            Filter = "Hình ảnh (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;

        int insertAt = (SelectedPage?.PageNumber ?? Pages.Count) + 1;
        await RunMutationAsync(
            async nextOut =>
            {
                string current = _workingPdfPath;
                int pos = insertAt;
                for (int i = 0; i < dlg.FileNames.Length; i++)
                {
                    string stepOut = i == dlg.FileNames.Length - 1 ? nextOut : CreateTempPdfPath($"imgstep_{i}");
                    await _pdfService.InsertImagePageAsync(current, dlg.FileNames[i], pos, fitToA4: true, stepOut, saveToVault: false);
                    current = stepOut;
                    pos++;
                }
            },
            preferredPage: insertAt,
            successMessage: $"Đã chèn {dlg.FileNames.Length} trang ảnh vào PDF.");
    }

    [RelayCommand]
    private async Task MovePageUpAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null || SelectedPage.PageNumber <= 1) return;
        int cur = SelectedPage.PageNumber;
        var order = Enumerable.Range(1, Pages.Count).ToList();
        (order[cur - 2], order[cur - 1]) = (order[cur - 1], order[cur - 2]);

        await RunMutationAsync(
            nextOut => _pdfService.ReorderPagesAsync(_workingPdfPath, order, nextOut, saveToVault: false),
            preferredPage: cur - 1,
            successMessage: $"Đã đưa trang {cur} lên vị trí {cur - 1}.");
    }

    [RelayCommand]
    private async Task MovePageDownAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null || SelectedPage.PageNumber >= Pages.Count) return;
        int cur = SelectedPage.PageNumber;
        var order = Enumerable.Range(1, Pages.Count).ToList();
        (order[cur - 1], order[cur]) = (order[cur], order[cur - 1]);

        await RunMutationAsync(
            nextOut => _pdfService.ReorderPagesAsync(_workingPdfPath, order, nextOut, saveToVault: false),
            preferredPage: cur + 1,
            successMessage: $"Đã chuyển trang {cur} xuống vị trí {cur + 1}.");
    }

    [RelayCommand]
    private async Task RotateCurrentPageAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        int cur = SelectedPage.PageNumber;
        await RunSinglePageMutationAsync(
            cur,
            nextOut => _pdfService.RotatePdfAsync(_workingPdfPath, 90, cur.ToString(), nextOut, saveToVault: false),
            successMessage: $"Đã xoay trang {cur} sang phải 90°.");
    }

    [RelayCommand]
    private async Task DeleteCurrentPageAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        if (Pages.Count <= 1)
        {
            StatusMessage = "PDF chỉ còn 1 trang duy nhất, không thể xóa thêm.";
            return;
        }

        int cur = SelectedPage.PageNumber;
        int nextSelection = Math.Max(1, cur - 1);
        await RunMutationAsync(
            nextOut => _pdfService.DeletePagesAsync(_workingPdfPath, [cur], nextOut, saveToVault: false),
            preferredPage: nextSelection,
            successMessage: $"Đã xóa trang {cur}.");
    }

    [RelayCommand]
    private async Task ExtractPagesRangeAsync()
    {
        if (!EnsureWorkingFile()) return;
        var dlg = new SaveFileDialog
        {
            Title = "Lưu các trang đã cắt thành tệp PDF riêng",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"CatTrang_{Path.GetFileNameWithoutExtension(OriginalFilePath)}_{DateTime.Now:HHmm}.pdf"
        };
        if (dlg.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            PdfOperationResult res = await _pdfService.SplitPdfAsync(_workingPdfPath, ExtractRangeSpec, dlg.FileName, SaveToVault);
            StatusMessage = $"Đã cắt {res.PageCount} trang ({ExtractRangeSpec}) ra tệp: {res.OutputPath}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi cắt trang: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyReplaceSelectedTextAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null || SelectedTextBlock is null)
        {
            StatusMessage = "Chọn một khối chữ trong danh sách bên phải trước khi sửa tại chỗ.";
            return;
        }

        int cur = SelectedPage.PageNumber;
        PdfPageTextBlock block = SelectedTextBlock;
        await RunSinglePageMutationAsync(
            cur,
            nextOut => _pdfService.ReplaceTextRegionOnPdfAsync(
                _workingPdfPath, cur,
                block.XPercent, block.YPercent, block.WidthPercent, block.HeightPercent,
                EditBlockText, EditBlockFontSize, EditBlockBold,
                EditBlockTextColorHex, EditBlockCoverColorHex,
                nextOut, saveToVault: false),
            successMessage: $"Đã cập nhật khối chữ tại trang {cur}.");
    }

    [RelayCommand]
    private async Task ApplyInsertTextAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        if (string.IsNullOrWhiteSpace(InsertTextContent))
        {
            StatusMessage = "Nhập nội dung chữ cần chèn vào trang PDF.";
            return;
        }

        int cur = SelectedPage.PageNumber;
        await RunSinglePageMutationAsync(
            cur,
            nextOut => _pdfService.InsertTextOnPdfAsync(
                _workingPdfPath, cur,
                InsertTextContent, PlacementXPercent, PlacementYPercent,
                InsertTextFontSize, InsertTextBold, InsertTextColorHex,
                nextOut, saveToVault: false),
            successMessage: $"Đã chèn chữ tại trang {cur} (X={PlacementXPercent:F0}%, Y={PlacementYPercent:F0}%).");
    }

    [RelayCommand]
    private void BrowseInsertImage()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Chọn ảnh / chữ ký / con dấu để chèn",
            Filter = "Hình ảnh (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"
        };
        if (dlg.ShowDialog() == true)
        {
            InsertImagePath = dlg.FileName;
        }
    }

    [RelayCommand]
    private async Task ApplyInsertImageAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        if (!File.Exists(InsertImagePath))
        {
            StatusMessage = "Vui lòng chọn tệp ảnh cần chèn trước.";
            return;
        }

        int cur = SelectedPage.PageNumber;
        string stampSource = InsertImagePath;
        if (RemoveStampWhiteBackground)
        {
            byte[] rawBytes = await File.ReadAllBytesAsync(InsertImagePath);
            byte[] cleanPng = await Task.Run(() => _perspective.RemoveWhiteBackgroundToTransparentPng(rawBytes));
            stampSource = Path.Combine(Path.GetTempPath(), $"ezpdf_stamp_{Guid.NewGuid():N}.png");
            _tempFilesToClean.Add(stampSource);
            await File.WriteAllBytesAsync(stampSource, cleanPng);
        }

        await RunSinglePageMutationAsync(
            cur,
            nextOut => _pdfService.StampImageOnPdfAsync(
                _workingPdfPath, stampSource, nextOut,
                cur, PlacementXPercent, PlacementYPercent, InsertImageWidthPercent, saveToVault: false),
            successMessage: RemoveStampWhiteBackground
                ? $"Đã tách nền trắng & chèn ảnh/con dấu tại trang {cur} (X={PlacementXPercent:F0}%, Y={PlacementYPercent:F0}%)."
                : $"Đã chèn ảnh tại trang {cur} (X={PlacementXPercent:F0}%, Y={PlacementYPercent:F0}%).");
    }

    [RelayCommand]
    private async Task AutoDetectA4CornersAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        int cur = SelectedPage.PageNumber;
        IsBusy = true;
        StatusMessage = $"Đang tự nhận diện 4 góc trang giấy A4 trên trang {cur}...";
        try
        {
            DocumentQuad quad = await Task.Run(() =>
            {
                byte[] png = _renderer.RenderPageToPngBytes(_workingPdfPath, cur, dpi: 180);
                return _perspective.AutoDetectDocumentQuad(png);
            });

            QuadTopLeftX = quad.TopLeft.X;
            QuadTopLeftY = quad.TopLeft.Y;
            QuadTopRightX = quad.TopRight.X;
            QuadTopRightY = quad.TopRight.Y;
            QuadBottomRightX = quad.BottomRight.X;
            QuadBottomRightY = quad.BottomRight.Y;
            QuadBottomLeftX = quad.BottomLeft.X;
            QuadBottomLeftY = quad.BottomLeft.Y;
            IsPerspectiveMode = true;
            QuadGeometryChanged?.Invoke(this, EventArgs.Empty);

            StatusMessage = "Đã nhận diện 4 góc giấy. Bạn có thể kéo tinh chỉnh 4 điểm tròn xanh rồi nhấn 'Căn chỉnh thành A4 chuẩn'.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Không thể tự nhận diện góc giấy: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task AutoDetectDeskewAngleAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        int cur = SelectedPage.PageNumber;
        IsBusy = true;
        StatusMessage = $"Đang phân tích độ nghiêng ảnh chụp trang {cur}...";
        try
        {
            double angle = await Task.Run(() =>
            {
                byte[] png = _renderer.RenderPageToPngBytes(_workingPdfPath, cur, dpi: 180);
                return _perspective.DetectSkewAngleDegrees(png);
            });

            FineRotationDegrees = angle;
            StatusMessage = $"Phát hiện độ nghiêng {angle:+0.0;-0.0;0.0}°. Nhấn 'Căn chỉnh thành A4 chuẩn' để làm phẳng.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi dò độ nghiêng: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ResetQuadCorners()
    {
        QuadTopLeftX = 0.05; QuadTopLeftY = 0.05;
        QuadTopRightX = 0.95; QuadTopRightY = 0.05;
        QuadBottomRightX = 0.95; QuadBottomRightY = 0.95;
        QuadBottomLeftX = 0.05; QuadBottomLeftY = 0.95;
        FineRotationDegrees = 0;
        QuadGeometryChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task ApplyStraightenToA4Async()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        int cur = SelectedPage.PageNumber;
        var quad = new DocumentQuad(
            new NormalizedPoint(QuadTopLeftX, QuadTopLeftY),
            new NormalizedPoint(QuadTopRightX, QuadTopRightY),
            new NormalizedPoint(QuadBottomRightX, QuadBottomRightY),
            new NormalizedPoint(QuadBottomLeftX, QuadBottomLeftY));

        await RunSinglePageMutationAsync(
            cur,
            async nextOut =>
            {
                byte[] straightenedPng = await Task.Run(() =>
                {
                    byte[] rawPng = _renderer.RenderPageToPngBytes(_workingPdfPath, cur, dpi: 240);
                    return _perspective.WarpQuadToStandardA4(
                        rawPng,
                        quad,
                        landscape: StraightenToLandscape,
                        fineRotateDegrees: FineRotationDegrees,
                        enhanceScan: EnhanceWhitePaper,
                        dpi: 180);
                });

                await _pdfService.ReplacePageWithImageAsync(_workingPdfPath, cur, straightenedPng, nextOut, StraightenToLandscape, saveToVault: false);
            },
            successMessage: $"Đã căn chỉnh trang {cur} thành khổ giấy A4 chuẩn (210×297mm).");

        ResetQuadCorners();
        IsPerspectiveMode = false;
    }

    [RelayCommand]
    private async Task StraightenAndOcrCurrentPageAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        if (!IsPerspectiveMode)
        {
            await AutoDetectA4CornersAsync();
        }

        await ApplyStraightenToA4Async();
        ForceOcrScan = true;
        RequestInspectorTabSwitch?.Invoke(this, 4);
        await RunOcrCurrentPageAsync();
    }

    [RelayCommand]
    private async Task StraightenAllPagesToA4Async()
    {
        if (!EnsureWorkingFile() || Pages.Count == 0) return;

        int total = Pages.Count;
        await RunMutationAsync(
            async nextOut =>
            {
                string currentPdf = _workingPdfPath;
                for (int p = 1; p <= total; p++)
                {
                    StatusMessage = $"Đang tự nhận diện & căn chỉnh A4 trang {p}/{total}...";
                    byte[] warpedPng = await Task.Run(() =>
                    {
                        byte[] rawPng = _renderer.RenderPageToPngBytes(currentPdf, p, dpi: 200);
                        DocumentQuad q = _perspective.AutoDetectDocumentQuad(rawPng);
                        double deskew = _perspective.DetectSkewAngleDegrees(rawPng);
                        return _perspective.WarpQuadToStandardA4(
                            rawPng,
                            q,
                            landscape: StraightenToLandscape,
                            fineRotateDegrees: deskew,
                            enhanceScan: EnhanceWhitePaper,
                            dpi: 180);
                    });

                    string stepOut = p == total ? nextOut : CreateTempPdfPath($"batch_a4_{p}");
                    await _pdfService.ReplacePageWithImageAsync(currentPdf, p, warpedPng, stepOut, StraightenToLandscape, saveToVault: false);
                    currentPdf = stepOut;
                }
            },
            preferredPage: SelectedPage?.PageNumber ?? 1,
            successMessage: $"Đã căn chỉnh hàng loạt toàn bộ {total} trang thành khổ A4 chuẩn.");

        ResetQuadCorners();
        IsPerspectiveMode = false;
    }

    [RelayCommand]
    private async Task ApplyStandardizeFormatAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        int cur = SelectedPage.PageNumber;
        string? range = StandardizeAllPages ? null : cur.ToString();
        await RunMutationAsync(
            nextOut => _pdfService.StandardizePageFormatAsync(_workingPdfPath, SelectedTargetPageSize, range, nextOut, saveToVault: false),
            preferredPage: cur,
            successMessage: $"Đã định dạng lại PDF sang chuẩn {SelectedTargetPageSize}.");
    }

    [RelayCommand]
    private async Task ApplyWatermarkAsync()
    {
        if (!EnsureWorkingFile()) return;
        var opts = new PdfWatermarkOptions(WatermarkText, IncludeTimestamp: true, IncludeUsername: true, Opacity: WatermarkOpacity);
        await RunMutationAsync(
            nextOut => _pdfService.WatermarkPdfAsync(_workingPdfPath, opts, nextOut, saveToVault: false),
            preferredPage: SelectedPage?.PageNumber ?? 1,
            successMessage: "Đã đóng dấu Watermark lên toàn bộ tài liệu.");
    }

    [RelayCommand]
    private async Task RunOcrCurrentPageAsync()
    {
        if (!EnsureWorkingFile() || SelectedPage is null) return;
        int cur = SelectedPage.PageNumber;
        _ocrCts?.Cancel();
        _ocrCts = new CancellationTokenSource();
        IsBusy = true;
        IsOcrRunning = true;
        OcrSummaryBadge = $"Đang quét OCR Tiếng Việt trang {cur}...";
        try
        {
            OcrPageResult res = await _ocrService.ExtractPdfPageAsync(_workingPdfPath, cur, forceOcr: ForceOcrScan, ct: _ocrCts.Token);
            OcrResultText = res.Text;
            OcrSummaryBadge = $"Trang {cur} • Nguồn: {res.Source} • Độ tin cậy: {res.ConfidencePercent:F1}% ({res.Text.Length} ký tự)";
            StatusMessage = $"Quét OCR trang {cur} thành công.";
        }
        catch (OperationCanceledException)
        {
            OcrSummaryBadge = "Đã hủy quét OCR.";
            StatusMessage = "Đã hủy thao tác quét OCR.";
        }
        catch (Exception ex)
        {
            OcrSummaryBadge = $"Lỗi OCR: {ex.Message}";
            StatusMessage = $"Lỗi quét OCR: {ex.Message}";
        }
        finally
        {
            IsOcrRunning = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunOcrWholeDocumentAsync()
    {
        if (!EnsureWorkingFile()) return;
        _ocrCts?.Cancel();
        _ocrCts = new CancellationTokenSource();
        IsBusy = true;
        IsOcrRunning = true;
        OcrSummaryBadge = $"Đang quét OCR toàn bộ {Pages.Count} trang...";
        try
        {
            var progress = new Progress<(int Current, int Total)>(p =>
            {
                OcrSummaryBadge = $"Đang quét trang {p.Current}/{p.Total}...";
            });

            OcrDocumentResult res = await _ocrService.ExtractPdfDocumentAsync(_workingPdfPath, forceOcr: ForceOcrScan, progress: progress, ct: _ocrCts.Token);
            OcrResultText = res.CombinedText;
            OcrSummaryBadge = $"Hoàn tất {res.Pages.Count} trang (OCR ảnh: {res.OcrPageCount}, Text-layer: {res.TextLayerPageCount}) • Tin cậy TB: {res.AverageConfidencePercent:F1}%";
            StatusMessage = $"Đã quét OCR toàn bộ {res.Pages.Count} trang PDF thành văn bản Tiếng Việt.";
        }
        catch (OperationCanceledException)
        {
            OcrSummaryBadge = "Đã hủy quét OCR.";
            StatusMessage = "Đã hủy quét OCR.";
        }
        catch (Exception ex)
        {
            OcrSummaryBadge = $"Lỗi OCR: {ex.Message}";
            StatusMessage = $"Lỗi quét OCR toàn bộ PDF: {ex.Message}";
        }
        finally
        {
            IsOcrRunning = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelOcr()
    {
        _ocrCts?.Cancel();
        StatusMessage = "Đang hủy tiến trình OCR / Searchable PDF...";
    }

    [RelayCommand]
    private async Task ExportSearchablePdfAsync()
    {
        if (!EnsureWorkingFile()) return;
        var dlg = new SaveFileDialog
        {
            Title = "Xuất Searchable PDF (Giữ ảnh gốc + Nhúng lớp chữ Tiếng Việt)",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(OriginalFilePath)}_Searchable.pdf"
        };
        if (dlg.ShowDialog() != true) return;

        _ocrCts?.Cancel();
        _ocrCts = new CancellationTokenSource();
        IsBusy = true;
        IsOcrRunning = true;
        OcrSummaryBadge = $"Đang tạo Searchable PDF ({Pages.Count} trang)...";
        try
        {
            var progress = new Progress<(int Current, int Total)>(p =>
            {
                OcrSummaryBadge = $"Đang nhúng chữ Tiếng Việt trang {p.Current}/{p.Total}...";
            });

            PdfOperationResult res = await _pdfService.ExportSearchablePdfAsync(
                _workingPdfPath,
                dlg.FileName,
                _ocrService,
                _renderer,
                saveToVault: SaveToVault,
                progress: progress,
                ct: _ocrCts.Token);

            OcrSummaryBadge = $"Đã xuất Searchable PDF ({res.PageCount} trang) — Tìm kiếm Ctrl+F được ngay!";
            StatusMessage = $"Đã tạo Searchable PDF giữ nguyên ảnh scan + lớp chữ Tiếng Việt: {res.OutputPath}";
        }
        catch (OperationCanceledException)
        {
            OcrSummaryBadge = "Đã hủy tạo Searchable PDF.";
            StatusMessage = "Đã hủy tạo Searchable PDF.";
        }
        catch (Exception ex)
        {
            OcrSummaryBadge = $"Lỗi tạo Searchable PDF: {ex.Message}";
            StatusMessage = $"Lỗi xuất Searchable PDF: {ex.Message}";
        }
        finally
        {
            IsOcrRunning = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CopyOcrText()
    {
        if (string.IsNullOrEmpty(OcrResultText))
        {
            StatusMessage = "Chưa có văn bản OCR để sao chép.";
            return;
        }

        Clipboard.SetText(OcrResultText);
        StatusMessage = "Đã sao chép văn bản OCR vào Clipboard.";
    }

    [RelayCommand]
    private async Task ExportOcrToTxtAsync()
    {
        if (string.IsNullOrWhiteSpace(OcrResultText))
        {
            StatusMessage = "Quét OCR trước khi xuất văn bản.";
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Lưu văn bản OCR (.txt)",
            Filter = "Text UTF-8 (*.txt)|*.txt",
            FileName = $"{Path.GetFileNameWithoutExtension(OriginalFilePath)}_OCR.txt"
        };
        if (dlg.ShowDialog() != true) return;

        await File.WriteAllTextAsync(dlg.FileName, OcrResultText, System.Text.Encoding.UTF8);
        StatusMessage = $"Đã xuất văn bản OCR (.txt): {dlg.FileName}";
    }

    [RelayCommand]
    private async Task ExportOcrToDocxAsync()
    {
        if (string.IsNullOrWhiteSpace(OcrResultText))
        {
            StatusMessage = "Quét OCR trước khi xuất file Word.";
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Xuất văn bản OCR sang Word (.docx)",
            Filter = "Word Document (*.docx)|*.docx",
            FileName = $"{Path.GetFileNameWithoutExtension(OriginalFilePath)}_OCR.docx"
        };
        if (dlg.ShowDialog() != true) return;

        await Task.Run(() => VietnameseOcrService.ExportTextToDocx(dlg.FileName, OcrResultText, Path.GetFileNameWithoutExtension(OriginalFilePath)));
        StatusMessage = $"Đã xuất văn bản OCR sang Word (.docx): {dlg.FileName}";
    }

    [RelayCommand]
    private async Task ExportOcrToPdfAsync()
    {
        if (string.IsNullOrWhiteSpace(OcrResultText))
        {
            StatusMessage = "Quét OCR trước khi tạo PDF văn bản mới.";
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Tạo PDF văn bản chuẩn từ kết quả OCR",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(OriginalFilePath)}_TextPDF.pdf"
        };
        if (dlg.ShowDialog() != true) return;

        await _pdfService.CreatePdfAsync(dlg.FileName, OcrResultText, "A4Portrait", SaveToVault);
        StatusMessage = $"Đã tạo PDF văn bản chuẩn: {dlg.FileName}";
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (_undoSnapshots.Count == 0) return;
        IsBusy = true;
        try
        {
            string prev = _undoSnapshots.Pop();
            CanUndo = _undoSnapshots.Count > 0;
            File.Copy(prev, _workingPdfPath, overwrite: true);
            HasUnsavedChanges = true;
            await ReloadPagesAndSelectAsync(SelectedPage?.PageNumber ?? 1);
            StatusMessage = "Đã hoàn tác bước chỉnh sửa gần nhất.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi hoàn tác: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveOverwriteAsync()
    {
        if (!EnsureWorkingFile()) return;
        if (string.IsNullOrWhiteSpace(OriginalFilePath))
        {
            await SaveAsNewPdfAsync();
            return;
        }

        IsBusy = true;
        try
        {
            await _pdfService.SaveAtomicCopyAsync(_workingPdfPath, OriginalFilePath, saveToVault: SaveToVault);
            HasUnsavedChanges = false;
            StatusMessage = $"Đã lưu đè an toàn thành công: {OriginalFilePath}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Không thể lưu đè (hãy thử 'Lưu thành PDF mới'): {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsNewPdfAsync()
    {
        if (!EnsureWorkingFile()) return;
        var dlg = new SaveFileDialog
        {
            Title = "Lưu tệp PDF đã chỉnh sửa",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(OriginalFilePath)}_edited.pdf"
        };
        if (dlg.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            PdfOperationResult res = await _pdfService.SaveAtomicCopyAsync(_workingPdfPath, dlg.FileName, SaveToVault);
            OriginalFilePath = dlg.FileName;
            HasUnsavedChanges = false;
            StatusMessage = $"Đã lưu PDF mới ({res.PageCount} trang): {res.OutputPath}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi lưu PDF mới: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void CleanupTempFiles()
    {
        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        _ocrCts = null;

        foreach (string path in _tempFilesToClean)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        _tempFilesToClean.Clear();
        _undoSnapshots.Clear();
    }

    private async Task RunSinglePageMutationAsync(int pageNumberOneBased, Func<string, Task> operation, string successMessage)
    {
        IsBusy = true;
        try
        {
            string snapshot = CreateTempPdfPath("undo");
            File.Copy(_workingPdfPath, snapshot, overwrite: true);

            string nextOut = CreateTempPdfPath("next");
            await operation(nextOut);

            _undoSnapshots.Push(snapshot);
            CanUndo = true;
            File.Copy(nextOut, _workingPdfPath, overwrite: true);
            HasUnsavedChanges = true;

            await RefreshSinglePageThumbnailAndDetailAsync(pageNumberOneBased);
            StatusMessage = successMessage;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Thao tác không thành công: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshSinglePageThumbnailAndDetailAsync(int pageNumberOneBased)
    {
        int idx = pageNumberOneBased - 1;
        if (idx < 0 || idx >= Pages.Count)
        {
            await ReloadPagesAndSelectAsync(pageNumberOneBased);
            return;
        }

        byte[] thumbPng = await _renderer.RenderPageToPngBytesAsync(_workingPdfPath, pageNumberOneBased, dpi: 48);
        BitmapImage thumbBmp = PdfPageRendererService.DecodeToBitmapImage(thumbPng);
        var updatedItem = new PdfThumbnailItem(pageNumberOneBased, thumbBmp, $"Trang {pageNumberOneBased}");
        Pages[idx] = updatedItem;
        SelectedPage = updatedItem;
        await LoadCurrentPageDetailAsync(pageNumberOneBased);
    }

    private async Task RunMutationAsync(Func<string, Task> operation, int preferredPage, string successMessage)
    {
        IsBusy = true;
        try
        {
            string snapshot = CreateTempPdfPath("undo");
            File.Copy(_workingPdfPath, snapshot, overwrite: true);

            string nextOut = CreateTempPdfPath("next");
            await operation(nextOut);

            _undoSnapshots.Push(snapshot);
            CanUndo = true;
            File.Copy(nextOut, _workingPdfPath, overwrite: true);
            HasUnsavedChanges = true;

            await ReloadPagesAndSelectAsync(preferredPage);
            StatusMessage = successMessage;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Thao tác không thành công: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ReloadPagesAndSelectAsync(int preferredPageOneBased)
    {
        byte[] pdfBytes = await File.ReadAllBytesAsync(_workingPdfPath);
        int count = await Task.Run(() => _renderer.GetPageCount(pdfBytes));

        var renderedThumbs = await Task.Run(() =>
        {
            var list = new List<(int PageNumber, byte[] Png)>(count);
            for (int p = 1; p <= count; p++)
            {
                byte[] thumb = _renderer.RenderPageToPngBytes(pdfBytes, p, dpi: 48);
                list.Add((p, thumb));
            }

            return list;
        });

        Pages.Clear();
        foreach (var item in renderedThumbs)
        {
            BitmapImage bmp = PdfPageRendererService.DecodeToBitmapImage(item.Png);
            Pages.Add(new PdfThumbnailItem(item.PageNumber, bmp, $"Trang {item.PageNumber}"));
        }

        if (Pages.Count > 0)
        {
            int targetIdx = Math.Clamp(preferredPageOneBased - 1, 0, Pages.Count - 1);
            SelectedPage = Pages[targetIdx];
            await LoadCurrentPageDetailAsync(SelectedPage.PageNumber);
        }
        else
        {
            CurrentPageImage = null;
            TextBlocks.Clear();
            TextOverlaysChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task LoadCurrentPageDetailAsync(int pageNumberOneBased)
    {
        if (!File.Exists(_workingPdfPath)) return;
        try
        {
            byte[] png = await _renderer.RenderPageToPngBytesAsync(_workingPdfPath, pageNumberOneBased, dpi: 165);
            CurrentPageImage = PdfPageRendererService.DecodeToBitmapImage(png);

            IReadOnlyList<PdfPageTextBlock> blocks = await Task.Run(() => _pdfService.ExtractPageTextBlocks(_workingPdfPath, pageNumberOneBased));
            TextBlocks.Clear();
            foreach (PdfPageTextBlock b in blocks)
            {
                TextBlocks.Add(b);
            }

            TextOverlaysChanged?.Invoke(this, EventArgs.Empty);
            QuadGeometryChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi hiển thị trang {pageNumberOneBased}: {ex.Message}";
        }
    }

    private bool EnsureWorkingFile()
    {
        if (string.IsNullOrWhiteSpace(_workingPdfPath) || !File.Exists(_workingPdfPath))
        {
            StatusMessage = "Chưa có tệp PDF đang mở.";
            return false;
        }

        return true;
    }

    private string CreateTempPdfPath(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"ezpdf_{prefix}_{Guid.NewGuid():N}.pdf");
        _tempFilesToClean.Add(path);
        return path;
    }
}
