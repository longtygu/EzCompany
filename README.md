# Ez Company — Bộ Phần mềm Quản trị Doanh nghiệp Local-First (Windows)

> **Mã nguồn mở (MPL-2.0) • Local-First 100% Offline • Không cần Máy chủ 24/7 • Mạng LAN P2P Mã hóa Ed25519 • Tích hợp AI/OCR Tiếng Việt Offline**

**Ez Company** là bộ phần mềm Windows Desktop hiện đại (`.NET 8.0-windows`, WPF Fluent Design, hỗ trợ tùy chỉnh **độ trong suốt cửa sổ thực 0%–95%** trên cả Windows 10 & Windows 11) dành cho doanh nghiệp vừa và nhỏ (**Giám đốc, Nhân sự/HR, Kế toán, Pháp chế, Văn phòng & Nhân viên**).

Toàn bộ dữ liệu nghiệp vụ, tệp đính kèm Vault và nhật ký đều lưu cục bộ bằng **SQLite (WAL mode)** trên từng máy trạm. Nhân viên đăng nhập nhanh bằng phím `Enter` và làm việc **100% offline** kể cả khi máy Giám đốc đã tắt; mọi bản ghi (Chat, Công việc, Chấm công, Đơn từ, Tài liệu chung, Cấu hình phân quyền) tự động đồng bộ ngang hàng **P2P qua mạng LAN** khi các máy online trở lại.

---

## Ảnh chụp Giao diện thực tế (Demo v0.7.0)

### 1. Pháp chế — So sánh & Sửa Hợp đồng song song (2 khung kiểu Adobe Lightroom)
Phủ màu trực quan 3 trạng thái (**🟩 Xanh lá nhẹ**: giống nhau • **🟥 Đỏ nhẹ + nhấn từ**: khác nhau • **🟨 Vàng nhẹ**: thiếu ở 1 trong 2 file), khóa cuộn đồng bộ 2 bên, hỗ trợ mọi định dạng văn bản (`.docx`, `.txt`, `.rtf`, `.html`, `.md`...) và **`.pdf`** (tự động quét **OCR Tiếng Việt offline** nếu là PDF scan), sửa trực tiếp từng dòng hoặc toàn văn và lưu ngược ra `.docx` / `.pdf` / `.txt`.

![Pháp chế So sánh & Sửa Hợp đồng 2 khung song song](docs/images/demo-contract-compare.png)

### 2. Văn phòng — Trình chỉnh sửa PDF trực quan & Căn chỉnh ảnh chụp A4 bị lệch
Chỉnh sửa PDF chuyên dụng trong cửa sổ riêng: quản lý thumbnail, cắt/tách/xóa/gộp/xoay/sắp xếp trang, sửa khối chữ tại chỗ, chèn chữ Tiếng Việt & ảnh/chữ ký/con dấu theo click chuột, chuẩn hóa khổ giấy (`A4 Dọc`, `A4 Ngang`, `Letter`), đóng dấu Watermark và **tự nhận diện 4 góc + nắn phối cảnh Homography ảnh chụp bị lệch về A4 chuẩn (210×297mm) kèm làm trắng nền giấy**.

![Trình chỉnh sửa PDF và Căn chỉnh ảnh chụp A4 bị lệch](docs/images/demo-pdf-editor-a4.png)

### 3. Quét OCR Tiếng Việt 100% Offline (Tesseract 5 LSTM) & Danh sách/Lịch sử PDF
Nhúng sẵn mô hình ngôn ngữ `vie+eng`, quét trực tiếp từng trang hoặc toàn bộ tệp PDF thành văn bản Tiếng Việt có dấu, chỉnh sửa và xuất ngay sang `.txt`, `.docx` hoặc tạo PDF văn bản chuẩn mà **không cần Internet hay gói ngôn ngữ Windows**.

| Quét OCR Tiếng Việt trong Trình chỉnh sửa PDF | Trung tâm Danh sách & Lịch sử PDF Studio |
| :---: | :---: |
| ![Quét OCR Tiếng Việt offline](docs/images/demo-pdf-editor-ocr.png) | ![Danh sách & Lịch sử PDF Studio](docs/images/demo-office-pdf-hub.png) |

---

## Hệ sinh thái Tính năng Toàn diện

