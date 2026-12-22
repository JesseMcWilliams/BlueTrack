using Microsoft.Extensions.DependencyInjection.Extensions;
using BlueTrack.Api;
using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Ldap;
using BlueTrack.Api.Notifications;
using BlueTrack.Api.RiskScoring;
using BlueTrack.Api.Secrets;
using ITfoxtec.Identity.Saml2.MvcCore.Configuration;
using ITfoxtec.Identity.Saml2.Schemas;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);

// D-230: the installer's appsettings.Site.json (connection string, HSTS,
// allowed file roots, environment name). After appsettings.{Environment}.json,
// before environment variables and command-line arguments; never in Development.
builder.Configuration.AddSiteSettingsFile(builder.Environment);

// D-377: the Windows Application log is for an installed site, which IIS runs as Production
// (D-230). Development is the API tests' hosts, E2E's API and `dotnet run`; on the shared dev
// host their starts and pulls landed in the real Application log among the dev site's lines.
if (builder.Environment.IsDevelopment())
{
    foreach (var eventLog in builder.Services.Where(d => d.ServiceType == typeof(ILoggerProvider)
                 && d.ImplementationType == typeof(Microsoft.Extensions.Logging.EventLog.EventLogLoggerProvider)).ToList())
    {
        builder.Services.Remove(eventLog);
    }
}

// Add services to the container.

builder.Services.AddControllers();
// D-194: database constraint violations become 409/400 ProblemDetails, not 500s.
builder.Services.AddExceptionHandler<BlueTrack.Api.Errors.ApiProblemExceptionHandler>();
builder.Services.AddExceptionHandler<BlueTrack.Api.Errors.SqlConstraintExceptionHandler>();
builder.Services.AddProblemDetails();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddHttpContextAccessor(); // AuditLogger needs the request's source IP

builder.Services.AddBlueTrackAuthentication(builder.Configuration, builder.Environment);

