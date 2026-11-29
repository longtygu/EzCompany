using System.IO;
using EzCompany.Core.Abstractions;
using EzCompany.Core.Crypto;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using EzCompany.Core.LanAgent.Database;
using EzCompany.Core.LanAgent.Models;
using EzCompany.Core.LanAgent.Pairing;
using EzCompany.Core.LanAgent.Vault;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace EzCompany.Core.LanAgent.Endpoints;

internal static class PairingAndAdminEndpoints
{
    public static void MapPairingAndAdminEndpoints(this WebApplication app)
    {
        // 1. LAN Pairing (gated by Director Pairing Window; no Director signature yet)
        app.MapPost("/api/v1/pairing/initiate", async (
            HttpContext http,
            PairingInitiateRequest req,
            PairingSessionManager pairing,
            CancellationToken ct) =>
        {
            string? remoteIp = http.Connection.RemoteIpAddress?.ToString();
            (bool accepted, string? error, PairingInitiateResponse? response) =
                await pairing.AcceptIncomingRequestAsync(req, remoteIp, ct).ConfigureAwait(false);

            return accepted
                ? Results.Ok(response)
                : Results.Json(new { message = error }, statusCode: StatusCodes.Status403Forbidden);
        });

        app.MapGet("/api/v1/pairing/status/{requestId:guid}", (
            Guid requestId,
            string machineId,
            string clientNonce,
            PairingSessionManager pairing) =>
        {
            PairingStatusResponse status = pairing.GetStatus(requestId, machineId, clientNonce);
            return Results.Ok(status);
        });

        // 2. Health & Telemetry Diagnostics (Director signed)
        app.MapGet("/api/v1/health", async (
            ILocalStoragePaths paths,
            ISessionContext session,
            IPermissionService permissions,
            IDbContextFactory<AppDbContext> appDbFactory,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            await using AppDbContext db = await appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            CompanyProfileEntity? company = await db.CompanyProfiles.AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);

            long dbSize = File.Exists(paths.AppDbPath) ? new FileInfo(paths.AppDbPath).Length : 0;
            if (File.Exists(paths.TelemetryDbPath))
            {
                dbSize += new FileInfo(paths.TelemetryDbPath).Length;
            }

            long vaultSize = Directory.Exists(paths.VaultDirectory)
                ? Directory.EnumerateFiles(paths.VaultDirectory, "*", SearchOption.AllDirectories)
                    .Sum(f => new FileInfo(f).Length)
                : 0;

            double freeDiskPercent = ComputeFreeDiskPercent(paths.ProfileRoot);

            return Results.Ok(new WorkstationHealthDto(
                MachineId: paths.MachineId,
                CompanyId: company?.CompanyId ?? Guid.Empty,
                AppVersion: session.CurrentAppVersion,
                SchemaVersion: company?.AppSchemaVersion ?? 1,
                DbSizeBytes: dbSize,
                VaultSizeBytes: vaultSize,
                FreeDiskPercent: freeDiskPercent,
                ActivePolicyVersion: permissions.CurrentPolicy?.PolicyVersion ?? 0,
                IsPolicyLocked: permissions.IsLocked,
                PolicyLockReason: permissions.LockReason,
                UtcNow: timeProvider.GetUtcNow()));
        });

        // 3. Hot Policy Apply (updates policy.lic live without app restart)
        app.MapPost("/api/v1/policy/apply", async (
            ApplyPolicyRequestDto dto,
            LocalKeyStore keyStore,
            PolicyEngine policyEngine,
            ILocalStoragePaths paths,
            IPermissionService permissions,
            IAuditLogger audit,
            CancellationToken ct) =>
        {
            byte[]? pinnedRootPub = keyStore.LoadPinnedRootPublicKey();
            byte[]? devicePub = keyStore.LoadDevicePublicKey();

            PolicyVerificationResult verified = policyEngine.VerifyOffline(
                dto.SignedPolicyJson,
                pinnedRootPub,
                paths.MachineId,
                devicePub);

            if (!verified.IsValid || verified.Snapshot is null)
            {
                await audit.LogAsync("POLICY_APPLY_REJECTED", "core.lan", paths.MachineId, verified.Message, "Warning", ct)
                    .ConfigureAwait(false);
                return Results.BadRequest(new ApplyPolicyResponseDto(false, 0, verified.Message));
            }

            keyStore.SavePolicyLicenseJson(dto.SignedPolicyJson);
            permissions.ApplyPolicySnapshot(verified.Snapshot);

            await audit.LogAsync(
                "POLICY_APPLIED_LIVE",
                "core.lan",
                verified.Snapshot.Username,
                $"PolicyVersion={verified.Snapshot.PolicyVersion};Role={verified.Snapshot.Role}",
                "Info",
                ct).ConfigureAwait(false);

            return Results.Ok(new ApplyPolicyResponseDto(true, verified.Snapshot.PolicyVersion, "Đã cập nhật phân quyền tức thì."));
        });

