using System.IO;
using EzCompany.Core.Abstractions;
using EzCompany.Core.Crypto;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using EzCompany.Core.LanAgent.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace EzCompany.Core.LanAgent.Endpoints;

internal static class ChatAndCollabEndpoints
{
    public static void MapChatAndCollabEndpoints(this WebApplication app)
    {
        // 13. Internal P2P Chat Sync + Reverse History & Attachment Retrieval
        app.MapPost("/api/v1/chat/sync", async (
            HttpContext http,
            ChatSyncEnvelopeDto dto,
            LocalKeyStore keyStore,
            PolicyEngine policyEngine,
            ChatService chat,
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

            byte[]? attachBytes = string.IsNullOrWhiteSpace(dto.AttachmentBase64)
                ? null
                : Convert.FromBase64String(dto.AttachmentBase64);

            var conv = new ChatConversationEntity
            {
                Id = dto.ConversationId,
                CompanyId = dto.CompanyId,
                ConversationType = dto.ConversationType,
                Name = dto.ConversationName,
                MemberMachineIdsJson = dto.MemberMachineIdsJson,
                MemberNamesJson = dto.MemberNamesJson,
                PinnedTaskId = dto.PinnedTaskId,
                PinnedTaskSummary = dto.PinnedTaskSummary,
                CreatedAtUtc = dto.SentAtUtc,
                UpdatedAtUtc = dto.SentAtUtc
            };

            var msg = new ChatMessageEntity
            {
                Id = dto.MessageId,
                ConversationId = dto.ConversationId,
                CompanyId = dto.CompanyId,
                SenderMachineId = dto.SenderMachineId,
                SenderUsername = verified.Snapshot!.Username,
                SenderFullName = verified.Snapshot.FullName,
                Content = dto.Content,
                MessageType = string.IsNullOrWhiteSpace(dto.MessageType) ? "Text" : dto.MessageType,
                AttachmentFileName = dto.AttachmentFileName,
                AttachmentSha256 = dto.AttachmentSha256,
                AttachmentSizeBytes = dto.AttachmentSizeBytes,
                LinkedTaskId = dto.LinkedTaskId,
                SentAtUtc = dto.SentAtUtc,
                ReplyToMessageId = dto.ReplyToMessageId,
                ReplyPreviewText = dto.ReplyPreviewText
            };

            await chat.UpsertIncomingChatSyncAsync(conv, msg, attachBytes, ct).ConfigureAwait(false);
            return Results.Ok(new { synced = true });
        });

        app.MapGet("/api/v1/chat/history", async (
            DateTimeOffset? sinceUtc,
            ChatService chat,
            LocalKeyStore keyStore,
            ILocalStoragePaths paths,
            CancellationToken ct) =>
        {
            string localPolicy = keyStore.LoadPolicyLicenseJson() ?? string.Empty;
            IReadOnlyList<(ChatConversationEntity Conv, ChatMessageEntity Msg)> pairs = await chat
                .GetMessagesSinceAsync(sinceUtc ?? DateTimeOffset.UtcNow.AddDays(-14), 200, ct)
                .ConfigureAwait(false);

            var items = new List<ChatSyncEnvelopeDto>(pairs.Count);
            foreach ((ChatConversationEntity c, ChatMessageEntity m) in pairs)
            {
                string? b64 = null;
                if (!string.IsNullOrWhiteSpace(m.AttachmentVaultPath))
                {
                    string full = Path.GetFullPath(Path.Combine(paths.VaultDirectory, m.AttachmentVaultPath.Replace('/', Path.DirectorySeparatorChar)));
                    if (File.Exists(full))
                    {
                        b64 = Convert.ToBase64String(await File.ReadAllBytesAsync(full, ct).ConfigureAwait(false));
                    }
                }

                items.Add(new ChatSyncEnvelopeDto(
                    c.Id, c.CompanyId, c.ConversationType, c.Name,
                    c.MemberMachineIdsJson, c.MemberNamesJson,
                    c.PinnedTaskId, c.PinnedTaskSummary,
                    m.Id, m.SenderMachineId, m.SenderUsername, m.SenderFullName,
                    m.Content, m.AttachmentFileName, m.AttachmentSha256, b64, m.AttachmentSizeBytes,
                    m.LinkedTaskId, m.SentAtUtc, localPolicy, m.MessageType,
                    m.ReplyToMessageId, m.ReplyPreviewText));
            }

            return Results.Ok(new ChatHistoryPullResponseDto(items));
        });

        app.MapGet("/api/v1/chat/attachment/{messageId:guid}", async (
            Guid messageId,
            IDbContextFactory<AppDbContext> appDbFactory,
            ILocalStoragePaths paths,
            HttpContext http,
            CancellationToken ct) =>
        {
            await using AppDbContext db = await appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            ChatMessageEntity? msg = await db.ChatMessages.AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == messageId, ct)
                .ConfigureAwait(false);

            if (msg is null || string.IsNullOrWhiteSpace(msg.AttachmentVaultPath))
            {
                return Results.NotFound();
            }

            string full = Path.GetFullPath(Path.Combine(paths.VaultDirectory, msg.AttachmentVaultPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(full))
            {
                return Results.NotFound();
            }

            byte[] bytes = await File.ReadAllBytesAsync(full, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(msg.AttachmentSha256))
            {
                http.Response.Headers["X-Ez-Sha256"] = msg.AttachmentSha256;
            }

            return Results.File(bytes, "application/octet-stream", msg.AttachmentFileName ?? "attachment.bin");
        });

        // 14. Shared Timeline Plan Sync
        app.MapPost("/api/v1/timeline/sync", async (
            HttpContext http,
            TimelineSyncRequestDto req,
            LocalKeyStore keyStore,
            PolicyEngine policyEngine,
            TimelinePlanService timeline,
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
                req.SenderSignedPolicyJson,
                pinnedRootPub,
                callerMachineId,
                Convert.FromBase64String(callerDevicePubB64),
                commitClockGuard: false);

            if (!verified.IsValid)
            {
                return Results.Json(new { message = verified.Message }, statusCode: StatusCodes.Status403Forbidden);
            }

            int changed = await timeline.UpsertIncomingPlansAsync(
                req.Plans.Select(p => new TimelinePlanEntity
                {
                    Id = p.Id,
                    CompanyId = p.CompanyId,
                    Title = p.Title,
                    Description = p.Description,
                    Category = p.Category,
                    StartDateUtc = p.StartDateUtc,
                    EndDateUtc = p.EndDateUtc,
                    Status = p.Status,
                    CreatedByMachineId = p.CreatedByMachineId,
                    CreatedByUsername = p.CreatedByUsername,
                    CreatedByFullName = p.CreatedByFullName,
                    CreatedAtUtc = p.CreatedAtUtc,
                    UpdatedAtUtc = p.UpdatedAtUtc,
                    IsDeleted = p.IsDeleted
                }),
                ct).ConfigureAwait(false);

            return Results.Ok(new { changed });
        });