// Windows Integrated Authentication to SQL Server (D-30) -- no SQL login,
// no standing secret. See appsettings.json for the connection string shape.
builder.Services.AddSingleton<IDbConnectionFactory, SqlConnectionFactory>();
// D-381: the sign-in cookie's keys are kept in the database, so a recycle or restart doesn't sign everyone out.
builder.Services.AddBlueTrackDataProtection();
builder.Services.AddScoped<IdentityProviderRepository>();
builder.Services.AddScoped<AppUserRepository>();
builder.Services.AddScoped<AccountProgressRepository>();
builder.Services.AddScoped<ReportsRepository>();
builder.Services.AddScoped<TrendsRepository>();   // D-221
builder.Services.AddScoped<AuthorizationRepository>();
builder.Services.AddScoped<NegotiateProviderResolver>();
builder.Services.AddScoped<UserRightsResolver>();
builder.Services.AddScoped<CurrentUserResolver>();
builder.Services.AddSingleton<SafeScopeResolver>();   // D-429
builder.Services.AddScoped<RiskExceptionRepository>();
builder.Services.AddScoped<RiskExceptionExpiryRepository>();   // D-427
builder.Services.AddSingleton<BlueTrack.Api.RiskExceptions.RiskExceptionExpiryService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BlueTrack.Api.RiskExceptions.RiskExceptionExpiryService>());
builder.Services.AddScoped<ApplicationRepository>();
builder.Services.AddScoped<PlatformMappingRepository>();   // D-247
builder.Services.AddScoped<AuditLogger>();
builder.Services.AddScoped<FieldMetadataRepository>();
builder.Services.AddScoped<AppConfigRepository>();
builder.Services.AddScoped<RoleRepository>();
builder.Services.AddScoped<GroupRoleMappingRepository>();
builder.Services.AddScoped<SecretsStoreRepository>();
builder.Services.AddScoped<AuditRepository>();
builder.Services.AddScoped<ReferenceDataRepository>();
builder.Services.AddScoped<AccountProgressLockRepository>();
builder.Services.AddScoped<UserPreferenceRepository>();
builder.Services.AddScoped<SavedViewRepository>();   // D-440
builder.Services.AddScoped<RecordHistoryRepository>();   // D-442
builder.Services.AddScoped<ProgramGoalRepository>();   // D-443
builder.Services.AddScoped<ReportSubscriptionRepository>();   // D-444
builder.Services.AddSingleton<BlueTrack.Api.ScheduledReports.RightsSnapshotRecorder>();
builder.Services.AddSingleton<BlueTrack.Api.ScheduledReports.ReportRequestPipeline>();
builder.Services.AddSingleton<BlueTrack.Api.ScheduledReports.ReportRequestRunner>();
builder.Services.AddSingleton<BlueTrack.Api.ScheduledReports.ScheduledReportRunner>();
builder.Services.AddHostedService<BlueTrack.Api.ScheduledReports.ScheduledReportBackgroundService>();
builder.Services.AddScoped<DeploymentRepository>();
builder.Services.AddScoped<NotificationRepository>();
builder.Services.AddScoped<CredentialRepository>();
builder.Services.AddScoped<LdapConfigRepository>();
builder.Services.AddScoped<LdapContextFactory>();
builder.Services.AddScoped<LdapGroupMemberResolver>();
builder.Services.AddScoped<IDirectoryGroupReader, AdTokenGroupsReader>();   // D-303
builder.Services.AddScoped<DirectoryGroups>();
builder.Services.AddScoped<TargetRepository>();
builder.Services.AddScoped<TagRepository>();   // D-409
builder.Services.AddScoped<AccessGroupRepository>();
builder.Services.AddScoped<RiskScoringImportRepository>();
builder.Services.AddScoped<TargetMatchReviewRepository>();
builder.Services.AddScoped<ImportMappingProfileRepository>();
builder.Services.AddScoped<RiskScoreReportRepository>();
builder.Services.AddScoped<SafeDetailRepository>();   // D-308
builder.Services.AddScoped<SafeListRepository>();   // D-423
builder.Services.AddScoped<PowerBiRepository>();   // D-314
builder.Services.AddScoped<DatabaseUsageRepository>();   // D-392
builder.Services.AddScoped<DataPurgeRepository>();   // D-393
builder.Services.AddScoped<BlueTrack.Api.Dna.DnaRepository>();   // D-325
builder.Services.AddScoped<BlueTrack.Api.Dna.DnaImportService>();   // D-341
builder.Services.AddScoped<BlueTrack.Api.Dna.DnaTrackRuleRepository>();   // D-342
builder.Services.AddScoped<BlueTrack.Api.PendingAccounts.PendingAccountRepository>();   // D-391
builder.Services.AddScoped<RiskScoreBandRepository>();
builder.Services.AddScoped<RiskDefaultsRepository>();   // D-349
builder.Services.AddScoped<TargetMatchingService>();
builder.Services.AddScoped<ImportMappingService>();
// Data Sources phase 1: the CSV import logic, shared by the Bulk Actions
// uploads and the scheduled data feeds (Design_Data-Sources.md).
builder.Services.AddScoped<BlueTrack.Api.Imports.RiskScoringImportService>();
builder.Services.AddScoped<BlueTrack.Api.Imports.ApplicationMappingImportService>();
builder.Services.AddScoped<BlueTrack.Api.AccountProgress.AccountProgressSaveService>();
builder.Services.AddScoped<BlueTrack.Api.AccountProgress.ExceptionAccountLinker>();   // D-426
builder.Services.AddScoped<BlueTrack.Api.AccountProgress.AccountProgressBulkEditService>();
builder.Services.AddScoped<BlueTrack.Api.AccountProgress.AccountProgressImportService>();   // D-318
builder.Services.AddScoped<AccountDeletionRepository>();
builder.Services.AddScoped<DecommissionRepository>();
builder.Services.AddScoped<BlueTrack.Api.Reports.ReportExportService>();   // D-220
builder.Services.AddScoped<BlueTrack.Api.BulkActions.BulkActionRunner>();
builder.Services.AddScoped<BlueTrack.Api.AccountProgress.AccountDeletionService>();
builder.Services.AddScoped<BlueTrack.Api.Imports.RiskExceptionImportService>();