        // 4. Vault Tree & Verified Download (strict Path Traversal protection)
        app.MapGet("/api/v1/vault/tree", (VaultPathGuard guard) =>
            Results.Ok(guard.ListVaultFiles()));

        app.MapGet("/api/v1/vault/download", async (
            string? relativePath,
            VaultPathGuard guard,
            HttpContext http,
            IAuditLogger audit,
            CancellationToken ct) =>
        {
            if (!guard.TryResolveSafeFile(relativePath, out string fullPath, out string error))
            {
                await audit.LogAsync("VAULT_TRAVERSAL_BLOCKED", "core.lan", relativePath, error, "Warning", ct)
                    .ConfigureAwait(false);
                return Results.BadRequest(new { message = error });
            }

            if (!File.Exists(fullPath))
            {
                return Results.NotFound(new { message = "Tệp không tồn tại trong Vault." });
            }

            string sha256 = await VaultPathGuard.ComputeSha256HexAsync(fullPath, ct).ConfigureAwait(false);
            http.Response.Headers["X-Ez-Sha256"] = sha256;
            string fileName = Path.GetFileName(fullPath);

            byte[] fileBytes = await File.ReadAllBytesAsync(fullPath, ct).ConfigureAwait(false);
            return Results.File(fileBytes, "application/octet-stream", fileName);
        });

        // 5. Consistent Non-Blocking SQLite Snapshot (VACUUM INTO)
        app.MapPost("/api/v1/database/snapshot", async (
            DatabaseSnapshotService snapshotService,
            HttpContext http,
            IAuditLogger audit,
            CancellationToken ct) =>
        {
            DatabaseSnapshotArtifact artifact = await snapshotService.CreateConsistentSnapshotAsync(ct).ConfigureAwait(false);
            try
            {
                http.Response.Headers["X-Ez-Sha256"] = artifact.Sha256Hex;
                http.Response.Headers["X-Ez-Schema-Version"] = artifact.SchemaVersion.ToString();

                await audit.LogAsync(
                    "DB_SNAPSHOT_EXPORTED",
                    "core.lan",
                    "app.db",
                    $"Sha256={artifact.Sha256Hex};Size={artifact.SizeBytes}",
                    "Info",
                    ct).ConfigureAwait(false);

                byte[] bytes = await File.ReadAllBytesAsync(artifact.TempFilePath, ct).ConfigureAwait(false);
                return Results.File(bytes, "application/x-sqlite3", $"snapshot_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.db");
            }
            finally
            {
                DatabaseSnapshotService.SafeDeleteTempFile(artifact.TempFilePath);
            }
        });

        // 6. Internal LAN Notice
        app.MapPost("/api/v1/notice", async (
            NoticeRequestDto notice,
            HttpContext http,
            IEventBus eventBus,
            IAuditLogger audit,
            CancellationToken ct) =>
        {
            string adminName = http.Items["EzAdminName"] as string ?? "Giám đốc";
            eventBus.Publish(new InternalNoticeEvent(notice.NoticeId, adminName, notice.Title, notice.Message, notice.SentAtUtc));

            await audit.LogAsync("LAN_NOTICE_RECEIVED", "core.lan", notice.Title, notice.Message, "Info", ct)
                .ConfigureAwait(false);

            return Results.Ok(new { received = true });
        });

        // 7. Audit logs & 2-Director Registry Sync
        app.MapGet("/api/v1/audit/recent", async (int? limit, IAuditLogger audit, CancellationToken ct) =>
            Results.Ok(await audit.GetRecentAsync(limit ?? 200, ct).ConfigureAwait(false)));