        app.MapGet("/api/v1/timeline/entries", async (
            TimelinePlanService timeline,
            CancellationToken ct) =>
        {
            IReadOnlyList<TimelinePlanEntity> all = await timeline.GetAllForSyncAsync(ct).ConfigureAwait(false);
            return Results.Ok(all.Select(p => new TimelinePlanDto(
                p.Id, p.CompanyId, p.Title, p.Description, p.Category,
                p.StartDateUtc, p.EndDateUtc, p.Status,
                p.CreatedByMachineId, p.CreatedByUsername, p.CreatedByFullName,
                p.CreatedAtUtc, p.UpdatedAtUtc, p.IsDeleted)).ToArray());
        });

        // 16a. Avatars & Shared Company Documents
        app.MapGet("/api/v1/collab/avatars", async (UserAvatarService avatars, CancellationToken ct) =>
        {
            IReadOnlyList<UserAvatarSyncItem> list = await avatars.GetAllAvatarsForSyncAsync(ct).ConfigureAwait(false);
            return Results.Ok(list.Select(a => new UserAvatarDto(a.MachineId, a.AvatarBase64, a.UpdatedAtUtc)).ToArray());
        });

        app.MapPost("/api/v1/collab/avatars", async (
            HttpContext http,
            AvatarSyncRequestDto req,
            LocalKeyStore keyStore,
            PolicyEngine policyEngine,
            UserAvatarService avatars,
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

            int changed = 0;
            foreach (UserAvatarDto av in req.Avatars)
            {
                if (av.UpdatedAtUtc.HasValue &&
                    await avatars.UpsertPeerAvatarAsync(av.MachineId, av.AvatarBase64, av.UpdatedAtUtc.Value, ct).ConfigureAwait(false))
                {
                    changed++;
                }
            }

            return Results.Ok(new { changed });
        });

        app.MapGet("/api/v1/collab/docs", async (SharedDocumentService docs, CancellationToken ct) =>
        {
            IReadOnlyList<SharedDocumentEntity> all = await docs.GetAllForSyncAsync(ct).ConfigureAwait(false);
            return Results.Ok(all.Select(d => new SharedDocumentDto(
                d.Id, d.CompanyId, d.Title, d.Category, d.Description, d.FileName,
                d.FileSha256, d.FileSizeBytes, d.UploadedByMachineId, d.UploadedByName,
                d.UploadedAtUtc, d.IsDeleted, d.UpdatedAtUtc)).ToArray());
        });

        app.MapPost("/api/v1/collab/docs/sync", async (
            HttpContext http,
            SharedDocumentSyncBatchDto req,
            LocalKeyStore keyStore,
            PolicyEngine policyEngine,
            SharedDocumentService docs,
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

            int changed = await docs.UpsertIncomingDocumentsAsync(req.Items.Select(x => new SharedDocumentEntity
            {
                Id = x.Id,
                CompanyId = x.CompanyId,
                Title = x.Title,
                Category = x.Category,
                Description = x.Description,
                FileName = x.FileName,
                VaultRelativePath = null,
                FileSha256 = x.FileSha256,
                FileSizeBytes = x.FileSizeBytes,
                UploadedByMachineId = x.UploadedByMachineId,
                UploadedByName = x.UploadedByName,
                UploadedAtUtc = x.UploadedAtUtc,
                IsDeleted = x.IsDeleted,
                UpdatedAtUtc = x.UpdatedAtUtc
            }), ct).ConfigureAwait(false);

            return Results.Ok(new { changed });
        });

        app.MapGet("/api/v1/collab/docs/{docId:guid}/download", async (
            Guid docId,
            IDbContextFactory<AppDbContext> appDbFactory,
            ILocalStoragePaths paths,
            HttpContext http,
            CancellationToken ct) =>
        {
            await using AppDbContext db = await appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            SharedDocumentEntity? doc = await db.SharedDocuments.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == docId && !d.IsDeleted, ct)
                .ConfigureAwait(false);

            if (doc is null || string.IsNullOrWhiteSpace(doc.VaultRelativePath))
            {
                return Results.NotFound();
            }

            string full = Path.GetFullPath(Path.Combine(paths.VaultDirectory, doc.VaultRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(full))
            {
                return Results.NotFound();
            }

            byte[] bytes = await File.ReadAllBytesAsync(full, ct).ConfigureAwait(false);
            http.Response.Headers["X-Ez-Sha256"] = doc.FileSha256;
            return Results.File(bytes, "application/octet-stream", doc.FileName);
        });
    }
}