// D-13/D-82: cached rights per identity, backed by
// Microsoft.Extensions.Caching.SqlServer (web.distributed_cache) -- see
// UserRightsCache's own comment on why this isn't an ASP.NET Core
// cookie-based Session.
builder.Services.AddDistributedSqlServerCache(options =>
{
    options.ConnectionString = builder.Configuration.GetConnectionString("BlueTrackDb")
        ?? throw new InvalidOperationException("Missing ConnectionStrings:BlueTrackDb in configuration.");
    options.SchemaName = "web";
    options.TableName = "distributed_cache";
});
builder.Services.AddScoped<UserRightsCache>();
// D-243: API keys, and the tokens they are exchanged for.
builder.Services.AddMemoryCache();
builder.Services.AddScoped<BlueTrack.Api.ApiAccess.ApiKeyRepository>();
builder.Services.AddScoped<BlueTrack.Api.ApiAccess.ApiClientMappingRepository>();
builder.Services.AddHostedService<BlueTrack.Api.ApiAccess.ApiKeyPurgeService>();
builder.Services.AddSingleton<BlueTrack.Api.DataPurge.DataPurgeService>();   // D-393
builder.Services.AddHostedService(sp => sp.GetRequiredService<BlueTrack.Api.DataPurge.DataPurgeService>());
builder.Services.AddSingleton<BlueTrack.Api.ApiAccess.IIdpMetadataSource, BlueTrack.Api.ApiAccess.OidcIdpMetadataSource>();
builder.Services.AddScoped<BlueTrack.Api.ApiAccess.IdpTokenValidator>();
builder.Services.AddSingleton<BlueTrack.Api.ApiAccess.ApiTokenService>();
builder.Services.AddSingleton<BlueTrack.Api.Security.AllowedFileRoots>();   // D-197

// Secrets Storage (D-16/D-32/D-79/D-80). Vault-lookup backends (CyberArk
// CP/CCP so far) register as IVaultSecretProvider -- Scoped, not Singleton,
// since they depend on SecretsStoreRepository (Scoped, per the
// SqlConnectionFactory pattern every other repository here follows).
// VaultSecretProviderResolver picks whichever one matches the currently-
// active web.secrets_store row. Windows DPAPI doesn't fit that shape at
// all (D-79) -- it registers as the separate ILocalSecretProtector instead.
#if CYBERARK_CP
// Only when built with the CyberArk SDK present (D-169, App/CyberArkSdk.targets).
builder.Services.AddScoped<IVaultSecretProvider, CyberArkCpSecretsProvider>();
#endif
// D-202: the secrets clients don't follow redirects (a 307/308 would re-send
// Conjur's API key, or fetch a CCP "secret", from another host) and time out
// after 30 seconds instead of HttpClient's 100.
static void ConfigureSecretsHttpClient(IHttpClientBuilder client) => client
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<SecretFallbackCache>();
ConfigureSecretsHttpClient(builder.Services.AddHttpClient(nameof(CyberArkCcpSecretsProvider)));
builder.Services.AddScoped<IVaultSecretProvider, CyberArkCcpSecretsProvider>();
builder.Services.AddScoped<VaultSecretProviderResolver>();
builder.Services.AddSingleton<ILocalSecretProtector, WindowsDpapiProtector>();

// D-118: makes WindowsDpapi usable as a real Secrets Store backend too
// (previously it had no IVaultSecretProvider at all, so the Secrets Store
// health check always reported Unhealthy while it was the active backend).
// DpapiCredentialResolver is Scoped since it depends on IDbConnectionFactory-
// backed repositories, same as everything else here.
builder.Services.AddScoped<DpapiCredentialResolver>();
builder.Services.AddScoped<IVaultSecretProvider, WindowsDpapiVaultSecretsProvider>();

// D-84: Azure Key Vault, AWS Secrets Manager, and CyberArk Conjur -- built
// as a placeholder framework ahead of real connection details (structurally
// real SDK/REST calls, unverified against a live service). Each reads its
// own settings from web.secrets_store.BackendSettings and, where it needs
// a credential to authenticate to its own remote service, decrypts it via
// ILocalSecretProtector -- a provider bootstrapping its own credential
// can't recursively depend on "the active secrets store."
builder.Services.AddScoped<IVaultSecretProvider, AzureKeyVaultSecretsProvider>();
builder.Services.AddScoped<IVaultSecretProvider, AwsSecretsManagerSecretsProvider>();
ConfigureSecretsHttpClient(builder.Services.AddHttpClient(nameof(CyberArkConjurSecretsProvider)));
builder.Services.AddScoped<IVaultSecretProvider, CyberArkConjurSecretsProvider>();

