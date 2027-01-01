using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Zentriq.Api.Endpoints;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure;
using Zentriq.Infrastructure.Configuration;
using Zentriq.Infrastructure.Logging;
using Zentriq.Infrastructure.Secrets;

var paths = new ZentriqPaths();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
});

builder.Configuration
    .AddJsonFile(paths.ConfigFile, optional: true, reloadOnChange: false)
    .AddEnvironmentVariables("ZENTRIQ_");

builder.Host.UseWindowsService(o => o.ServiceName = "ZentriqApi");
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddZentriqFile(paths.Logs, "api");

var options = builder.Configuration.GetSection(ZentriqOptions.Section).Get<ZentriqOptions>() ?? new ZentriqOptions();
var httpOnly = builder.Environment.IsDevelopment() || Environment.GetEnvironmentVariable("ZENTRIQ_HTTP_ONLY") == "1";

builder.Services.AddZentriqInfrastructure(options, paths, "Zentriq.Api");

builder.Services.AddSingleton<AgentServer>();
builder.Services.AddSingleton(AgentPresence.Instance);   // live agent connections (presence long poll)
if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<AgentDiscovery>(); // LAN discovery for agents (UDP agent port)

// ---- Kestrel / HTTPS -------------------------------------------------------------------
// The certificate can be replaced while running (ConsoleCertificateRenewer: new server name or IP address).
var consoleCertificate = httpOnly ? null : new ConsoleCertificate(HttpsCertificate.Load(options, paths));
if (consoleCertificate is not null)
{
    builder.Services.AddSingleton(consoleCertificate);
    builder.Services.AddSingleton<ConsoleCertificateRenewer>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ConsoleCertificateRenewer>());
}
builder.WebHost.ConfigureKestrel((ctx, k) =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
    if (httpOnly)
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ZENTRIQ_HTTP_PORT"), out var p) ? p : 5080;
        k.ListenLocalhost(port);
        return;
    }
    var holder = consoleCertificate!;
    k.ListenAnyIP(options.Https.Port, l => l.UseHttps(new Microsoft.AspNetCore.Server.Kestrel.Https.HttpsConnectionAdapterOptions
    {
        ServerCertificateSelector = (_, _) => holder.Current,
        SslProtocols = ModernTls,
    }));
    if (options.Https.AgentPort > 0)
    {
        // Agents: mutual TLS. Any client certificate is accepted at the TLS layer; AgentEndpoints validates
        // it against the installation's agent CA and the agent registry (enrollment itself has no certificate).
        k.ListenAnyIP(options.Https.AgentPort, l => l.UseHttps(new Microsoft.AspNetCore.Server.Kestrel.Https.HttpsConnectionAdapterOptions
        {
            ServerCertificateSelector = (_, _) => holder.Current,
            SslProtocols = ModernTls,
            ClientCertificateMode = Microsoft.AspNetCore.Server.Kestrel.Https.ClientCertificateMode.AllowCertificate,
            ClientCertificateValidation = (_, _, _) => true,
            CheckCertificateRevocation = false,
        }));
    }
    if (options.Https.LoopbackHealthPort > 0)
        k.Listen(System.Net.IPAddress.Loopback, options.Https.LoopbackHealthPort); // health probes only (see HealthEndpoints)
});

// ---- Data protection (cookies, MFA secrets) --------------------------------------------
var dp = builder.Services.AddDataProtection()
    .SetApplicationName("Zentriq")
    .PersistKeysToFileSystem(new DirectoryInfo(paths.DataProtectionKeys));
if (OperatingSystem.IsWindows()) dp.ProtectKeysWithDpapi(protectToLocalMachine: true);

// ---- Authentication & authorization ----------------------------------------------------
builder.Services.AddAuthentication(AuthSchemes.Smart)
    .AddPolicyScheme(AuthSchemes.Smart, "Session or API token", o => o.ForwardDefaultSelector = AuthSchemes.Select)
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(ApiTokenAuthenticationHandler.Scheme, _ => { })
    .AddCookie(o =>
    {
        o.Cookie.Name = "zentriq.session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = httpOnly ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        // The cookie lasts as long as a session may (12 hours); inactivity ends it earlier (IdleSignout, Settings › Security).
        o.ExpireTimeSpan = Zentriq.Application.Security.SessionLifetime.Max;
        o.SlidingExpiration = true;
        o.Events = SessionEvents.Create();
    });
// Windows single sign-on (build 168): Kerberos / NTLM for /api/v1/auth/sso/windows only; the session itself stays the cookie.
if (OperatingSystem.IsWindows()) builder.Services.AddAuthentication().AddNegotiate();
builder.Services.AddAuthorization(o =>
{
    foreach (var p in Permissions.All)
        o.AddPolicy(p, policy => policy.RequireAuthenticatedUser().RequireClaim(ZentriqClaims.Permission, p));
    o.AddPolicy(Permissions.AnyAssetView, policy => policy.RequireAuthenticatedUser().RequireClaim(ZentriqClaims.Permission, Permissions.AssetViews));
    o.AddPolicy(Permissions.AnyAssetManage, policy => policy.RequireAuthenticatedUser().RequireClaim(ZentriqClaims.Permission, Permissions.AssetManages));
});

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("agent-enroll", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Zentriq Assistant (build 145): 20 questions a minute per user.
    o.AddPolicy("assistant", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst(Zentriq.Api.Infrastructure.ZentriqClaims.UserId)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy("password-reset", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = c =>
{
    c.ProblemDetails.Extensions["traceId"] = c.HttpContext.TraceIdentifier;
});
builder.Services.AddOpenApi("v1");
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<RequestContext>();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    // Times from browsers and agents arrive with their local offset; PostgreSQL (Npgsql) accepts only UTC.
    Zentriq.Application.UtcDateTimeOffsetConverter.AddTo(o.SerializerOptions);
});

