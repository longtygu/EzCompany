using EzCompany.Core.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EzCompany.Core.Data;

public static class DataServiceCollectionExtensions
{
    public static IServiceCollection AddEzData(this IServiceCollection services, ILocalStoragePaths paths)
    {
        services.AddSingleton<SqliteWalConnectionInterceptor>();

        services.AddDbContextFactory<AppDbContext>((sp, options) =>
        {
            SqliteWalConnectionInterceptor interceptor = sp.GetRequiredService<SqliteWalConnectionInterceptor>();
            options.UseSqlite($"Data Source={paths.AppDbPath};Cache=Shared")
                .AddInterceptors(interceptor);
        });

        services.AddDbContextFactory<TelemetryDbContext>((sp, options) =>
        {
            SqliteWalConnectionInterceptor interceptor = sp.GetRequiredService<SqliteWalConnectionInterceptor>();
            options.UseSqlite($"Data Source={paths.TelemetryDbPath};Cache=Shared")
                .AddInterceptors(interceptor);
        });

        services.AddSingleton<IAuditLogger, DatabaseAuditLogger>();
        services.AddSingleton<GenesisBootstrapService>();
        services.AddSingleton<WorkTaskService>();
        services.AddSingleton<CompanyBrandingService>();
        services.AddSingleton<ChatService>();
        services.AddSingleton<TimelinePlanService>();
        services.AddSingleton<HrAttendanceService>();
        services.AddSingleton<UserAvatarService>();
        services.AddSingleton<LeaveRequestService>();
        services.AddSingleton<AccountingLedgerService>();
        services.AddSingleton<ContractRegistryService>();
        services.AddSingleton<SharedDocumentService>();
        services.AddSingleton<AuditLogRetentionService>();
        services.AddHostedService(sp => sp.GetRequiredService<AuditLogRetentionService>());
        return services;
    }
}