// SAML (D-84/D-23): ITfoxtec.Identity.Saml2.MvcCore's own cookie-based
// session for the SAML sign-in flow (Saml2Controller) -- a separate,
// dedicated scheme (Saml2Constants.AuthenticationScheme, "saml2") from
// OIDC's Cookies scheme (AuthenticationExtensions.cs), since the two
// libraries manage their own sign-in independently. SameSite=None +
// Secure=Always because the IdP's POST back to our ACS endpoint (D-25's
// SAML Security Hardening) is a cross-site request.
builder.Services.AddSaml2(
    loginPath: "/api/auth/saml/login",
    slidingExpiration: true,
    accessDeniedPath: "/api/auth/saml/login",
    sessionStore: null,
    cookieSameSite: SameSiteMode.None,
    cookieDomain: null,
    cookieSecurePolicy: CookieSecurePolicy.Always,
    cookieName: "BlueTrack.Saml2");

// Confirmed by testing (D-84): AddSaml2() resets AuthenticationOptions'
// Default(Challenge)Scheme to its own "saml2" cookie scheme, which broke
// Windows Integrated auth entirely (a bare 401 with no WWW-Authenticate
// header, instead of the Negotiate challenge round trip). Forcing it back
// to the primary scheme here, after AddSaml2(), restores the original
// default -- SAML/OIDC are only ever reached via an explicit
// Challenge(..., "OIDC") or Saml2Controller's own redirect, never as the
// app's automatic default.
// D-156/D-162: reuses AddBlueTrackAuthentication's own scheme-selection
// logic (GetPrimaryAuthenticationScheme) rather than duplicating it, so
// this can never drift out of sync with which scheme was actually
// registered there -- referencing a scheme that was never registered
// (Negotiate skipped for D-156 or D-162) would throw the first time
// anything needed the default (an anonymous request, for instance).
var postSamlDefaultScheme = AuthenticationExtensions.GetPrimaryAuthenticationScheme(builder.Configuration, builder.Environment);
builder.Services.Configure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(options =>
{
    options.DefaultScheme = postSamlDefaultScheme;
    options.DefaultAuthenticateScheme = postSamlDefaultScheme;
    options.DefaultChallengeScheme = postSamlDefaultScheme;
});

// D-209: Idle Timeout ends the cookie-based sessions (OIDC/DevFakeAuth and
// SAML) on the server too, so one whose tab was closed doesn't stay valid.
// PostConfigure, after both schemes are registered; the scheme setup itself
// is unchanged.
builder.Services.PostConfigure<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(
    Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme, IdleSessionValidator.Attach);
builder.Services.PostConfigure<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(
    ITfoxtec.Identity.Saml2.Schemas.Saml2Constants.AuthenticationScheme, IdleSessionValidator.Attach);

builder.Services.AddScoped<Saml2ConfigurationFactory>();
builder.Services.AddSingleton<SamlTokenReplayCache>();   // D-198

