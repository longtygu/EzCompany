using System.Diagnostics;
using System.Net;
using EzCompany.Core.Abstractions;
using EzCompany.Core.Crypto;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using EzCompany.Core.LanAgent.Database;
using EzCompany.Core.LanAgent.Discovery;
using EzCompany.Core.LanAgent.Endpoints;
using EzCompany.Core.LanAgent.Models;
using EzCompany.Core.LanAgent.Pairing;
using EzCompany.Core.LanAgent.Recovery;
using EzCompany.Core.LanAgent.Security;
using EzCompany.Core.LanAgent.Vault;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EzCompany.Core.LanAgent;

public sealed record LanAgentOptions(bool BindLoopbackOnly = false, int PreferredPort = 0);

/// <summary>
/// Embedded Kestrel Minimal API host running inside every Ez Company workstation (Zero-SMB architecture).
/// </summary>
public sealed class LanAgentHost : IHostedService, IAsyncDisposable
{
    private readonly IServiceProvider _rootServices;
    private readonly LanAgentOptions _options;
    private readonly ISessionContext _session;
    private readonly ILogger<LanAgentHost> _logger;
    private WebApplication? _app;

    public LanAgentHost(
        IServiceProvider rootServices,
        LanAgentOptions options,
        ISessionContext session,
        ILogger<LanAgentHost> logger)
    {
        _rootServices = rootServices;
        _options = options;
        _session = session;
        _logger = logger;
    }

    public int BoundPort { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>()
        });

        builder.Logging.ClearProviders();

        IPAddress bindIp = _options.BindLoopbackOnly ? IPAddress.Loopback : IPAddress.Any;
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = 32 * 1024 * 1024;
            kestrel.Listen(bindIp, _options.PreferredPort);
        });

        // Bridge core singletons and logger factory from parent host into embedded Kestrel DI
        ILoggerFactory? parentLoggerFactory = _rootServices.GetService<ILoggerFactory>();
        if (parentLoggerFactory is not null)
        {
            builder.Services.AddSingleton(parentLoggerFactory);
        }

        builder.Services.AddSingleton(_options);
        builder.Services.AddSingleton(_rootServices.GetRequiredService<ILocalStoragePaths>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<ISessionContext>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<IPermissionService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<IEventBus>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<IAuditLogger>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<TimeProvider>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<Ed25519Service>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<AesGcmService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<LocalKeyStore>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<PolicyEngine>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<PasswordResetTicketService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<PairingSessionManager>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<AccountRecoveryManager>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<WorkTaskService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<CompanyBrandingService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<ChatService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<TimelinePlanService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<HrAttendanceService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<UserAvatarService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<LeaveRequestService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<AccountingLedgerService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<SharedDocumentService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<NonceReplayCache>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<LanTransportCipher>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<VaultPathGuard>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<DatabaseSnapshotService>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<IDbContextFactory<AppDbContext>>());
        builder.Services.AddSingleton(_rootServices.GetRequiredService<IDbContextFactory<TelemetryDbContext>>());

        _app = builder.Build();

        _app.Use(async (context, next) =>
        {
            var sw = Stopwatch.StartNew();
            await next().ConfigureAwait(false);
            sw.Stop();
            string admin = context.Items.TryGetValue("EzAdminName", out object? a) && a is string s ? s : "-";
            _logger.LogInformation(
                "LAN HTTP {Method} {Path} -> {StatusCode} ({ElapsedMs}ms) [Admin={Admin}]",
                context.Request.Method,
                context.Request.Path.Value,
                context.Response.StatusCode,
                sw.ElapsedMilliseconds,
                admin);
        });

        _app.UseMiddleware<LanRateLimitMiddleware>();
        _app.UseMiddleware<DirectorSignatureAuthMiddleware>();
        _app.UseMiddleware<LanTransportEncryptionMiddleware>();
        _app.UseRouting();

        _app.MapPairingAndAdminEndpoints();
        _app.MapTaskAndPeerEndpoints();
        _app.MapChatAndCollabEndpoints();
        _app.MapHrAndFinanceEndpoints();

        await _app.StartAsync(cancellationToken).ConfigureAwait(false);

        IServerAddressesFeature? addrFeature = _app.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>();

        string? firstAddr = addrFeature?.Addresses.FirstOrDefault();
        if (firstAddr is not null && Uri.TryCreate(firstAddr.Replace("0.0.0.0", "127.0.0.1"), UriKind.Absolute, out Uri? uri))
        {
            BoundPort = uri.Port;
            _session.CurrentLanPort = BoundPort;
        }

        _logger.LogInformation("EzCompany LAN Agent listening on port {Port}.", BoundPort);

        ILanDiscoveryService? discovery = _rootServices.GetService<ILanDiscoveryService>();
        discovery?.RefreshAdvertisement();
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }
    }

    public static async Task<int> MergeDirectorRegistryAsync(
        IDbContextFactory<AppDbContext> appDbFactory,
        IEnumerable<RegistryDeviceSyncDto> incoming,
        CancellationToken ct = default)
    {
        await using AppDbContext db = await appDbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        CompanyProfileEntity? company = await db.CompanyProfiles.AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (company is null)
        {
            return 0;
        }

        int changes = 0;
        foreach (RegistryDeviceSyncDto item in incoming)
        {
            if (item.CompanyId != company.CompanyId)
            {
                continue;
            }

            PairedDeviceEntity? local = await db.PairedDevices
                .FirstOrDefaultAsync(x => x.MachineId == item.MachineId, ct)
                .ConfigureAwait(false);

            if (local is null)
            {
                db.PairedDevices.Add(new PairedDeviceEntity
                {
                    Id = Guid.NewGuid(),
                    CompanyId = item.CompanyId,
                    MachineId = item.MachineId,
                    DevicePublicKeyBase64 = item.DevicePublicKeyBase64,
                    UserId = item.UserId,
                    Username = item.Username,
                    FullName = item.FullName,
                    Role = item.Role,
                    CurrentPolicyVersion = item.CurrentPolicyVersion,
                    CurrentPolicyJson = item.CurrentPolicyJson,
                    PendingPolicyJson = item.PendingPolicyJson,
                    LastKnownIp = item.LastKnownIp,
                    LastKnownPort = item.LastKnownPort,
                    AppVersion = item.AppVersion,
                    SchemaVersion = item.SchemaVersion,
                    PairedAtUtc = item.PairedAtUtc,
                    PairedByAdminName = item.PairedByAdminName
                });
                changes++;
            }
            else if (item.CurrentPolicyVersion > local.CurrentPolicyVersion)
            {
                local.DevicePublicKeyBase64 = item.DevicePublicKeyBase64;
                local.UserId = item.UserId;
                local.Username = item.Username;
                local.FullName = item.FullName;
                local.Role = item.Role;
                local.CurrentPolicyVersion = item.CurrentPolicyVersion;
                local.CurrentPolicyJson = item.CurrentPolicyJson;
                local.PendingPolicyJson = item.PendingPolicyJson;
                local.PairedByAdminName = item.PairedByAdminName;
                changes++;
            }
            else if (item.CurrentPolicyVersion == local.CurrentPolicyVersion &&
                     string.IsNullOrEmpty(local.PendingPolicyJson) &&
                     !string.IsNullOrEmpty(item.PendingPolicyJson))
            {
                local.PendingPolicyJson = item.PendingPolicyJson;
                changes++;
            }
        }

        if (changes > 0)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return changes;
    }
}