var app = builder.Build();

// The dual-stack listener reports IPv4 clients as IPv4-mapped IPv6 (::ffff:a.b.c.d); record them as plain IPv4.
app.Use((ctx, next) =>
{
    if (ctx.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } mapped) ctx.Connection.RemoteIpAddress = mapped.MapToIPv4();
    return next(ctx);
});

app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, title) = ApiErrors.Map(ex);
    if (status >= 500) app.Logger.LogError(ex, "Unhandled error for {Path}", ctx.Request.Path);
    await Results.Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["traceId"] = ctx.TraceIdentifier }).ExecuteAsync(ctx);
}));
app.UseStatusCodePages();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<AgentPortMiddleware>();
if (!httpOnly) app.UseHsts();

app.UseDefaultFiles();
// The console's start page must never come from the browser cache: after an upgrade the browser would keep running the
// previous console. Its scripts and styles have content hashes in their names, so they can be cached for good.
var consoleFiles = new StaticFileOptions { OnPrepareResponse = c => ConsoleCache.Apply(c.Context) };
app.UseStaticFiles(consoleFiles);

app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<CsrfHeaderMiddleware>();
app.UseAuthorization();

app.MapHealthEndpoints();
var api = app.MapGroup("/api/v1");
// Data scope: scoped users read devices through their own connections (row-level security).
api.AddEndpointFilter<DataScopeFilter>();
api.MapSetupEndpoints();
api.MapAuthEndpoints();
api.MapAccountEndpoints(options);
api.MapSignInEndpoints();
api.MapAssetEndpoints();
api.MapNetworkEndpoints();
api.MapNetworkTopologyEndpoints();
api.MapVirtualizationEndpoints();
api.MapReconciliationEndpoints();
api.MapAiEndpoints();
api.MapNonItEndpoints();
api.MapAssetActionEndpoints();
api.MapActivityAndUninstallEndpoints();
api.MapDiscoveryEndpoints();
api.MapJobEndpoints();
api.MapDashboardEndpoints();
api.MapOverviewEndpoints();
api.MapDashboardInsightEndpoints();
api.MapLicensingEndpoints();
api.MapUserEndpoints();
api.MapRoleEndpoints();
api.MapAuditEndpoints();
api.MapSystemEndpoints();
api.MapBackupEndpoints();
api.MapLogEndpoints();
api.MapAssetSnapshotEndpoints();
api.MapOrganizationEndpoints();
api.MapCredentialEndpoints();
api.MapDirectoryEndpoints();
api.MapInventoryEndpoints();
api.MapAgentAdminEndpoints();
api.MapReportEndpoints();
api.MapVulnerabilityEndpoints();
api.MapSecurityEndpoints();
api.MapIntegrationEndpoints();
api.MapRemoteEndpoints();
api.MapTrustEndpoints();
api.MapDepartmentEndpoints();
api.MapLocationEndpoints();
api.MapAccessoryEndpoints();
api.MapLifecycleEndpoints();
api.MapWarrantyEndpoints();
api.MapCloudEndpoints();
api.MapAssistantEndpoints();
api.MapDeploymentEndpoints();
api.MapLicenseEndpoints();
api.MapReclaimEndpoints();
api.MapOverlapEndpoints();
api.MapRequestEndpoints();
api.MapExecutiveEndpoints();
api.MapDetectionEndpoints();
api.MapExperienceEndpoints();
api.MapSecurityPackEndpoints();
api.MapWebAppEndpoints();
api.MapPatchEndpoints();
api.MapPatchStagingEndpoints();
api.MapScriptEndpoints();
api.MapSelfServiceEndpoints();
app.MapAgentEndpoints();
api.MapPendingModuleEndpoints();
app.MapOpenApi("/api/openapi/{documentName}.json").RequireAuthorization(Permissions.SettingsManage);

// Unknown /api paths are 404 JSON; everything else is the single-page app.
app.MapFallback("/api/{**rest}", () => Results.Problem(statusCode: 404, title: "Not found"));
app.MapFallbackToFile("index.html", consoleFiles);

app.Run();

public partial class Program
{
    /// <summary>
    /// Console and agent port: TLS 1.2 and 1.3 only, whatever Windows still allows (Windows Server 2016–2022 keep TLS 1.0
    /// and 1.1 on unless an administrator turns them off). Agents and browsers have used TLS 1.2 for years.
    /// </summary>
    internal const SslProtocols ModernTls = SslProtocols.Tls12 | SslProtocols.Tls13;
}