// Notifications (Design_Notifications.md, D-115): a general, reusable
// "send this alert to the admins" capability. INotificationSender is
// Scoped (SmtpNotificationSender depends on NotificationRepository,
// itself Scoped) -- NotificationCheckBackgroundService, a Singleton,
// creates its own scope per check cycle rather than depending on these
// directly. INotificationCheck has multiple registrations, same pattern
// as IVaultSecretProvider -- adding a trigger is a new
// AddScoped<INotificationCheck, ...> line, not a change to the background
// service itself.
builder.Services.AddScoped<INotificationSender, SmtpNotificationSender>();
// D-223: OAuth2 (XOAUTH2) SMTP sign-in. The token service is a Singleton so
// its in-memory token cache is shared; its HttpClient doesn't follow
// redirects (D-202) and each try has its own 10-second limit (D-215).
builder.Services.AddSingleton<ISmtpTransportFactory, MailKitSmtpTransportFactory>();
ConfigureSecretsHttpClient(builder.Services.AddHttpClient(BlueTrack.Api.Notifications.OAuth.SmtpOAuthTokenService.HttpClientName));
builder.Services.AddSingleton<BlueTrack.Api.Notifications.OAuth.SmtpOAuthTokenService>();
builder.Services.AddScoped<NotificationRecipientResolver>();   // D-216
builder.Services.AddScoped<BreakGlassAccountRepository>();
builder.Services.AddSingleton<BreakGlassAlerter>();
builder.Services.AddSingleton<SignInRejectedAlerter>();          // D-285
builder.Services.AddScoped<SignInRejectionRecorder>();
builder.Services.AddSingleton<ISamlCertificateLookup, StoreSamlCertificateLookup>();   // D-287
builder.Services.AddScoped<INotificationCheck, DevFakeAuthEnabledCheck>();
builder.Services.AddScoped<INotificationCheck, NightlyImportFailedCheck>();     // D-222
builder.Services.AddScoped<INotificationCheck, BlueTrack.Api.CyberArkDirect.SelfHostedPullFailedCheck>();   // D-250
builder.Services.AddScoped<INotificationCheck, BlueTrack.Api.CyberArkDirect.SelfHostedPullMissedCheck>();   // D-363
builder.Services.AddScoped<INotificationCheck, OverdueRiskExceptionsCheck>();   // D-222
builder.Services.AddScoped<INotificationCheck, RiskExceptionRemindersCheck>();   // D-427
builder.Services.AddScoped<INotificationCheck, WeeklySummaryCheck>();           // D-222
builder.Services.AddScoped<INotificationCheck, ApiKeyExpiringCheck>();          // D-243
builder.Services.AddScoped<INotificationCheck, ApiKeyExpiredCheck>();           // D-243
builder.Services.AddScoped<INotificationCheck, SamlCertificateExpiringCheck>();  // D-287
builder.Services.AddScoped<INotificationCheck, CpmHealthCheck>();                // D-288
builder.Services.AddScoped<INotificationCheck, AuditChainBrokenCheck>();         // D-295
builder.Services.AddScoped<INotificationCheck, RunStalledCheck>();               // D-348
builder.Services.AddScoped<INotificationCheck, AdDiscoveryNewOuAccountCheck>();  // D-385
// D-430: failures, Risk Exception events and two more daily digests.
builder.Services.AddScoped<RiskExceptionEventReader>();
builder.Services.AddScoped<ApplicationRecipients>();
builder.Services.AddScoped<AccountOwners>();   // D-437
builder.Services.AddScoped<BlueTrack.Api.Backups.ScheduledBackupStatusReader>();   // D-434
builder.Services.AddScoped<INotificationCheck, BackupMissingCheck>();   // D-434
// D-432: the webhook channel. No redirects (a 307 would re-post to another host) and a 15-second timeout.
builder.Services.AddScoped<NotificationWebhookRepository>();
builder.Services.AddScoped<BlueTrack.Api.Notifications.Webhooks.NotificationWebhookDispatcher>();
builder.Services.AddSingleton<BlueTrack.Api.Notifications.Webhooks.IWebhookPoster, BlueTrack.Api.Notifications.Webhooks.HttpWebhookPoster>();
builder.Services.AddHttpClient(BlueTrack.Api.Notifications.Webhooks.HttpWebhookPoster.HttpClientName)
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });   // D-431
builder.Services.AddScoped<INotificationCheck, DataFeedFailedCheck>();
builder.Services.AddScoped<INotificationCheck, BackupFailedCheck>();
builder.Services.AddScoped<INotificationCheck, AdDiscoveryFailedCheck>();
builder.Services.AddScoped<INotificationCheck, RiskExceptionRequestedCheck>();
builder.Services.AddScoped<INotificationCheck, RiskExceptionDecidedCheck>();
builder.Services.AddScoped<INotificationCheck, RiskExceptionEditedCheck>();
builder.Services.AddScoped<INotificationCheck, RemediationOverdueCheck>();
builder.Services.AddScoped<INotificationCheck, SafeAccessPolicyFailingCheck>();
builder.Services.AddHostedService<NotificationCheckBackgroundService>();

