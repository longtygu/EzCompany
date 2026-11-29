using System.Collections.Concurrent;
using System.Net;
using EzCompany.Core.Abstractions;
using Microsoft.AspNetCore.Http;

namespace EzCompany.Core.LanAgent.Security;

/// <summary>
/// Per-IP sliding-window rate limiter protecting LAN pairing and API routes against brute-force or flood attacks.
/// </summary>
public sealed class LanRateLimitMiddleware
{
    private sealed class Bucket
    {
        public readonly object Gate = new();
        public readonly Queue<long> TimestampsMs = new();
    }

    private readonly RequestDelegate _next;
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _pairingMaxPerMinute;
    private readonly int _apiMaxPerMinute;
    private readonly bool _bypassLoopbackWhenIsolated;

    public LanRateLimitMiddleware(
        RequestDelegate next,
        LanAgentOptions options,
        int pairingMaxPerMinute = 25,
        int apiMaxPerMinute = 300,
        bool? bypassLoopbackOverride = null)
    {
        _next = next;
        _pairingMaxPerMinute = pairingMaxPerMinute;
        _apiMaxPerMinute = apiMaxPerMinute;
        _bypassLoopbackWhenIsolated = bypassLoopbackOverride ?? options.BindLoopbackOnly;
    }

    public async Task InvokeAsync(HttpContext context, IAuditLogger audit, TimeProvider timeProvider)
    {
        string path = context.Request.Path.Value ?? string.Empty;
        if (!path.StartsWith("/api/v1/", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        IPAddress? remoteIp = context.Connection.RemoteIpAddress;
        if (_bypassLoopbackWhenIsolated && remoteIp is not null && IPAddress.IsLoopback(remoteIp))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        bool isPairing = path.StartsWith("/api/v1/pairing/", StringComparison.OrdinalIgnoreCase);
        int limit = isPairing ? _pairingMaxPerMinute : _apiMaxPerMinute;
        string ipKey = remoteIp?.ToString() ?? "unknown";
        string bucketKey = $"{ipKey}:{(isPairing ? "pair" : "api")}";

        long nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        long windowStartMs = nowMs - 60_000;

        Bucket bucket = _buckets.GetOrAdd(bucketKey, _ => new Bucket());
        bool allowed;
        lock (bucket.Gate)
        {
            while (bucket.TimestampsMs.Count > 0 && bucket.TimestampsMs.Peek() < windowStartMs)
            {
                bucket.TimestampsMs.Dequeue();
            }

            if (bucket.TimestampsMs.Count >= limit)
            {
                allowed = false;
            }
            else
            {
                bucket.TimestampsMs.Enqueue(nowMs);
                allowed = true;
            }
        }

        if (!allowed)
        {
            try
            {
                await audit.LogAsync(
                    "LAN_RATE_LIMIT_EXCEEDED",
                    "core.lan",
                    path,
                    $"IP={ipKey};Limit={limit}/min",
                    "Warning",
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
            }

            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = "60";
            await context.Response.WriteAsJsonAsync(new
            {
                error = "RATE_LIMITED",
                message = "Quá nhiều yêu cầu trong 1 phút. Vui lòng thử lại sau."
            }).ConfigureAwait(false);
            return;
        }

        await _next(context).ConfigureAwait(false);
    }
}
