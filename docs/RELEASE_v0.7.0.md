# Ez Company v0.7.0 — Độ trong suốt cửa sổ thật, Đăng nhập Enter, Pháp chế So sánh Hợp đồng 2 khung & Văn phòng PDF Studio + OCR Tiếng Việt + Căn chỉnh A4

Bản phát hành **v0.7.0** giải quyết triệt để cơ chế độ trong suốt cửa sổ trên cả Windows 10 & Windows 11, tối ưu tốc độ thao tác bàn phím (`Enter`), đồng thời ra mắt 2 studio nghiệp vụ chuyên sâu chạy **100% offline**: **So sánh & Sửa Hợp đồng song song 2 khung kiểu Adobe Lightroom** (Pháp chế) và **Trình chỉnh sửa PDF trực quan tích hợp OCR Tiếng Việt & Căn chỉnh ảnh chụp A4 chuẩn** (Văn phòng).

---

## Ảnh Demo Giao diện v0.7.0

### Pháp chế — So sánh & Chỉnh sửa Hợp đồng 2 khung song song (Xanh / Đỏ / Vàng)
![Pháp chế So sánh & Sửa Hợp đồng 2 khung song song](https://raw.githubusercontent.com/longtygu/EzCompany/main/docs/images/demo-contract-compare.png)

### Văn phòng — Trình chỉnh sửa PDF chuyên dụng & Căn chỉnh ảnh chụp A4 bị lệch
![Trình chỉnh sửa PDF và Căn chỉnh ảnh chụp A4](https://raw.githubusercontent.com/longtygu/EzCompany/main/docs/images/demo-pdf-editor-a4.png)

### Quét OCR Tiếng Việt 100% Offline (Tesseract 5 LSTM) & Trung tâm Danh sách/Lịch sử PDF
| Quét OCR Tiếng Việt trực tiếp trên trang PDF | Danh sách & Lịch sử tệp PDF trong giao diện chính |
| :---: | :---: |
| ![Quét OCR Tiếng Việt offline](https://raw.githubusercontent.com/longtygu/EzCompany/main/docs/images/demo-pdf-editor-ocr.png) | ![Danh sách & Lịch sử PDF Studio](https://raw.githubusercontent.com/longtygu/EzCompany/main/docs/images/demo-office-pdf-hub.png) |

---

## Chi tiết các thay đổi trong v0.7.0

### 1. Sửa triệt để Độ trong suốt cửa sổ thật (Windows 10 & Windows 11)
- Chuyển nền tảng khung cửa sổ (`EzFluentWindow`) sang chế độ frameless **per-pixel alpha** (`WindowStyle=None` + `AllowsTransparency=True` + `WindowChrome` + xử lý `WM_GETMINMAXINFO` giữ nguyên thanh Taskbar khi Maximize).
- Thanh kéo **Độ trong suốt cửa sổ (`0%` Đặc hoàn toàn → `95%` Trong suốt)** giờ tác động trực tiếp vào độ trong suốt thật nhìn xuyên desktop/cửa sổ phía sau, không còn bị biến thành đổi sáng/tối hay phụ thuộc công tắc Transparency Effects của Windows.

### 2. Đăng nhập nhanh & Chat bằng phím `Enter`
- Tự động đặt con trỏ vào ô nhập khi mở màn hình đăng nhập; nhấn `Enter` tại ô tài khoản hoặc mật khẩu để đăng nhập ngay không cần bấm chuột (hỗ trợ đầy đủ bộ gõ Tiếng Việt IME).
- Hoàn thiện thao tác `Enter` gửi tin nhắn ngay (và `Shift + Enter` xuống dòng) cùng phím `Enter` lọc tìm kiếm trong Chat nội bộ.

### 3. Pháp chế — Cửa sổ So sánh & Sửa Hợp đồng song song 2 khung (`ContractCompareEditorWindow`)
- Mở trong **cửa sổ riêng với 2 khung con song song** (File Mẫu bên trái, File Cần đối chiếu/sửa bên phải) có thanh chia điều chỉnh độ rộng, **khóa cuộn đồng bộ 2 bên**, nút nhảy nhanh qua từng khác biệt và bộ lọc chỉ hiện chỗ khác/thiếu.
- **Tô màu phủ nhẹ trực quan 3 trạng thái**:
  - 🟩 **Xanh lá nhẹ**: nội dung giống nhau.
  - 🟥 **Đỏ nhẹ + nhấn đậm từng từ**: nội dung khác nhau.
  - 🟨 **Vàng nhẹ**: nội dung thiếu hoặc không tồn tại ở 1 trong 2 file.
- **Đa định dạng 100% offline (`UniversalContractDocumentService`)**: hỗ trợ mọi file văn bản (`.docx`, `.txt`, `.rtf`, `.html`, `.md`, `.xml`, `.csv`, `.json`...) và **`.pdf`** (tự động đọc lớp chữ hoặc chạy **OCR Tiếng Việt** cho PDF ảnh scan).
- Hỗ trợ chỉnh sửa trực tiếp từng dòng, chép nhanh điều khoản `Mẫu → Phải` / `Phải → Mẫu`, chuyển chế độ soạn thảo toàn văn 2 bên, lưu trực tiếp sang `.docx` / `.pdf` / `.txt` và xuất báo cáo thẩm định `.html` / `.docx`.

### 4. Văn phòng — Danh sách/Lịch sử PDF, Trình chỉnh sửa PDF chuyên dụng, Căn chỉnh A4 & OCR Tiếng Việt offline
- **Màn hình chính (`OfficePdfStudioView`)**: Hiển thị danh sách & lịch sử các tệp PDF sẵn có từ Vault và lịch sử xử lý kèm tìm kiếm, tạo nhanh PDF mới (trang trắng hoặc từ văn bản), quét OCR nhanh; nhấp đúp hoặc bấm **Chỉnh sửa PDF** để mở cửa sổ chuyên dụng.
- **Cửa sổ Trình chỉnh sửa PDF (`PdfEditorWindow`)**:
  - Quản lý trang trực quan bằng thumbnail: thêm trang trắng, gộp thêm PDF, chèn trang ảnh, sắp xếp lên/xuống, xoay 90°, cắt/tách khoảng trang, xóa trang, Hoàn tác (`Undo`) nhiều bước.
  - Sửa khối chữ sẵn có tại chỗ, chèn chữ Tiếng Việt mới hoặc ảnh/chữ ký/con dấu (nhấn trực tiếp lên trang để chọn vị trí), chuẩn hóa định dạng khổ giấy (`A4 Dọc`, `A4 Ngang`, `Letter`) và đóng dấu Watermark chéo.
  - **Căn chỉnh ảnh chụp trong PDF về A4 chuẩn (`210×297mm`)**: tự động nhận diện 4 góc tờ giấy + 4 điểm kéo thủ công trực tiếp trên trang + tự dò góc nghiêng (`Auto-Deskew`) + nắn phối cảnh Homography + làm trắng nền giấy (`Scan Enhance`).
  - **Quét OCR Tiếng Việt 100% offline**: tích hợp sẵn Tesseract 5 LSTM (`vie.traineddata` + `eng.traineddata`), quét 1 trang hoặc toàn bộ tệp PDF thành văn bản có dấu tiếng Việt, sao chép hoặc xuất `.txt` / `.docx` / `.pdf` văn bản chuẩn.

---

## Kiểm chứng chất lượng
- `dotnet build EzCompany.sln -c Release`: `0 Warning(s)`, `0 Error(s)`.
- `dotnet test EzCompany.sln -c Release`: **100 / 100 passed** (bao gồm bộ kiểm thử tự động Milestone 12 cho OCR Tiếng Việt, nắn phối cảnh A4, so sánh 3 màu, nạp/xuất đa định dạng và toàn bộ thao tác chỉnh sửa PDF).
- Đóng gói đầy đủ bộ cài đặt Velopack (`EzCompany-win-Setup.exe`), bản di động (`EzCompany-win-Portable.zip`), delta patch (`EzCompany-0.7.0-delta.nupkg`) và chữ ký `SHA256SUMS.txt` kèm chứng thực SLSA Provenance.

## Lưu ý sau khi cập nhật (Máy Giám đốc)
- Nếu sử dụng cơ chế kiểm soát phiên bản trong tab **Giám đốc (`Executive`)**, hãy nâng `MaxApprovedVersion` lên **`0.7.0`** để các máy nhân viên tự động nhận bản cập nhật mới nhất.