        app.MapGet("/api/v1/director/registry", async (
            IDbContextFactory<AppDbContext> appDbFactory,
            CancellationToken ct) =>
        {
            await using AppDbContext db = await appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            List<RegistryDeviceSyncDto> items = await db.PairedDevices.AsNoTracking()
                .Select(d => new RegistryDeviceSyncDto(
                    d.CompanyId,
                    d.MachineId,
                    d.DevicePublicKeyBase64,
                    d.UserId,
                    d.Username,
                    d.FullName,
                    d.Role,
                    d.CurrentPolicyVersion,
                    d.CurrentPolicyJson,
                    d.PendingPolicyJson,
                    d.LastKnownIp,
                    d.LastKnownPort,
                    d.AppVersion,
                    d.SchemaVersion,
                    d.PairedAtUtc,
                    d.PairedByAdminName))
                .ToListAsync(ct)
                .ConfigureAwait(false);

            return Results.Ok(items);
        });

        app.MapPost("/api/v1/director/registry/sync", async (
            List<RegistryDeviceSyncDto> incoming,
            IDbContextFactory<AppDbContext> appDbFactory,
            CancellationToken ct) =>
        {
            int mergedCount = await LanAgentHost.MergeDirectorRegistryAsync(appDbFactory, incoming, ct).ConfigureAwait(false);
            return Results.Ok(new { merged = mergedCount });
        });

        // 8. Telemetry Delta Pull & On-Demand Full Snapshot
        app.MapGet("/api/v1/telemetry/delta", async (
            DateTimeOffset? sinceUtc,
            ILocalStoragePaths paths,
            IDbContextFactory<TelemetryDbContext> telDbFactory,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            DateTimeOffset since = sinceUtc ?? DateTimeOffset.MinValue;
            await using TelemetryDbContext db = await telDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

            List<TelemetryPresenceDto> presence = await db.PresenceSessions.AsNoTracking()
                .Where(x => x.UpdatedAtUtc > since)
                .OrderBy(x => x.UpdatedAtUtc)
                .Take(500)
                .Select(x => new TelemetryPresenceDto(
                    x.Id, x.MachineId, x.UserId, x.Username, x.DateKey,
                    x.StartedAtUtc, x.EndedAtUtc, x.State, x.DurationSeconds, x.UpdatedAtUtc))
                .ToListAsync(ct)
                .ConfigureAwait(false);

            List<TelemetryAppUsageDto> usage = await db.AppUsageRecords.AsNoTracking()
                .Where(x => x.LastSeenUtc > since)
                .OrderBy(x => x.LastSeenUtc)
                .Take(500)
                .Select(x => new TelemetryAppUsageDto(
                    x.Id, x.MachineId, x.UserId, x.Username, x.DateKey,
                    x.ProcessName, x.SanitizedWindowTitle, x.ActiveSeconds, x.LastSeenUtc))
                .ToListAsync(ct)
                .ConfigureAwait(false);

            List<TelemetrySnapshotMetaDto> snapshots = await db.EncryptedSnapshots.AsNoTracking()
                .Where(x => x.CapturedAtUtc > since)
                .OrderBy(x => x.CapturedAtUtc)
                .Take(200)
                .Select(x => new TelemetrySnapshotMetaDto(
                    x.Id, x.MachineId, x.UserId, x.Username, x.CapturedAtUtc,
                    x.Width, x.Height, x.ThumbnailEncryptedBlob,
                    x.ThumbnailSizeBytes, x.FullImageSizeBytes))
                .ToListAsync(ct)
                .ConfigureAwait(false);

            return Results.Ok(new TelemetryDeltaResponseDto(
                paths.MachineId,
                timeProvider.GetUtcNow(),
                presence,
                usage,
                snapshots));
        });

        app.MapGet("/api/v1/telemetry/snapshot/{id:guid}", async (
            Guid id,
            IDbContextFactory<TelemetryDbContext> telDbFactory,
            CancellationToken ct) =>
        {
            await using TelemetryDbContext db = await telDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            EncryptedSnapshotEntity? snap = await db.EncryptedSnapshots.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id, ct)
                .ConfigureAwait(false);

            if (snap is null || snap.FullImageEncryptedBlob.Length == 0)
            {
                return Results.NotFound();
            }

            return Results.Ok(new TelemetryFullSnapshotDto(
                snap.Id,
                snap.MachineId,
                snap.CapturedAtUtc,
                snap.FullImageEncryptedBlob));
        });
    }

    private static double ComputeFreeDiskPercent(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
            {
                return 100.0;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0)
            {
                return 100.0;
            }

            return Math.Round((double)drive.AvailableFreeSpace / drive.TotalSize * 100.0, 2);
        }
        catch
        {
            return 100.0;
        }
    }
}
