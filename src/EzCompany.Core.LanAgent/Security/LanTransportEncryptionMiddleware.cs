using System.Security.Cryptography;
using EzCompany.Core.Crypto;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace EzCompany.Core.LanAgent.Security;

/// <summary>
/// Server-side LAN payload decryption (after Ed25519 signature verification) and response encryption
/// when peers advertise <c>X-Ez-Accept-Enc: aes-256-gcm-v1</c>.
/// </summary>
public sealed class LanTransportEncryptionMiddleware
{
    private readonly RequestDelegate _next;

    public LanTransportEncryptionMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        LocalKeyStore keyStore,
        LanTransportCipher cipher,
        IDbContextFactory<AppDbContext> appDbFactory)
    {
        string path = context.Request.Path.Value ?? string.Empty;
        if (!path.StartsWith("/api/v1/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/pairing/", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        string pathAndQuery = $"{context.Request.Path.Value}{context.Request.QueryString.Value}";
        string method = context.Request.Method;
        bool hasEncryptedRequest = string.Equals(
            context.Request.Headers[LanTransportCipher.EncHeader].FirstOrDefault(),
            LanTransportCipher.EncAlgo,
            StringComparison.OrdinalIgnoreCase);

        bool wantsEncryptedResponse = string.Equals(
            context.Request.Headers[LanTransportCipher.AcceptEncHeader].FirstOrDefault(),
            LanTransportCipher.EncAlgo,
            StringComparison.OrdinalIgnoreCase);

        if (!hasEncryptedRequest && !wantsEncryptedResponse)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        byte[]? rootPub = keyStore.LoadPinnedRootPublicKey();
        if (rootPub is null || rootPub.Length != Ed25519Service.KeySizeBytes)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        Guid companyId;
        await using (AppDbContext db = await appDbFactory.CreateDbContextAsync(context.RequestAborted).ConfigureAwait(false))
        {
            CompanyProfileEntity? company = await db.CompanyProfiles.AsNoTracking().FirstOrDefaultAsync(context.RequestAborted).ConfigureAwait(false);
            companyId = company?.CompanyId ?? Guid.Empty;
        }

        if (companyId == Guid.Empty)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        byte[] transitKey = LanTransportCipher.DeriveCompanyTransitKey(companyId, rootPub);
        try
        {
            if (hasEncryptedRequest)
            {
                string nonceB64 = context.Request.Headers[LanTransportCipher.EncNonceHeader].FirstOrDefault() ?? string.Empty;
                string tagB64 = context.Request.Headers[LanTransportCipher.EncTagHeader].FirstOrDefault() ?? string.Empty;

                using var encMs = new MemoryStream();
                await context.Request.Body.CopyToAsync(encMs, context.RequestAborted).ConfigureAwait(false);
                byte[] cipherBytes = encMs.ToArray();

                byte[] plainBytes;
                try
                {
                    plainBytes = cipher.DecryptPayload(transitKey, cipherBytes, nonceB64, tagB64, method, pathAndQuery, companyId);
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "INVALID_LAN_CIPHERTEXT", message = "Không thể giải mã payload LAN AES-256-GCM." }, context.RequestAborted)
                        .ConfigureAwait(false);
                    return;
                }

                context.Request.Body = new MemoryStream(plainBytes);
                context.Request.ContentLength = plainBytes.Length;
                string origContentType = context.Request.Headers[LanTransportCipher.OrigContentTypeHeader].FirstOrDefault() ?? "application/json";
                context.Request.ContentType = origContentType;
            }

            if (!wantsEncryptedResponse)
            {
                await _next(context).ConfigureAwait(false);
                return;
            }

            Stream originalBody = context.Response.Body;
            using var respBuffer = new MemoryStream();
            context.Response.Body = respBuffer;
            try
            {
                await _next(context).ConfigureAwait(false);

                respBuffer.Position = 0;
                byte[] plainResp = respBuffer.ToArray();

                if (context.Response.StatusCode is >= 200 and < 300 && plainResp.Length > 0)
                {
                    AesGcmEnvelope env = cipher.EncryptPayload(transitKey, plainResp, method, pathAndQuery, companyId);
                    context.Response.Headers[LanTransportCipher.EncHeader] = LanTransportCipher.EncAlgo;
                    context.Response.Headers[LanTransportCipher.EncNonceHeader] = Convert.ToBase64String(env.Nonce);
                    context.Response.Headers[LanTransportCipher.EncTagHeader] = Convert.ToBase64String(env.Tag);
                    context.Response.ContentType = "application/octet-stream";
                    context.Response.ContentLength = env.Ciphertext.Length;
                    await originalBody.WriteAsync(env.Ciphertext, context.RequestAborted).ConfigureAwait(false);
                }
                else if (plainResp.Length > 0)
                {
                    await originalBody.WriteAsync(plainResp, context.RequestAborted).ConfigureAwait(false);
                }
            }
            finally
            {
                context.Response.Body = originalBody;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(transitKey);
        }
    }
}
