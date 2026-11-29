using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EzCompany.Core.Data;

/// <summary>
/// Periodically prunes aged and excess <c>AuditLogs</c> rows so <c>app.db</c> stays fast and bounded.
/// </summary>
public sealed class AuditLogRetentionService : BackgroundService
{
    private readonly IDbContextFactory<AppDbContext> _appDbFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AuditLogRetentionService> _logger;

    public AuditLogRetentionService(
        IDbContextFactory<AppDbContext> appDbFactory,
        TimeProvider? timeProvider = null,
        ILogger<AuditLogRetentionService>? logger = null)
    {
        _appDbFactory = appDbFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AuditLogRetentionService>.Instance;
    }

    public async Task<int> PruneAsync(int maxAgeDays = 180, int maxRows = 50_000, CancellationToken ct = default)
    {
        await using AppDbContext db = await _appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        DateTimeOffset cutoff = _timeProvider.GetUtcNow().AddDays(-Math.Max(1, maxAgeDays));

        int deleted = await db.AuditLogs
            .Where(x => x.TimestampUtc < cutoff)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);

        int remaining = await db.AuditLogs.CountAsync(ct).ConfigureAwait(false);
        if (remaining > maxRows)
        {
            int excess = remaining - maxRows;
            List<Guid> oldestIds = await db.AuditLogs.AsNoTracking()
                .OrderBy(x => x.TimestampUtc)
                .Select(x => x.Id)
                .Take(excess)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (oldestIds.Count > 0)
            {
                deleted += await db.AuditLogs
                    .Where(x => oldestIds.Contains(x.Id))
                    .ExecuteDeleteAsync(ct)
                    .ConfigureAwait(false);
            }
        }

        if (deleted > 0)
        {
            _logger.LogInformation("Pruned {Deleted} old AuditLogs entries.", deleted);
        }

        return deleted;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
            await PruneAsync(ct: stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await PruneAsync(ct: stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "AuditLogRetentionService cycle skipped.");
        }
    }
}
