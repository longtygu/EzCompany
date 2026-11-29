using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EzCompany.Core.Crypto;

namespace EzCompany.Core.LanAgent.Security;

/// <summary>
/// Derives a company-scoped symmetric transit key from the pinned company Root Public Key + CompanyId
/// using HKDF-SHA256 and encrypts/decrypts LAN HTTP payloads via AES-256-GCM (Encrypt-then-MAC compatible).
/// </summary>
public sealed class LanTransportCipher
{
    public const string EncHeader = "X-Ez-Enc";
    public const string EncAlgo = "aes-256-gcm-v1";
    public const string EncNonceHeader = "X-Ez-Enc-Nonce";
    public const string EncTagHeader = "X-Ez-Enc-Tag";
    public const string AcceptEncHeader = "X-Ez-Accept-Enc";
    public const string OrigContentTypeHeader = "X-Ez-Orig-Content-Type";

    private static readonly byte[] HkdfInfo = "EzCompany-LAN-Transit-v1"u8.ToArray();
    private readonly AesGcmService _aesGcm;

    public LanTransportCipher(AesGcmService aesGcm)
    {
        _aesGcm = aesGcm;
    }

    public static byte[] DeriveCompanyTransitKey(Guid companyId, byte[] pinnedRootPublicKey32)
    {
        if (pinnedRootPublicKey32 is null || pinnedRootPublicKey32.Length != Ed25519Service.KeySizeBytes)
        {
            throw new ArgumentException("Pinned Root public key must be 32 bytes.", nameof(pinnedRootPublicKey32));
        }

        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            pinnedRootPublicKey32,
            outputLength: AesGcmService.KeySizeBytes,
            salt: companyId.ToByteArray(),
            info: HkdfInfo);
    }

    public static byte[] BuildAad(string method, string pathAndQuery, Guid companyId) =>
        Encoding.UTF8.GetBytes($"{method.ToUpperInvariant()}|{pathAndQuery}|{companyId:D}");

    public AesGcmEnvelope EncryptPayload(
        byte[] transitKey32,
        ReadOnlySpan<byte> plaintext,
        string method,
        string pathAndQuery,
        Guid companyId) =>
        _aesGcm.Encrypt(transitKey32, plaintext, BuildAad(method, pathAndQuery, companyId));

    public byte[] DecryptPayload(
        byte[] transitKey32,
        ReadOnlySpan<byte> ciphertext,
        string nonceBase64,
        string tagBase64,
        string method,
        string pathAndQuery,
        Guid companyId)
    {
        byte[] nonce = Convert.FromBase64String(nonceBase64);
        byte[] tag = Convert.FromBase64String(tagBase64);
        return _aesGcm.Decrypt(transitKey32, nonce, ciphertext, tag, BuildAad(method, pathAndQuery, companyId));
    }

    public bool TryEncryptOutgoingRequest(
        HttpRequestMessage request,
        ref byte[]? bodyBytes,
        Guid companyId,
        LocalKeyStore keyStore,
        string originalContentType = "application/json")
    {
        if (companyId == Guid.Empty)
        {
            return false;
        }

        byte[]? rootPub = keyStore.LoadPinnedRootPublicKey();
        if (rootPub is null || rootPub.Length != Ed25519Service.KeySizeBytes)
        {
            return false;
        }

        request.Headers.Remove(AcceptEncHeader);
        request.Headers.TryAddWithoutValidation(AcceptEncHeader, EncAlgo);

        if (bodyBytes is null || bodyBytes.Length == 0)
        {
            return true;
        }

        string pathAndQuery = request.RequestUri is not null && request.RequestUri.IsAbsoluteUri
            ? request.RequestUri.PathAndQuery
            : request.RequestUri?.ToString() ?? "/";

        byte[] key = DeriveCompanyTransitKey(companyId, rootPub);
        try
        {
            AesGcmEnvelope env = EncryptPayload(key, bodyBytes, request.Method.Method, pathAndQuery, companyId);
            bodyBytes = env.Ciphertext;
            request.Content = new ByteArrayContent(env.Ciphertext);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

            request.Headers.Remove(EncHeader);
            request.Headers.Remove(EncNonceHeader);
            request.Headers.Remove(EncTagHeader);
            request.Headers.Remove(OrigContentTypeHeader);
            request.Headers.TryAddWithoutValidation(EncHeader, EncAlgo);
            request.Headers.TryAddWithoutValidation(EncNonceHeader, Convert.ToBase64String(env.Nonce));
            request.Headers.TryAddWithoutValidation(EncTagHeader, Convert.ToBase64String(env.Tag));
            request.Headers.TryAddWithoutValidation(OrigContentTypeHeader, originalContentType);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public async Task<byte[]> ReadDecryptedResponseBytesAsync(
        HttpResponseMessage response,
        string method,
        string pathAndQuery,
        Guid companyId,
        LocalKeyStore keyStore,
        CancellationToken ct = default)
    {
        byte[] raw = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (!response.Headers.TryGetValues(EncHeader, out var encVals) ||
            !string.Equals(encVals.FirstOrDefault(), EncAlgo, StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }

        if (companyId == Guid.Empty)
        {
            throw new CryptographicException("Thiếu CompanyId để giải mã phản hồi LAN.");
        }

        byte[] rootPub = keyStore.LoadPinnedRootPublicKey()
            ?? throw new CryptographicException("Thiếu PinnedRootPublicKey để giải mã phản hồi LAN.");

        string nonceB64 = response.Headers.TryGetValues(EncNonceHeader, out var nv) ? nv.FirstOrDefault() ?? string.Empty : string.Empty;
        string tagB64 = response.Headers.TryGetValues(EncTagHeader, out var tv) ? tv.FirstOrDefault() ?? string.Empty : string.Empty;

        byte[] key = DeriveCompanyTransitKey(companyId, rootPub);
        try
        {
            return DecryptPayload(key, raw, nonceB64, tagB64, method, pathAndQuery, companyId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public async Task<T?> ReadDecryptedJsonAsync<T>(
        HttpResponseMessage response,
        string method,
        string pathAndQuery,
        Guid companyId,
        LocalKeyStore keyStore,
        CancellationToken ct = default)
    {
        byte[] plain = await ReadDecryptedResponseBytesAsync(response, method, pathAndQuery, companyId, keyStore, ct)
            .ConfigureAwait(false);
        if (plain.Length == 0)
        {
            return default;
        }

        return JsonSerializer.Deserialize<T>(plain, WebJsonOptions);
    }

    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);
}