### 1. Giao diện Fluent Design, Độ trong suốt thực & Trải nghiệm nhanh
- **Độ trong suốt cửa sổ theo `%` (`0%` Đặc → `95%` Trong suốt):** Cơ chế frameless per-pixel alpha hoạt động thật trên cả Windows 10 và Windows 11, nhìn xuyên desktop/cửa sổ bên dưới, tùy chỉnh màu nhấn, cỡ chữ và nền Sáng/Tối.
- **Đăng nhập nhanh & Chat bằng phím `Enter`:** Tự động focus ô nhập đăng nhập, nhấn `Enter` để đăng nhập hoặc gửi tin nhắn chat ngay (tương thích hoàn toàn bộ gõ tiếng Việt IME).
- **Khay hệ thống (System Tray) & Khởi động cùng Windows:** Thu nhỏ xuống khay hệ thống khi đóng cửa sổ chính kèm menu mở nhanh/thoát hoàn toàn.

### 2. Cộng tác nội bộ LAN P2P (Chat, Timeline, Công việc, Kho Tài liệu)
- **Chat nội bộ LAN nâng cao:** Thanh hiện diện nhân viên kèm ảnh đại diện cá nhân & trạng thái chấm xanh/đỏ online/offline, tìm nhanh nhân viên để chat 1-1, tách box chat thành cửa sổ riêng (kéo thả để gắn lại cửa sổ chính), tạo/quản lý nhóm chat, trích dẫn trả lời, tìm kiếm tin nhắn, xem/phóng to ảnh trực tiếp, ghim/bỏ ghim công việc trong cuộc trò chuyện.
- **Lịch trình & Kế hoạch chung (Timeline song song):** Hiển thị trực quan dạng đường thẳng ngang song song có thể phóng to/thu nhỏ (mặc định 3 hoặc mở rộng 5 làn), tạo kế hoạch trong cửa sổ riêng và đồng bộ tự động qua LAN.
- **Quản lý Công việc (Task Management):** Giao việc cho nhiều nhân viên cùng lúc, checklist công việc con (`Subtasks`), công việc lặp định kỳ (`Daily` / `Weekly` / `Monthly`), lọc trạng thái/ưu tiên và popup nhắc hạn deadline.
- **Kho Tài liệu Dùng chung Công ty (`SharedDocuments`):** Đồng bộ metadata tài liệu qua LAN và tải tệp ngược P2P kèm kiểm tra toàn vẹn `SHA-256`.

### 3. Nhân sự (HR), Chấm công, Đơn từ & Phiếu lương PDF
- **Hồ sơ nhân sự & Ma trận chấm công linh hoạt:** Cho phép bấm chỉnh sửa trực tiếp bất kỳ ngày công nào (kể cả ngày đã chấm), đồng bộ xóa chấm công an toàn (soft-delete tombstone), đánh dấu gợi ý `T7 / CN / Lễ`.
- **Quy trình Đơn Xin nghỉ phép / Nửa ngày / Đi muộn / Tăng ca:** Nhân viên gửi đơn → HR/Giám đốc phê duyệt → tự động cập nhật bảng chấm công tương ứng.
- **Xuất & Gửi Phiếu lương PDF:** Tạo Phiếu lương PDF theo từng nhân viên và gửi thẳng vào hộp chat riêng 1-1.

### 4. Kế toán, Pháp chế & Văn phòng PDF Studio
- **Kế toán (`EzCompany.Modules.Accounting`):** Đọc hàng loạt hóa đơn điện tử XML Việt Nam (NĐ 123/2020 & NĐ 70/2025), phát hiện trùng số/MST & sai lệch cộng dồn, Sổ quỹ Thu/Chi, Đề xuất Tạm ứng/Thanh toán/Hoàn ứng, xuất Excel `.xlsx` đọc tiền VND bằng chữ tiếng Việt.
- **Pháp chế (`EzCompany.Modules.Legal`):** Cửa sổ So sánh & Sửa Hợp đồng song song 2 khung 3 màu (Xanh/Đỏ/Vàng) hỗ trợ mọi file văn bản & PDF (tự động OCR Tiếng Việt), lưu hồ sơ đối chiếu kèm SHA-256 vào Vault, Sổ Quản lý Hiệu lực Hợp đồng kèm đẩy mốc nhắc hết hạn lên Timeline chung & xuất Excel.
- **Văn phòng PDF Studio (`EzCompany.Modules.Office`):** Trung tâm Danh sách/Lịch sử PDF, Cửa sổ Trình chỉnh sửa PDF toàn năng (cắt/xóa/gộp/xoay/sắp xếp trang, sửa & chèn chữ, chèn ảnh/chữ ký/con dấu, chuẩn hóa khổ A4/Letter, Watermark, **nắn ảnh chụp A4 bị lệch**, **quét OCR Tiếng Việt offline**), cùng các tab xử lý nhanh hàng loạt.

