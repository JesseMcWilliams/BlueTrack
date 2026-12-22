using BlueTrack.Api.Audit;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.Owners;

/// <summary>
/// D-436: asks the background service for a pass. A save or import that sets owner text calls
/// <see cref="RequestMatch"/>, so the request never waits on the directory; AD Account Discovery's scheduled run
/// calls <see cref="RequestRefresh"/> when it finishes (the user, 2026-12-22: after each discovery run).
/// </summary>
public sealed class OwnerMatchSignal
{
    private int matchRequested;
    private int refreshRequested;

    public void RequestMatch() => Interlocked.Exchange(ref matchRequested, 1);
    public void RequestRefresh() => Interlocked.Exchange(ref refreshRequested, 1);
    public bool TakeMatch() => Interlocked.Exchange(ref matchRequested, 0) == 1;
    public bool TakeRefresh() => Interlocked.Exchange(ref refreshRequested, 0) == 1;
}

/// <summary>
/// D-436: runs the owner passes of <see cref="OwnerDirectoryService"/> off the request path: checks the signal every
/// <see cref="WakeInterval"/>; a refresh re-reads the linked people and then matches, a match request only matches.
/// A pass that changed something is audit-logged once, as the system user.
/// </summary>
public sealed class OwnerDirectoryBackgroundService(
    IServiceScopeFactory scopeFactory,
    OwnerMatchSignal signal,
    TimeProvider timeProvider,
    ILogger<OwnerDirectoryBackgroundService> logger) : BackgroundService
{
    public static readonly TimeSpan WakeInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(WakeInterval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return; // Shutdown.
            }

            var refresh = signal.TakeRefresh();
            var match = signal.TakeMatch() || refresh;
            if (!match) continue;
            try
            {
                await RunPassAsync(refresh, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Directory owner pass failed -- it runs again on the next import, edit or discovery run.");
            }
        }
    }

    /// <summary>One pass (also called by the tests): refresh when asked, then match; audit-logs what changed.</summary>
    public async Task<OwnerMatchSummary> RunPassAsync(bool refresh, CancellationToken cancellationToken = default)
    {
        DataScope.Clear();   // D-429: a background pass sees every account
        using var scope = scopeFactory.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<OwnerDirectoryService>();
        var refreshed = refresh ? await service.RefreshAsync(cancellationToken) : new OwnerMatchSummary(0, 0, 0, 0, null);
        var matched = await service.MatchAsync(cancellationToken);
        var summary = new OwnerMatchSummary(matched.AccountsLinked, matched.ApplicationContactsLinked, refreshed.PeopleRefreshed,
            refreshed.PeopleNowNotCurrent, matched.Skipped);
        if (summary.ChangedAnything && await scope.ServiceProvider.GetRequiredService<DataFeedRepository>().GetSystemUserKeyAsync() is { } systemUser)
        {
            await scope.ServiceProvider.GetRequiredService<AuditLogger>().LogAsync("DirectoryOwnersMatched", systemUser, "directory_person", entityKey: null,
                detail: $"{summary.AccountsLinked} account(s) and {summary.ApplicationContactsLinked} Application contact(s) linked to directory people; "
                      + $"{summary.PeopleNowNotCurrent} owner(s) now disabled or not found in the directory.");
        }
        logger.LogInformation("Directory owner pass: {Accounts} accounts and {Contacts} Application contacts linked, {Refreshed} people re-read, {Left} no longer current.",
            summary.AccountsLinked, summary.ApplicationContactsLinked, summary.PeopleRefreshed, summary.PeopleNowNotCurrent);
        return summary;
    }
}
