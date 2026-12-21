using System.Globalization;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.RiskExceptions;

/// <summary>
/// D-427: with "At expiry" set to Reject (Global Application Configuration), an Active Risk Exception still past its
/// review date after the grace period is set to Rejected with reason Expiration, and every account linked to it
/// (Risk Accepted / Excluded with it) is moved to the chosen status, its link removed. Attributed to the
/// 'BlueTrack Risk Exceptions (system)' user: an ExceptionRejected audit event for the exception and a FieldEdit
/// for each account. The edit lock and the field permissions of the edit page don't apply: this is the policy the
/// administrator set, not a person's edit. Runs two minutes after the site starts and then every hour; the emails
/// go out at the daily digest time (RiskExceptionRemindersCheck). With NotifyOnly (the default) it does nothing.
/// </summary>
public sealed class RiskExceptionExpiryService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<RiskExceptionExpiryService> logger) : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, timeProvider, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Rejecting Risk Exceptions at expiry failed -- will try again later.");
                }
                await Task.Delay(Interval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    /// <summary>One pass; returns how many exceptions it rejected. Public for tests.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<RiskExceptionExpiryRepository>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLogger>();

        var settings = await repository.GetSettingsAsync();
        if (!string.Equals(settings.Action, "Reject", StringComparison.Ordinal)) return 0;
        if (settings.AccountStatusKey is not { } statusKey || settings.AccountStatusName is null)
        {
            logger.LogWarning("Risk Exceptions are set to be rejected at expiry, but no account status is set for their accounts; nothing was rejected.");
            return 0;
        }
        var systemUser = await repository.GetSystemUserKeyAsync();
        if (systemUser is null)
        {
            logger.LogWarning("The 'BlueTrack Risk Exceptions (system)' user is missing (94_BlueTrack_ExceptionExpiry.sql); nothing was rejected at expiry.");
            return 0;
        }

        var rejected = 0;
        foreach (var exception in await repository.GetDueForRejectionAsync(settings.GraceDays))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var comment = Comment(exception.ReviewDate, settings.GraceDays, settings.AccountStatusName);
            var moved = await repository.RejectAtExpiryAsync(exception.ExceptionKey, systemUser.Value, comment, statusKey);
            if (moved is null) continue;   // Extended or revoked meanwhile.

            await audit.LogAsync("ExceptionRejected", systemUser.Value, "risk_exception", exception.ExceptionKey.ToString(CultureInfo.InvariantCulture),
                detail: $"Rejected at expiry; {moved.Count} linked {(moved.Count == 1 ? "account" : "accounts")} set to {settings.AccountStatusName}",
                reason: comment,
                fieldChanges: [new FieldChange("StatusName", "Active", "Rejected"), new FieldChange("RejectedReason", null, RiskExceptionExpiryRepository.ExpirationReason)]);
            foreach (var account in moved)
            {
                var changes = new List<FieldChange> { new("ExceptionKey", exception.ExceptionKey.ToString(CultureInfo.InvariantCulture), null) };
                if (account.OldStatusKey != statusKey)
                {
                    changes.Insert(0, new FieldChange("CurrentStatusKey", account.OldStatusKey.ToString(CultureInfo.InvariantCulture), statusKey.ToString(CultureInfo.InvariantCulture)));
                }
                await audit.LogAsync("FieldEdit", systemUser.Value, "fact_account_progress", account.AccountKey.ToString(CultureInfo.InvariantCulture),
                    detail: $"Risk Exception {exception.ExceptionID} rejected at expiry", fieldChanges: changes);
            }
            logger.LogInformation("Risk Exception {ExceptionId} rejected at expiry; {Count} linked accounts set to {Status}.",
                exception.ExceptionID, moved.Count, settings.AccountStatusName);
            rejected++;
        }
        return rejected;
    }

    /// <summary>The comment stored on the exception (and in the audit event's reason).</summary>
    public static string Comment(DateTime reviewDate, int graceDays, string accountStatusName) =>
        string.Create(CultureInfo.InvariantCulture,
            $"Not extended or revoked within {graceDays} {(graceDays == 1 ? "day" : "days")} after its review date ({reviewDate:yyyy-MM-dd}). Accounts linked to it were set to {accountStatusName}.");
}
