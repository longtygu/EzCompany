using EzCompany.Core.Abstractions;
using EzCompany.Core.Crypto;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using EzCompany.Core.LanAgent.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace EzCompany.Core.LanAgent.Endpoints;

internal static class HrAndFinanceEndpoints
{
    public static void MapHrAndFinanceEndpoints(this WebApplication app)
    {
        // 15. HR Attendance Sync (Employee check-in/check-out pushed to Director/HR)
        app.MapPost("/api/v1/hr/attendance/sync", async (
            HttpContext http,
            AttendanceSyncDto dto,
            LocalKeyStore keyStore,
            PolicyEngine policyEngine,
            HrAttendanceService hr,
            CancellationToken ct) =>
        {
            string callerMachineId = http.Items["EzDeviceMachineId"] as string ?? string.Empty;
            string callerDevicePubB64 = http.Items["EzDevicePubKey"] as string ?? string.Empty;
            byte[]? pinnedRootPub = keyStore.LoadPinnedRootPublicKey();
            if (pinnedRootPub is null || string.IsNullOrWhiteSpace(callerDevicePubB64))
            {
                return Results.Unauthorized();
            }

            PolicyVerificationResult verified = policyEngine.VerifyOffline(
                dto.SenderSignedPolicyJson,
                pinnedRootPub,
                callerMachineId,
                Convert.FromBase64String(callerDevicePubB64),
                commitClockGuard: false);

            if (!verified.IsValid)
            {
                return Results.Json(new { message = verified.Message }, statusCode: StatusCodes.Status403Forbidden);
            }

            await hr.UpsertAttendanceRecordAsync(new AttendanceRecordEntity
            {
                Id = dto.Id,
                CompanyId = dto.CompanyId,
                EmployeeCode = dto.EmployeeCode,
                EmployeeName = dto.EmployeeName,
                MachineId = dto.MachineId,
                DateKey = dto.DateKey,
                CheckInUtc = dto.CheckInUtc,
                CheckOutUtc = dto.CheckOutUtc,
                WorkedHours = dto.WorkedHours,
                OvertimeHours = dto.OvertimeHours,
                WorkDayUnits = dto.WorkDayUnits,
                IsManualEntry = dto.IsManualEntry,
                Status = dto.Status,
                Notes = dto.Notes,
                IsDeleted = dto.IsDeleted,
                UpdatedAtUtc = dto.UpdatedAtUtc
            }, ct).ConfigureAwait(false);

            return Results.Ok(new { synced = true });
        });

        // 16b. Leave Requests & Expense Requests Sync
        app.MapGet("/api/v1/collab/leave-requests", async (LeaveRequestService leaves, CancellationToken ct) =>
        {
            IReadOnlyList<LeaveRequestEntity> all = await leaves.GetAllForSyncAsync(ct).ConfigureAwait(false);
            return Results.Ok(all.Select(r => new LeaveRequestDto(
                r.Id, r.CompanyId, r.EmployeeProfileId, r.EmployeeCode, r.EmployeeName, r.MachineId,
                r.RequestType, r.StartDateKey, r.EndDateKey, r.OvertimeHours, r.Reason,
                r.Status, r.ReviewedByName, r.ReviewedAtUtc, r.ReviewNotes, r.CreatedAtUtc, r.UpdatedAtUtc)).ToArray());
        });

        app.MapPost("/api/v1/collab/leave-requests/sync", async (
            HttpContext http,
            LeaveRequestSyncBatchDto req,
            LocalKeyStore keyStore,
            PolicyEngine policyEngine,
            LeaveRequestService leaves,
            CancellationToken ct) =>
        {
            string callerMachineId = http.Items["EzDeviceMachineId"] as string ?? string.Empty;
            string callerDevicePubB64 = http.Items["EzDevicePubKey"] as string ?? string.Empty;
            byte[]? pinnedRootPub = keyStore.LoadPinnedRootPublicKey();
            if (pinnedRootPub is null || string.IsNullOrWhiteSpace(callerDevicePubB64))
            {
                return Results.Unauthorized();
            }

            PolicyVerificationResult verified = policyEngine.VerifyOffline(
                req.SenderSignedPolicyJson, pinnedRootPub, callerMachineId, Convert.FromBase64String(callerDevicePubB64), commitClockGuard: false);
            if (!verified.IsValid)
            {
                return Results.Json(new { message = verified.Message }, statusCode: StatusCodes.Status403Forbidden);
            }

            int changed = await leaves.UpsertIncomingRequestsAsync(req.Items.Select(x => new LeaveRequestEntity
            {
                Id = x.Id,
                CompanyId = x.CompanyId,
                EmployeeProfileId = x.EmployeeProfileId,
                EmployeeCode = x.EmployeeCode,
                EmployeeName = x.EmployeeName,
                MachineId = x.MachineId,
                RequestType = x.RequestType,
                StartDateKey = x.StartDateKey,
                EndDateKey = x.EndDateKey,
                OvertimeHours = x.OvertimeHours,
                Reason = x.Reason,
                Status = x.Status,
                ReviewedByName = x.ReviewedByName,
                ReviewedAtUtc = x.ReviewedAtUtc,
                ReviewNotes = x.ReviewNotes,
                CreatedAtUtc = x.CreatedAtUtc,
                UpdatedAtUtc = x.UpdatedAtUtc
            }), ct).ConfigureAwait(false);

            return Results.Ok(new { changed });
        });

        app.MapGet("/api/v1/collab/expenses", async (AccountingLedgerService ledger, CancellationToken ct) =>
        {
            IReadOnlyList<ExpenseRequestEntity> all = await ledger.GetAllExpensesForSyncAsync(ct).ConfigureAwait(false);
            return Results.Ok(all.Select(x => new ExpenseRequestDto(
                x.Id, x.CompanyId, x.RequesterMachineId, x.RequesterUsername, x.RequesterFullName,
                x.RequestType, x.Category, x.AmountVnd, x.Description, x.ReceiptFileName, x.ReceiptVaultPath,
                x.Status, x.ApprovedByName, x.ApprovedAtUtc, x.ReviewNotes, x.CreatedAtUtc, x.UpdatedAtUtc)).ToArray());
        });

        app.MapPost("/api/v1/collab/expenses/sync", async (
            HttpContext http,
            ExpenseRequestSyncBatchDto req,
            LocalKeyStore keyStore,
            PolicyEngine policyEngine,
            AccountingLedgerService ledger,
            CancellationToken ct) =>
        {
            string callerMachineId = http.Items["EzDeviceMachineId"] as string ?? string.Empty;
            string callerDevicePubB64 = http.Items["EzDevicePubKey"] as string ?? string.Empty;
            byte[]? pinnedRootPub = keyStore.LoadPinnedRootPublicKey();
            if (pinnedRootPub is null || string.IsNullOrWhiteSpace(callerDevicePubB64))
            {
                return Results.Unauthorized();
            }

            PolicyVerificationResult verified = policyEngine.VerifyOffline(
                req.SenderSignedPolicyJson, pinnedRootPub, callerMachineId, Convert.FromBase64String(callerDevicePubB64), commitClockGuard: false);
            if (!verified.IsValid)
            {
                return Results.Json(new { message = verified.Message }, statusCode: StatusCodes.Status403Forbidden);
            }

            int changed = await ledger.UpsertIncomingExpensesAsync(req.Items.Select(x => new ExpenseRequestEntity
            {
                Id = x.Id,
                CompanyId = x.CompanyId,
                RequesterMachineId = x.RequesterMachineId,
                RequesterUsername = x.RequesterUsername,
                RequesterFullName = x.RequesterFullName,
                RequestType = x.RequestType,
                Category = x.Category,
                AmountVnd = x.AmountVnd,
                Description = x.Description,
                ReceiptFileName = x.ReceiptFileName,
                ReceiptVaultPath = null,
                Status = x.Status,
                ApprovedByName = x.ApprovedByName,
                ApprovedAtUtc = x.ApprovedAtUtc,
                ReviewNotes = x.ReviewNotes,
                CreatedAtUtc = x.CreatedAtUtc,
                UpdatedAtUtc = x.UpdatedAtUtc
            }), ct).ConfigureAwait(false);

            return Results.Ok(new { changed });
        });
    }
}