### 5. Bảo mật Mật mã, Điều hành Giám đốc & Cập nhật An toàn
- **Bảo mật Local-First (`EzCompany.Core.Crypto`):** Khóa gốc **Ed25519**, khóa thiết bị bảo vệ bằng **Windows DPAPI**, **Master Recovery Kit (`.recovery`)** mã hóa Argon2id + AES-256-GCM hỗ trợ thiết lập Máy Giám đốc thứ 2, giấy phép ngoại tuyến `policy.lic` chống tua ngược đồng hồ (`clock.guard`).
- **Mạng LAN Không cần SMB (`EzCompany.Core.LanAgent`):** Tự phát hiện mDNS + UDP fallback, ghép đôi chống MITM bằng mã **SAS 6 số (`XXX-XXX`)**, chữ ký Ed25519 chống Replay, sao lưu nguyên vẹn không khóa máy nhân viên bằng SQLite **`VACUUM INTO`**.
- **Trung tâm Điều hành Giám đốc (`ExecutiveDashboard`):** Phê duyệt tập trung Đơn từ/Chi phí, Biểu đồ KPI hiệu suất & chấm công, danh sách máy trạm mở rộng dạng khay cấu hình phân quyền trực tiếp, lịch tự động sao lưu DB máy trạm, trình xem/phóng to ảnh Telemetry mã hóa đầu cuối **X25519/ECIES** (`PrivacySanitizer`) và **Read-Only DB Inspector**.
- **Cập nhật an toàn (`EzCompany.Core.Updater`):** Velopack từ GitHub Releases với van kiểm soát `MaxApprovedVersion` theo SemVer và tự động Rollback khi nâng cấp CSDL gặp lỗi.

---

## English Summary

**Ez Company** is an open-source (**MPL-2.0**), local-first **.NET 8 (`net8.0-windows`) WPF** enterprise desktop suite built as a **Modular Monolith**. Workstations store business data locally in SQLite (WAL mode), support true per-pixel window transparency, and operate 100% offline with Argon2id + Ed25519-signed `policy.lic` licenses and zero-config P2P LAN synchronization (mDNS/UDP, 6-digit SAS pairing, `VACUUM INTO` non-blocking backups, E2E X25519 telemetry). Key modules include **Internal Chat & Zoomable Parallel Timeline**, **HR Attendance, Leave/OT Approvals & Payslip PDF**, **Vietnamese E-Invoice XML Accounting & Cashbook**, **Adobe Lightroom-style 2-Pane Contract Compare & Editor** (Green/Red/Yellow overlays across Word, Text & scanned PDFs), and a **Visual PDF Editor with Offline Vietnamese OCR (Tesseract 5 LSTM) & 4-Corner Homography A4 Perspective Straightening**.

---

## Tải cài đặt, Build & Kiểm thử

- **Hệ điều hành:** Windows 10 / Windows 11 (x64)
- **Tải trực tiếp bộ cài đặt chính thức (`Setup.exe` / `Portable.zip`):** [GitHub Releases](https://github.com/longtygu/EzCompany/releases) (xem chi tiết bản mới nhất tại [docs/RELEASE_v0.7.0.md](docs/RELEASE_v0.7.0.md)).

### Build & Chạy kiểm thử từ mã nguồn (.NET 8 SDK)
```powershell
dotnet restore EzCompany.sln
dotnet build EzCompany.sln -c Release
dotnet test EzCompany.sln -c Release --no-build
```

### Đóng gói `Setup.exe` Velopack cục bộ
```powershell
.\scripts\build-setup.ps1 -Version 0.7.0
```

### Giả lập nhiều máy trạm LAN trên 1 PC (`--profile`)
```powershell
# Khởi chạy nhanh 3 máy giả lập (Giám đốc + Kế toán + Pháp chế) trên cùng 1 máy Windows
.\scripts\start-multi-profile-demo.ps1 -IncludeDirector2

# Hoặc chạy từng profile độc lập:
dotnet run --project src/EzCompany.App -- --profile=director1
dotnet run --project src/EzCompany.App -- --profile=accountant1
dotnet run --project src/EzCompany.App -- --profile=legal1
```

- **Nhật ký runtime theo profile:** `%LocalAppData%\EzCompany\Profiles\<profile>\Logs\ezcompany-yyyyMMdd.log`.

---

## Tài liệu & Đóng góp

- Nhật ký thay đổi đầy đủ: [CHANGELOG.md](CHANGELOG.md)
- Ghi chú phát hành mới nhất: [docs/RELEASE_v0.7.0.md](docs/RELEASE_v0.7.0.md)
- Kiến trúc hệ thống: [ARCHITECTURE.md](ARCHITECTURE.md)
- Hướng dẫn phát triển module `IAppModule`: [CONTRIBUTING.md](CONTRIBUTING.md)
- Chính sách bảo mật: [SECURITY.md](SECURITY.md)
- Giấy phép mã nguồn mở: [LICENSE](LICENSE) (Mozilla Public License 2.0)