// AD Account Discovery (2026-09-16): same same-process-BackgroundService
// shape as Notifications above, for the same reason -- talking to LDAP
// doesn't need a separate process, just its own DI scope per run.
builder.Services.AddScoped<DiscoveredAccountRepository>();
builder.Services.AddScoped<BlueTrack.Api.AdDiscovery.IAdDirectory, BlueTrack.Api.AdDiscovery.LdapAdDirectory>();   // D-214
builder.Services.AddScoped<BlueTrack.Api.CyberArkDirect.SafeGroupAdExpansionService>();   // D-281
builder.Services.AddScoped<SafeAccessRepository>();   // D-281/D-282
builder.Services.AddScoped<ProgressRuleRepository>();   // D-283/D-284
builder.Services.AddScoped<SafeAccessPolicyRepository>();   // D-300/D-301
builder.Services.AddScoped<CpmHealthRepository>();      // D-288
builder.Services.AddScoped<AccountUseReportRepository>();      // D-390
builder.Services.AddScoped<SafeAdministratorsRepository>();   // D-335
builder.Services.AddScoped<EtlRunRepository>();   // D-337
builder.Services.AddScoped<RunStallDetector>();   // D-348
builder.Services.AddScoped<BlueTrack.Api.CyberArkDirect.MissedPullDetector>();   // D-363
builder.Services.AddScoped<AdAccountDiscoveryService>();
builder.Services.AddScoped<AdDiscoveryRunRepository>();   // D-317
builder.Services.AddScoped<AdDiscoveryScopeRepository>();   // D-385
builder.Services.AddSingleton<AdDiscoveryRunner>();   // D-317: one run at a time, for the schedule and Run now
builder.Services.AddScoped<AccountClassificationRepository>();   // D-233
builder.Services.AddScoped<BlueTrack.Api.AdDiscovery.AccountClassificationService>();
builder.Services.AddHostedService<AdAccountDiscoveryBackgroundService>();
// D-436: owners from the directory -- the picker, exact matching of owner text, and the refresh after discovery.
builder.Services.AddScoped<BlueTrack.Api.Owners.IPeopleDirectory, BlueTrack.Api.Owners.LdapPeopleDirectory>();
builder.Services.AddScoped<BlueTrack.Api.Owners.DirectoryPersonRepository>();
builder.Services.AddScoped<BlueTrack.Api.Owners.OwnerDirectoryService>();
builder.Services.AddSingleton<BlueTrack.Api.Owners.OwnerMatchSignal>();
builder.Services.AddSingleton<BlueTrack.Api.Owners.OwnerDirectoryBackgroundService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BlueTrack.Api.Owners.OwnerDirectoryBackgroundService>());

