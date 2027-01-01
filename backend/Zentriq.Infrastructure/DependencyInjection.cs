using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zentriq.Application.Common;
using Zentriq.Application.Licensing;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Configuration;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Jobs;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Infrastructure.Setup;

namespace Zentriq.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers data access and core services. The application role's password comes from the
    /// protected app secrets file, or from ZENTRIQ_DB_APP_PASSWORD for development and CI.
    /// </summary>
    public static IServiceCollection AddZentriqInfrastructure(this IServiceCollection services, ZentriqOptions options, ZentriqPaths paths, string applicationName)
    {
        services.AddSingleton(options);
        services.AddSingleton(paths);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<ISecretProtector>(_ => SecretProtectorFactory.Create());
        services.AddSingleton<SecretStore>();

        var appSecrets = new Lazy<AppSecrets>(() => LoadAppSecrets(paths));
        services.AddSingleton<Func<AppSecrets>>(_ => () => appSecrets.Value);

        string AppConnectionString() => ConnectionStrings.Build(options.Database, options.Database.AppUser, appSecrets.Value.DbAppPassword, applicationName: applicationName);
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(AppConnectionString()).Build());
        services.AddSingleton(_ => new ScopedDataSources(AppConnectionString));
        services.AddDbContext<ZentriqDbContext>((sp, o) =>
            o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));

        services.AddSingleton(_ => EmbeddedPublicKeys.Load());
        services.AddSingleton<LicenseVerifier>();
        services.AddScoped<LicensingService>();
        services.AddScoped<LicenseImporter>();
        services.AddScoped<OnlineLicensing>();
        services.AddSingleton(_ => LicenseServerHttp.CreateDefault());
        services.AddScoped<InitializationService>();
        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddSingleton<AuditWriter>();
        services.AddSingleton<JobQueue>();
        services.AddSingleton<Zentriq.Infrastructure.Snapshots.AssetSnapshotStore>();
        services.AddSingleton<SqlMigrator>();
        services.AddSingleton<CredentialProtector>();
        services.AddSingleton<Zentriq.Infrastructure.ActiveDirectory.DirectoryStore>();
        services.AddSingleton<Zentriq.Infrastructure.Mail.MailService>();
        services.AddSingleton<Zentriq.Infrastructure.Licenses.LicenseNotifier>();
        services.AddSingleton(sp => new Zentriq.Infrastructure.Licenses.M365Sync(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<CredentialProtector>()));
        services.AddSingleton<Zentriq.Infrastructure.Licenses.Reclamation>();
        services.AddSingleton<Zentriq.Infrastructure.Lifecycle.EquipmentRequests>();
        services.AddSingleton<Zentriq.Infrastructure.Auth.SignInStore>();
        services.AddSingleton(_ => new Zentriq.Infrastructure.Auth.EntraOidc());
        services.AddSingleton(sp => new Zentriq.Infrastructure.Lifecycle.Warranty.WarrantyService(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<CredentialProtector>()));
        services.AddSingleton<Zentriq.Infrastructure.Vulnerabilities.VulnStore>();
        services.AddSingleton<Zentriq.Infrastructure.Vulnerabilities.VulnFeedService>();
        services.AddSingleton<Zentriq.Infrastructure.Reports.ReportDelivery>();
        services.AddSingleton<Zentriq.Infrastructure.Security.SecurityStore>();
        services.AddSingleton<Zentriq.Infrastructure.Remote.RemoteSupportService>();
        services.AddSingleton<Zentriq.Infrastructure.Integrations.IntegrationStore>();
        services.AddSingleton<Zentriq.Infrastructure.Cloud.CloudStore>();
        // Zentriq Assistant (build 145): documentation search, settings and history, and the answering service.
        services.AddSingleton(_ => new Zentriq.Infrastructure.Assistant.AssistantKnowledge());
        services.AddSingleton<Zentriq.Infrastructure.Assistant.AssistantStore>();
        services.AddSingleton<Zentriq.Infrastructure.Assistant.AssistantService>();
        services.AddSingleton<Zentriq.Infrastructure.Backup.BackupStore>();
        services.AddSingleton<Zentriq.Infrastructure.Integrations.ChannelSender>();
        services.AddScoped<Zentriq.Infrastructure.Inventory.InventoryStore>();
        return services;
    }

    private static AppSecrets LoadAppSecrets(ZentriqPaths paths)
    {
        var envPassword = Environment.GetEnvironmentVariable("ZENTRIQ_DB_APP_PASSWORD");
        var envInstallSecret = Environment.GetEnvironmentVariable("ZENTRIQ_INSTALL_SECRET");
        if (!string.IsNullOrEmpty(envPassword) && !string.IsNullOrEmpty(envInstallSecret))
            return new AppSecrets { DbAppPassword = envPassword, InstallSecret = envInstallSecret };
        return new SecretStore(SecretProtectorFactory.Create()).Read<AppSecrets>(paths.AppSecretsFile);
    }
}
