using System.Globalization;
using System.Text;
using EzCompany.Core.Abstractions;
using EzCompany.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace EzCompany.App.Services;

public sealed record QuickSearchItem(
    string Category,
    string IconGlyph,
    string Title,
    string Subtitle,
    string NavigationKey,
    Guid? ChatConversationId = null);

/// <summary>
/// Provides fast, Vietnamese diacritic-insensitive global search across accessible modules,
/// employees, contracts, invoices, tasks, shared documents, and chat conversations.
/// </summary>
public sealed class GlobalQuickSearchService(
    IDbContextFactory<AppDbContext> appDbFactory,
    ISessionContext session,
    IPermissionService permissions)
{
    public async Task<IReadOnlyList<QuickSearchItem>> SearchAsync(
        string? query,
        int maxResults = 25,
        CancellationToken ct = default)
    {
        maxResults = Math.Clamp(maxResults, 1, 100);
        string normalizedQuery = NormalizeForSearch(query);
        bool hasQuery = normalizedQuery.Length > 0;

        List<QuickSearchItem> moduleItems = BuildAccessibleModuleShortcuts();
        if (!hasQuery)
        {
            return moduleItems.Take(maxResults).ToList();
        }

        var exactModules = new List<QuickSearchItem>();
        var matchedModules = new List<QuickSearchItem>();
        foreach (QuickSearchItem item in moduleItems)
        {
            string haystack = NormalizeForSearch($"{item.Title} {item.Subtitle} {item.Category}");
            if (!haystack.Contains(normalizedQuery, StringComparison.Ordinal))
            {
                continue;
            }

            if (NormalizeForSearch(item.Title).StartsWith(normalizedQuery, StringComparison.Ordinal))
            {
                exactModules.Add(item);
            }
            else
            {
                matchedModules.Add(item);
            }
        }

        var entityResults = new List<QuickSearchItem>();
        if (!permissions.IsLocked)
        {
            await using AppDbContext db = await appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            Guid companyId = session.CompanyId;

            var employees = await db.EmployeeProfiles.AsNoTracking()
                .Where(e => e.CompanyId == companyId)
                .OrderBy(e => e.FullName)
                .Select(e => new { e.FullName, e.EmployeeCode, e.Department, e.PositionTitle })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            foreach (var emp in employees)
            {
                string hay = NormalizeForSearch($"{emp.FullName} {emp.EmployeeCode} {emp.Department} {emp.PositionTitle}");
                if (hay.Contains(normalizedQuery, StringComparison.Ordinal))
                {
                    entityResults.Add(new QuickSearchItem(
                        "Nhân sự",
                        "👤",
                        $"{emp.FullName} ({emp.EmployeeCode})",
                        string.Join(" • ", new[] { emp.Department, emp.PositionTitle }.Where(s => !string.IsNullOrWhiteSpace(s))),
                        "core.hr.profiles"));
                }
            }

            if (permissions.HasModuleAccess(ModuleIds.LegalContractDiff))
            {
                var contracts = await db.ContractRecords.AsNoTracking()
                    .Where(c => c.CompanyId == companyId)
                    .OrderByDescending(c => c.UpdatedAtUtc)
                    .Select(c => new { c.ContractNumber, c.Title, c.CounterpartyName, c.Status })
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                foreach (var c in contracts)
                {
                    string hay = NormalizeForSearch($"{c.ContractNumber} {c.Title} {c.CounterpartyName}");
                    if (hay.Contains(normalizedQuery, StringComparison.Ordinal))
                    {
                        entityResults.Add(new QuickSearchItem(
                            "Hợp đồng",
                            "⚖️",
                            string.IsNullOrWhiteSpace(c.ContractNumber) ? c.Title : $"{c.ContractNumber} — {c.Title}",
                            $"{c.CounterpartyName} • {c.Status}",
                            ModuleIds.LegalContractDiff));
                    }
                }
            }

            if (permissions.HasModuleAccess(ModuleIds.AccountingInvoiceXml))
            {
                var invoices = await db.AccountingInvoices.AsNoTracking()
                    .OrderByDescending(i => i.IssueDate)
                    .Select(i => new { i.InvoiceSeries, i.InvoiceNumber, i.SellerName, i.BuyerName, i.TotalAmount })
                    .Take(400)
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                foreach (var inv in invoices)
                {
                    string hay = NormalizeForSearch($"{inv.InvoiceSeries} {inv.InvoiceNumber} {inv.SellerName} {inv.BuyerName}");
                    if (hay.Contains(normalizedQuery, StringComparison.Ordinal))
                    {
                        entityResults.Add(new QuickSearchItem(
                            "Hóa đơn",
                            "🧾",
                            $"HĐ {inv.InvoiceSeries}-{inv.InvoiceNumber} — {inv.SellerName}",
                            $"Mua: {inv.BuyerName} • {inv.TotalAmount:N0} đ",
                            ModuleIds.AccountingInvoiceXml));
                    }
                }
            }

            var tasks = await db.WorkTasks.AsNoTracking()
                .Where(t => t.CompanyId == companyId)
                .OrderByDescending(t => t.UpdatedAtUtc)
                .Select(t => new { t.Title, t.AssigneeFullName, t.Status })
                .Take(400)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            foreach (var task in tasks)
            {
                string hay = NormalizeForSearch($"{task.Title} {task.AssigneeFullName} {task.Status}");
                if (hay.Contains(normalizedQuery, StringComparison.Ordinal))
                {
                    entityResults.Add(new QuickSearchItem(
                        "Công việc",
                        "✅",
                        task.Title,
                        $"{task.AssigneeFullName} • {task.Status}",
                        "core.tasks"));
                }
            }

            var docs = await db.SharedDocuments.AsNoTracking()
                .Where(d => d.CompanyId == companyId && !d.IsDeleted)
                .OrderByDescending(d => d.UpdatedAtUtc)
                .Select(d => new { d.Title, d.FileName, d.Category })
                .Take(300)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            foreach (var doc in docs)
            {
                string hay = NormalizeForSearch($"{doc.Title} {doc.FileName} {doc.Category}");
                if (hay.Contains(normalizedQuery, StringComparison.Ordinal))
                {
                    entityResults.Add(new QuickSearchItem(
                        "Tài liệu LAN",
                        "📂",
                        doc.Title,
                        $"{doc.FileName} • {doc.Category}",
                        "core.shareddocs"));
                }
            }

            var chats = await db.ChatConversations.AsNoTracking()
                .Where(c => c.CompanyId == companyId)
                .OrderByDescending(c => c.UpdatedAtUtc)
                .Select(c => new { c.Id, c.Name, c.ConversationType })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            foreach (var chat in chats)
            {
                string hay = NormalizeForSearch($"{chat.Name} {chat.ConversationType}");
                if (hay.Contains(normalizedQuery, StringComparison.Ordinal))
                {
                    entityResults.Add(new QuickSearchItem(
                        "Chat nội bộ",
                        "💬",
                        chat.Name,
                        chat.ConversationType == "Direct" ? "Hội thoại riêng 1-1" : "Nhóm chat công ty",
                        "core.chat",
                        chat.Id));
                }
            }
        }

        return exactModules
            .Concat(matchedModules)
            .Concat(entityResults)
            .Take(maxResults)
            .ToList();
    }

    private List<QuickSearchItem> BuildAccessibleModuleShortcuts()
    {
        var items = new List<QuickSearchItem>
        {
            new("Chức năng", "🏠", "Trang chủ & Lịch trình", "Timeline kế hoạch song song & tổng quan", "core.welcome")
        };

        if (!permissions.IsLocked)
        {
            items.Add(new("Chức năng", "💬", "Chat nội bộ", "Nhắn tin LAN, Sticker & Ghim việc", "core.chat"));
            items.Add(new("Chức năng", "✅", "Giao việc & Bàn giao", "Quản lý công việc, checklist & lặp lại", "core.tasks"));
            items.Add(new("Chức năng", "📝", "Đơn từ nội bộ", "Xin nghỉ phép, Tăng ca & Tạm ứng", "core.requests"));
            items.Add(new("Chức năng", "📂", "Kho tài liệu LAN", "Quy chế, biểu mẫu dùng chung P2P", "core.shareddocs"));
            items.Add(new("Chức năng", "👥", "Hồ sơ nhân viên", "Quản lý nhân sự & trạng thái làm việc", "core.hr.profiles"));
            items.Add(new("Chức năng", "🕒", "Chấm công", "Bảng công tháng & chấm công tùy chỉnh", "core.hr.attendance"));
            items.Add(new("Chức năng", "💵", "Tính lương tự động", "Bảng lương, tăng ca & xuất Phiếu lương PDF", "core.hr.payroll"));

            if (session.IsDirectorNode)
            {
                items.Add(new("Giám đốc", "🛡️", "Bảng điều hành Giám đốc", "Lưới máy trạm, Telemetry & Phê duyệt", "director.dashboard"));
                items.Add(new("Giám đốc", "🗄️", "Read-Only DB Inspector", "Kiểm tra bản chụp SQLite chỉ đọc", "director.db_inspector"));
            }

            if (permissions.HasModuleAccess(ModuleIds.AccountingInvoiceXml))
            {
                items.Add(new("Kế toán", "🧾", "Kế toán Hóa đơn XML & Sổ quỹ", "Kiểm tra XML hóa đơn, Sổ quỹ Thu/Chi", ModuleIds.AccountingInvoiceXml));
            }

            if (permissions.HasModuleAccess(ModuleIds.LegalContractDiff))
            {
                items.Add(new("Pháp chế", "⚖️", "Pháp chế Hợp đồng & So sánh", "Sổ hợp đồng & Studio so sánh 2 cửa sổ", ModuleIds.LegalContractDiff));
            }

            if (permissions.HasModuleAccess(ModuleIds.OfficePdfStudio))
            {
                items.Add(new("Văn phòng", "📕", "Văn phòng PDF Studio & OCR", "Chỉnh sửa PDF, Căn chỉnh A4 & OCR Việt", ModuleIds.OfficePdfStudio));
            }
        }

        items.Add(new("Hệ thống", "⚙️", "Cài đặt & Giao diện", "Tài khoản, độ trong suốt, khay hệ thống", "core.settings"));
        return items;
    }

    internal static string NormalizeForSearch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        string decomposed = input.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            char normalized = ch switch
            {
                'đ' => 'd',
                'Đ' => 'd',
                _ => char.ToLowerInvariant(ch)
            };
            sb.Append(normalized);
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