// D-181 (Data Sources phase 2): scheduled CSV feeds over the phase 1 import
// services. DataFeedRunner is a Singleton so its one-run-at-a-time gate is
// shared by the nightly schedule and every Run now request.
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<DataFeedRepository>();
builder.Services.AddScoped<CyberArkSourceConfigRepository>();   // D-211
// D-248: Self-Hosted Direct. The pull service and its repository are Scoped like the other repositories; the
// runner is a Singleton so its one-at-a-time gate spans the nightly pull and Run now.
builder.Services.AddScoped<BlueTrack.Api.CyberArkDirect.SelfHostedDirectRepository>();
builder.Services.AddScoped<BlueTrack.Api.CyberArkDirect.SelfHostedDirectPullService>();
builder.Services.AddSingleton<BlueTrack.Api.CyberArkDirect.SelfHostedDirectRunner>();
builder.Services.AddHostedService<BlueTrack.Api.CyberArkDirect.SelfHostedDirectBackgroundService>();
builder.Services.AddHttpClient(BlueTrack.Api.CyberArkDirect.SelfHostedDirectPullService.HttpClientName)
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromMinutes(5))
    // D-312: UseCookies (the default, said here on purpose) keeps a load balancer's sticky-session cookie, so the one
    // logon of a pull or test and every call after it reach the same PVWA, as CyberArk requires of a load balancer.
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = true });
builder.Services.AddScoped<AccountInventoryRepository>();   // D-212
builder.Services.AddScoped<PossibleMatchRepository>();
builder.Services.AddScoped<EntitlementMemberResolutionRepository>();   // D-232
builder.Services.AddSingleton<BlueTrack.Api.DataFeeds.IHostResolver, BlueTrack.Api.DataFeeds.DnsHostResolver>();
builder.Services.AddScoped<BlueTrack.Api.Imports.AccountInventoryImportService>();
builder.Services.AddSingleton<BlueTrack.Api.DataFeeds.DataFeedRunner>();
builder.Services.AddHostedService<BlueTrack.Api.DataFeeds.DataFeedBackgroundService>();
// D-200: scheduled database backups.
builder.Services.AddScoped<BackupRunRepository>();
// D-361: each start and clean stop of the API, for the Deployment page. A Singleton hosted service, so the scheduled
// services can find this process's row (CurrentRunKey).
builder.Services.AddScoped<ApiRunRepository>();
// D-371: gives memory back to Windows after a pull or a DNA import.
builder.Services.AddSingleton<MemoryReleaser>();
builder.Services.AddSingleton<BlueTrack.Api.HealthChecks.ApiRunRecorder>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BlueTrack.Api.HealthChecks.ApiRunRecorder>());
builder.Services.AddHostedService<BlueTrack.Api.Backups.ScheduledBackupService>();
// D-234: SIEM forwarding (audit log as CEF over syslog, TCP or TLS). The forwarder is a Singleton so its
// owner ID (the lease) is one per process; it makes its own short-lived connections.
builder.Services.AddScoped<SiemForwardingRepository>();
builder.Services.AddSingleton<BlueTrack.Api.Siem.ISyslogTransport, BlueTrack.Api.Siem.SyslogTransport>();
builder.Services.AddSingleton(sp => new BlueTrack.Api.Siem.SiemForwarder(
    sp.GetRequiredService<IDbConnectionFactory>(),
    sp.GetRequiredService<BlueTrack.Api.Siem.ISyslogTransport>(),
    sp.GetRequiredService<ILogger<BlueTrack.Api.Siem.SiemForwarder>>()));
builder.Services.AddHostedService<BlueTrack.Api.Siem.SiemForwardingBackgroundService>();
// D-295: the audit log's seals. A Singleton, so the decrypted HMAC key is read once per process.
builder.Services.AddSingleton<BlueTrack.Api.Audit.AuditChainService>();
builder.Services.AddHostedService<BlueTrack.Api.Audit.AuditChainBackgroundService>();

// D-96 Part 3.2: real, custom IHealthCheck implementations (this app's own
// checks, not third-party health-check packages) -- consumed via
// HealthCheckService directly from DeploymentController, not an anonymous
// /health route (see that controller's own comment on why).
builder.Services.AddHealthChecks()
    .AddCheck<BlueTrack.Api.HealthChecks.SqlServerHealthCheck>("SQL Server")
    .AddCheck<BlueTrack.Api.HealthChecks.SecretsStoreHealthCheck>("Secrets Store")
    .AddCheck<BlueTrack.Api.HealthChecks.IdentityProvidersHealthCheck>("Identity Providers")
    .AddCheck<BlueTrack.Api.HealthChecks.BackupFolderHealthCheck>("Backup Folder")
    .AddCheck<BlueTrack.Api.HealthChecks.ScheduledBackupHealthCheck>("Scheduled Backup")   // D-434
    .AddCheck<BlueTrack.Api.HealthChecks.SiemForwardingHealthCheck>("SIEM Forwarding")    // D-234
    .AddCheck<BlueTrack.Api.HealthChecks.PullAndLoadHealthCheck>("Pull and Load");      // D-348

// One authorization policy per permission (D-05/D-61) -- see
// AuthorizationExtensions for how [Authorize(Policy = Permissions.X)] maps
// onto the "permission" claim PermissionClaimsTransformation adds.
builder.Services.AddBlueTrackAuthorization();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// D-444: keeps the pipeline from here on, so a scheduled report can request its export in process, as its
// subscriber (ReportRequestRunner). Routing is called here explicitly, so it runs inside what is kept;
// left implicit, WebApplication would put it before this point.
app.Use(next =>
{
    app.Services.GetRequiredService<BlueTrack.Api.ScheduledReports.ReportRequestPipeline>().Pipeline = next;
    return next;
});
app.UseRouting();

app.UseExceptionHandler();
// D-197: HSTS tells browsers to use HTTPS only for this host from now on --
// only where the site has a trusted certificate (Security:EnableHsts, set by
// the installer when a real certificate thumbprint is given), since browsers
// then refuse to click through a self-signed certificate's warning.
if (!app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Security:EnableHsts"))
{
    app.UseHsts();
}
app.UseHttpsRedirection();

// D-197: requests that change data must carry X-Requested-With (CSRF defence).
app.UseMiddleware<BlueTrack.Api.Security.RequireApiRequestHeaderMiddleware>();

app.UseAuthentication();

// app.UseSaml2() must run before the cookie-preference middleware below,
// not after -- found 2026-09-23 (D-149): ITfoxtec's SAML middleware resets
// context.User back to whatever UseAuthentication() originally produced
// (Negotiate's WindowsIdentity, when present) on *every* request, not just
// SAML-specific routes -- confirmed directly with a temporary debug header
// showing context.User flip back to the NTLM identity immediately after
// UseSaml2() ran, even though the middleware before it had just set it to
// the cookie principal. Same class of "ITfoxtec.Identity.Saml2 has
// surprising unconditional side effects on the auth pipeline" finding as
// D-86 (which broke Windows Integrated auth outright the first time this
// library was wired in) -- always regression-test Windows auth after
// touching anything here.
app.UseSaml2();

// D-84: OIDC/SAML fallback -- Negotiate is still the app's actual default
// scheme (AuthenticationExtensions.cs's own comment explains why a policy
// scheme broke Kestrel's Negotiate integration when tried). Check for an
// explicit cookie-based session (OIDC's Cookies scheme, SAML's own "saml2"
// scheme via ITfoxtec, or DevFakeAuth's dev-only test sign-in, which also
// rides the Cookie scheme) and prefer it over whatever Negotiate already
// authenticated -- so [Authorize] downstream sees an authenticated user
// without every controller needing to list every scheme explicitly.
//
// D-149 (2026-09-23): this used to only check the cookie when Negotiate
// had NOT already authenticated the request (`if (context.User.Identity
// is not { IsAuthenticated: true })`). On a domain-joined machine talking
// to a trusted-zone host (localhost included), the browser completes
// Negotiate silently and automatically, so that guard was true almost
// every time -- meaning an explicit sign-in via OIDC/SAML/DevFakeAuth's
// test endpoint was silently overridden by whichever real Windows account
// happened to be running the browser, every single request. Found via
// Playwright E2E tests: every `signInAs(page, 'TestUser.Approver')`-style
// call succeeded at the HTTP level, but the resulting session was actually
// authenticated as the real local Windows account, not the intended
// simulated role, explaining a whole class of role/permission-dependent
// test failures that looked like environmental flakiness. Now the cookie
// check always runs and wins when it succeeds -- Negotiate's identity is
// only left in place when no cookie session exists at all, which is the
// normal case for a real Windows-Integrated-Auth-only user and is
// unaffected by this change. Must run after app.UseSaml2() above, not
// before, or ITfoxtec's own reset (see that comment) undoes this again.
app.Use(async (context, next) =>
{
    foreach (var scheme in new[] { CookieAuthenticationDefaults.AuthenticationScheme, Saml2Constants.AuthenticationScheme })
    {
        var result = await context.AuthenticateAsync(scheme);
        if (result.Succeeded && result.Principal is not null)
        {
            context.User = result.Principal;
            break;
        }
    }

    await next(context);
});

// D-243: "Authorization: Bearer <token>" from an API key's token exchange.
// Last before authorization on purpose: it replaces whatever the middleware
// above left in context.User, and a bearer request never falls back to
// Windows or a cookie. No authentication scheme is added for it.
app.UseMiddleware<BlueTrack.Api.ApiAccess.ApiTokenAuthenticationMiddleware>();

// D-444: an in-process scheduled-report request runs as its subscriber. Only server code can mark one.
app.UseMiddleware<BlueTrack.Api.ScheduledReports.ScheduledRunMiddleware>();

app.UseAuthorization();

// D-429: a scoped user's request sees only their Safes (row-level security). After authorization, so a request
// that is refused never works the scope out.
app.UseMiddleware<SafeScopeMiddleware>();

app.MapControllers();

app.Run();
