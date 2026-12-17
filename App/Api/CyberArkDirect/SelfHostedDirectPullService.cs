using BlueTrack.Api.Data;
using BlueTrack.Api.Secrets;
using BlueTrack.Api.Formatting;

namespace BlueTrack.Api.CyberArkDirect;

/// <summary>How a pull ended. Skipped: Self-Hosted is off, so nothing was done. PullKey: the log row, on a success (D-302).</summary>
public sealed record PullOutcome(string Status, string? Message, PullCounts? Counts, long? PullKey = null)
{
    public static PullOutcome Skipped(string reason) => new("Skipped", reason, null);
}

/// <summary>
/// D-248: one Self-Hosted Direct pull. Logs on to PVWA with the configured credential (fetched at that moment, so
/// a CP or CCP credential is read from the Vault), reads everything, compares the Safe and account counts with the
/// last good pull (<see cref="PullChangeGuard"/>), and only then replaces the stg_sh_* tables, in one transaction.
/// The nightly Import step (usp_Import_Configured) checks the pull's outcome and fails the night when it isn't a
/// recent success; the Load then reads the staging tables. D-278: the only Self-Hosted source.
/// One pull runs at a time. D-273: a pull still running after DirectPullTimeLimitMinutes is stopped and logged as failed.
/// D-275: so is one an admin cancels (<paramref name="cancelRequested"/> on RunAsync).
/// D-280: the classic account details read are saved to their cache however the pull ends, so a first pull too long
/// for the time limit gets further each night.
/// </summary>
public sealed class SelfHostedDirectPullService(
    CyberArkSourceConfigRepository configRepository,
    SelfHostedDirectRepository repository,
    CredentialRepository credentialRepository,
    SecretsStoreRepository secretsStoreRepository,
    SafeGroupAdExpansionService adExpansion,
    PendingAccounts.PendingAccountRepository pendingAccounts,
    DataFeedRepository dataFeeds,
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<SelfHostedDirectPullService> logger)
{
    public const string HttpClientName = "PvwaDirect";

    private static readonly SemaphoreSlim OnePullAtATime = new(1, 1);

    /// <summary>Whether the saved settings call for pulls: Self-Hosted is on (D-278: Direct is its only source).</summary>
    public static bool IsOn(Models.CyberArkSourceSettings s) => s.ImportSelfHosted;

    /// <summary>
    /// Runs one pull and returns how it ended; a failure is recorded in the pull log and returned, not thrown.
    /// <paramref name="ct"/> is the application stopping (rethrown); <paramref name="cancelRequested"/> an admin's Cancel (D-275).
    /// </summary>
    public async Task<PullOutcome> RunAsync(string triggeredBy, bool acceptChange, CancellationToken ct, CancellationToken cancelRequested = default)
    {
        var config = await configRepository.GetAsync();
        var s = config.Settings;
        if (!config.IsConfigured || !IsOn(s))
            return PullOutcome.Skipped("Self-Hosted is off.");

        if (!await OnePullAtATime.WaitAsync(0, ct)) return new PullOutcome("Failed", "A pull is already running.", null);
        try
        {
            var pullKey = await repository.StartPullAsync(triggeredBy, acceptChange);
            var progress = new PullProgress(timeProvider);   // D-337
            var options = new PvwaPullOptions
            {
                CachedDetails = await repository.GetAccountDetailCacheAsync(),
                // D-299: also re-read details read more than DetailRefreshDays ago, at most DetailRefreshMaxAccounts a pull.
                RefreshReadBefore = s.DetailRefreshEnabled ? timeProvider.GetUtcNow().UtcDateTime.AddDays(-s.DetailRefreshDays) : null,
                RefreshMaxAccounts = s.DetailRefreshEnabled ? s.DetailRefreshMaxAccounts : 0,
                Progress = progress,
                ReadPendingAccounts = s.ReadPendingAccounts   // D-391
            };
            using var timeLimit = new CancellationTokenSource(TimeSpan.FromMinutes(s.DirectPullTimeLimitMinutes), timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeLimit.Token, cancelRequested);
            using var stopSaving = new CancellationTokenSource();
            var saving = SaveProgressEveryFewSecondsAsync(pullKey, progress, stopSaving.Token);
            try
            {
                return await PullAsync(pullKey, s, acceptChange, options, linked.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await repository.CompleteAsync(pullKey, "Failed", null, "The pull was cancelled (the application is stopping)." + progress.StoppedNote(), null);
                throw;
            }
            catch (OperationCanceledException) when (cancelRequested.IsCancellationRequested)
            {
                // D-275. Staging is replaced in one transaction, as for the time limit below.
                var message = "The pull was cancelled on Data Sources. The staged data wasn't changed." + progress.StoppedNote() + KeptNote(options);
                logger.LogInformation("Self-Hosted Direct pull cancelled.");
                await repository.CompleteAsync(pullKey, "Failed", null, message, null);
                return new PullOutcome("Failed", message, null);
            }
            catch (OperationCanceledException) when (timeLimit.IsCancellationRequested)
            {
                // Staging is replaced in one transaction, so a stopped pull leaves what the Load reads as it was.
                var message = $"The pull was stopped after the {ServerTextCulture.Count(s.DirectPullTimeLimitMinutes)}-minute time limit (Edit CyberArk sources). The staged data wasn't changed." + progress.StoppedNote() + KeptNote(options);
                logger.LogWarning("Self-Hosted Direct pull stopped: {Message}", message);
                await repository.CompleteAsync(pullKey, "Failed", null, message, null);
                return new PullOutcome("Failed", message, null);
            }
            catch (Exception ex) when (ex is PvwaException or SecretRetrievalException or InvalidOperationException)
            {
                // These messages are written to be shown to an admin and never carry the credential.
                logger.LogWarning(ex, "Self-Hosted Direct pull failed: {Message}", ex.Message);
                await repository.CompleteAsync(pullKey, "Failed", null, ex.Message, null);
                return new PullOutcome("Failed", ex.Message, null);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Self-Hosted Direct pull failed unexpectedly.");
                var message = $"Unexpected error: {ex.GetType().Name}. See the application log.";
                await repository.CompleteAsync(pullKey, "Failed", null, message, null);
                return new PullOutcome("Failed", message, null);
            }
            finally
            {
                await stopSaving.CancelAsync();
                await saving;
                await SaveProgressAsync(pullKey, progress, -1);   // the last word, whatever the timer last saw
                await SaveAccountDetailsAsync(options);
            }
        }
        finally
        {
            OnePullAtATime.Release();
        }
    }

    /// <summary>D-337: how often a running pull's steps are saved, so the page and, after a restart, the pull's row show where it is.</summary>
    internal static readonly TimeSpan ProgressSaveInterval = TimeSpan.FromSeconds(5);

    private async Task SaveProgressEveryFewSecondsAsync(long pullKey, PullProgress progress, CancellationToken stop)
    {
        long saved = -1;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(ProgressSaveInterval, timeProvider, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            saved = await SaveProgressAsync(pullKey, progress, saved);
        }
    }

    /// <summary>D-337: never fails the pull; returns the version saved (unchanged when nothing new, or when the save failed).</summary>
    private async Task<long> SaveProgressAsync(long pullKey, PullProgress progress, long saved)
    {
        var (version, steps) = progress.Snapshot();
        if (version == saved) return saved;
        try
        {
            await repository.SavePullStepsAsync(pullKey, steps);
            return version;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Self-Hosted Direct: the pull's progress couldn't be saved; trying again.");
            return saved;
        }
    }

    private static string KeptNote(PvwaPullOptions options) => options.FreshDetails.IsEmpty ? ""
        : $" The {ServerTextCulture.Count(options.FreshDetails.Count)} account detail(s) read before it stopped were kept, so the next pull reads only the rest.";

    /// <summary>D-280: never fails the pull; a detail not saved is read again next time.</summary>
    private async Task SaveAccountDetailsAsync(PvwaPullOptions options)
    {
        if (options.FreshDetails.IsEmpty) return;
        try
        {
            await repository.UpsertAccountDetailCacheAsync([.. options.FreshDetails]);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Self-Hosted Direct: the account details read couldn't be saved; they are read again next pull.");
        }
    }

    /// <summary>
    /// D-320: logs on to the first PVWA address that can be reached: the PVWA address, then the other addresses in
    /// order. It moves on only when one can't be reached (PvwaException.Unreachable), never when one refuses the
    /// credential, which every PVWA of the Vault would also refuse (and trying again could lock the account).
    /// Everything after the logon uses the same PVWA. Returns which one, and why any before it were passed over.
    /// </summary>
    private async Task<(PvwaClient Client, string Token, string Host, IReadOnlyList<string> Skipped)> LogonAsync(
        Models.CyberArkSourceSettings s, string userName, string password, CancellationToken ct)
    {
        var addresses = new[] { s.PvwaBaseUrl! }.Concat(DataFeeds.CyberArkSourceValidation.FallbackUrls(s.PvwaFallbackUrls))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var skipped = new List<string>();
        for (var i = 0; ; i++)
        {
            var root = PvwaClient.ApiRootFor(addresses[i]);
            var client = new PvwaClient(httpClientFactory.CreateClient(HttpClientName), root);
            try
            {
                return (client, await client.LogonAsync(s.PvwaLogonMethod, userName, password, ct), root.Host, skipped);
            }
            catch (PvwaException ex) when (ex.Unreachable && i < addresses.Count - 1)
            {
                skipped.Add($"{root.Host}: {ex.Message}");
            }
        }
    }

    /// <summary>Logs on, reads everything and logs off. Refuses a read with no Safes, which would empty staging.</summary>
    private async Task<(PvwaSnapshot Snapshot, string Host)> ReadPvwaAsync(Models.CyberArkSourceSettings s, PvwaPullOptions options, CancellationToken ct)
    {
        options.Progress?.Begin(PullProgress.Steps.Credential);   // D-337: a CP or CCP fetch can wait too
        var (userName, password) = await credentialRepository.ResolveForUseAsync(s.PvwaCredentialKey
            ?? throw new InvalidOperationException("Self-Hosted Direct has no credential set."));
        if (string.IsNullOrEmpty(userName)) throw new InvalidOperationException("The credential has no user name; PVWA needs one to log on.");

        options.Progress?.Begin(PullProgress.Steps.Logon);
        var (client, token, host, skipped) = await LogonAsync(s, userName, password, ct);
        PvwaSnapshot snapshot;
        try
        {
            snapshot = await client.PullAsync(token, ct, options, s.IncludeBuiltInSafes);
        }
        catch (OperationCanceledException)
        {
            // A stopped pull's message names the step it was in (D-337), so this logoff isn't recorded as a step.
            await client.LogoffAsync(token, CancellationToken.None);
            throw;
        }
        catch
        {
            options.Progress?.Begin(PullProgress.Steps.Logoff);
            await client.LogoffAsync(token, CancellationToken.None);
            throw;
        }
        options.Progress?.Begin(PullProgress.Steps.Logoff);
        await client.LogoffAsync(token, CancellationToken.None);

        if (snapshot.Safes.Count == 0)
            throw new PvwaException("PVWA returned no Safes. The credential may not be a member of any, so nothing was changed.");
        if (skipped.Count > 0) snapshot.Warnings.Insert(0, $"Read from {host}; couldn't reach {string.Join("; ", skipped)}.");
        return (snapshot, host);
    }

    private async Task<PullOutcome> PullAsync(long pullKey, Models.CyberArkSourceSettings s, bool acceptChange, PvwaPullOptions options, CancellationToken ct)
    {
        var (snapshot, host) = await ReadPvwaAsync(s, options, ct);
        var counts = PullCounts.Of(snapshot);
        options.Progress?.Begin(PullProgress.Steps.ChangeCheck);
        var baseline = await BaselineAsync();
        var rejection = PullChangeGuard.Evaluate(baseline, counts, s.DirectMaxChangePercent);
        IReadOnlyList<string> whichSafes = [];
        if (rejection is not null)
        {
            whichSafes = SafeDifference.Describe(await repository.GetStagedSafesAsync(), snapshot.Safes.Select(x => (x.SafeNumber, x.SafeName)));
        }
        if (rejection is not null && !acceptChange)
        {
            options.Progress?.Complete();
            var rejected = string.Join(" | ", new[] { rejection }.Concat(whichSafes));
            await repository.CompleteAsync(pullKey, "Rejected", counts, rejected, null, baseline);
            return new PullOutcome("Rejected", rejected, counts);
        }

        options.Progress?.Begin(PullProgress.Steps.AdGroups);
        await ReadAdGroupsAsync(snapshot, options.Progress, ct);

        options.Progress?.Begin(PullProgress.Steps.Staging);
        var batchId = Guid.NewGuid();
        // D-376: one table at a time, each written and let go before the next is filled.
        var mappingWarnings = new List<string>();
        await repository.StageAsync(new SelfHostedStagingMapper().MapOneAtATime(snapshot, batchId, $"PVWA REST ({host})", mappingWarnings), ct);
        await repository.PruneAccountDetailCacheAsync();
        options.Progress?.Complete();

        var notes = new List<string>();
        if (rejection is not null)
        {
            notes.Add($"An admin accepted this change: {rejection}");
            notes.AddRange(whichSafes);
        }
        notes.AddRange(snapshot.Warnings);
        notes.AddRange(mappingWarnings);
        if (await SavePendingAccountsAsync(s, snapshot) is { } pendingNote) notes.Add(pendingNote);
        var message = notes.Count == 0 ? null : string.Join(" | ", notes);
        await repository.CompleteAsync(pullKey, "Succeeded", counts, message, batchId, baseline);
        return new PullOutcome("Succeeded", message, counts, pullKey);
    }

    /// <summary>
    /// D-391: after a good pull, saves the Pending Accounts list read (when it was read: a refusal is already a warning),
    /// or empties it when the option is off; then links the tracked pending accounts CyberArk now has (usp_Link_FeedAccounts,
    /// as the system user). Never fails the pull: a problem is returned as a note and the list BlueTrack has is kept.
    /// </summary>
    private async Task<string?> SavePendingAccountsAsync(Models.CyberArkSourceSettings s, PvwaSnapshot snapshot)
    {
        try
        {
            if (!s.ReadPendingAccounts)
            {
                await pendingAccounts.ClearAsync();
                return null;
            }
            if (snapshot.PendingAccounts is not { } pending) return null;
            await pendingAccounts.ReplaceAsync(pending, timeProvider.GetUtcNow().UtcDateTime);
            if (await dataFeeds.GetSystemUserKeyAsync() is { } systemUser) await pendingAccounts.LinkOnboardedAsync(systemUser);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Self-Hosted Direct: the pending accounts read couldn't be saved.");
            return $"The pending accounts read couldn't be saved ({ex.Message}); the list from the last read is kept.";
        }
    }

    /// <summary>D-391: Test's check that the credential may read the Pending Accounts list, when the option is on.</summary>
    private static async Task CheckPendingAccountsAsync(PvwaClient client, string token, Models.CyberArkSourceSettings s,
        List<Models.CyberArkSourceTestCheck> checks, CancellationToken ct)
    {
        if (!s.ReadPendingAccounts) return;
        try
        {
            var count = await client.CountPendingAccountsAsync(token, ct);
            checks.Add(new Models.CyberArkSourceTestCheck { Item = "Pending accounts", Ok = true, Message = $"Can read the Pending Accounts list: {ServerTextCulture.Count(count)} account(s)." });
        }
        catch (PvwaException ex)
        {
            checks.Add(new Models.CyberArkSourceTestCheck
            {
                Item = "Pending accounts", Ok = false,
                Message = ex.StatusCode is 401 or 403 ? $"{ex.Message} For this list {PvwaClient.PendingAccountsRightsNote}." : ex.Message
            });
        }
    }

    /// <summary>D-281: the Safe-member groups' AD users. Never fails the pull: a problem is a warning, and the Load keeps what it had.</summary>
    private async Task ReadAdGroupsAsync(PvwaSnapshot snapshot, PullProgress? progress, CancellationToken ct)
    {
        try
        {
            snapshot.AdGroups = await adExpansion.ExpandAsync(snapshot, ct, progress);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Self-Hosted Direct: the Safe groups' AD members weren't read.");
            snapshot.Warnings.Add($"The AD members of the Safe groups weren't read ({ex.Message}); the ones read before are kept.");
            return;
        }
        var failed = snapshot.AdGroups?.Reads.Where(r => r.Status == "Failed").ToList() ?? [];
        if (failed.Count > 0)
        {
            snapshot.Warnings.Add($"{ServerTextCulture.Count(failed.Count)} group(s): AD members not read, the ones read before are kept. "
                + string.Join("; ", failed.Take(5).Select(r => $"{r.Group.Name} ({r.Message})")) + (failed.Count > 5 ? "; ..." : ""));
        }
    }

    /// <summary>
    /// What a pull's counts are compared with: the last pull that Succeeded, or nothing for the first pull. (D-278: the
    /// EVD and shadow baselines of D-271 and D-277 went with the EVD.)
    /// </summary>
    private async Task<PullCounts?> BaselineAsync()
    {
        var last = await repository.GetLastSucceededAsync();
        return last is null ? null
            : new PullCounts(last.SafeCount ?? 0, last.AccountCount ?? 0, last.UserCount ?? 0, last.GroupCount ?? 0, last.MemberCount ?? 0, last.PlatformCount ?? 0);
    }

    /// <summary>
    /// Test, on unsaved values: logs on and checks what the credential can see, writing nothing. Returns lines for
    /// the page: each check's name, whether it passed, and a message. D-313: quick by default (the first Safe and
    /// account, and PVWA's totals); <paramref name="fullRead"/> reads everything a pull reads, as Test always did.
    /// </summary>
    public async Task<IReadOnlyList<Models.CyberArkSourceTestCheck>> TestAsync(Models.CyberArkSourceSettings s, CancellationToken ct, bool fullRead = false)
    {
        var checks = new List<Models.CyberArkSourceTestCheck>();
        if (!await configRepository.CredentialExistsAsync(s.PvwaCredentialKey!.Value))
        {
            checks.Add(new Models.CyberArkSourceTestCheck { Item = "Credential", Ok = false, Message = "The credential no longer exists." });
            return checks;
        }

        var backendType = (await credentialRepository.GetAllAsync()).FirstOrDefault(c => c.CredentialKey == s.PvwaCredentialKey.Value)?.BackendType;
        if (backendType is not null)
        {
            var (ready, note) = await CredentialBackendCheck.CheckAsync(secretsStoreRepository, backendType);
            if (ready is not null)
            {
                checks.Add(new Models.CyberArkSourceTestCheck { Item = $"{backendType} backend", Ok = ready.Value, Message = ready.Value ? "Set up." : note! });
                if (ready == false) return checks;   // the credential can't be fetched until it is; the logon below would only repeat that
            }
        }

        try
        {
            var (userName, password) = await credentialRepository.ResolveForUseAsync(s.PvwaCredentialKey.Value);
            checks.Add(new Models.CyberArkSourceTestCheck { Item = "Credential", Ok = !string.IsNullOrEmpty(userName), Message = string.IsNullOrEmpty(userName) ? "The credential has no user name." : $"Fetched; user '{userName}'." });
            if (string.IsNullOrEmpty(userName)) return checks;

            var (client, token, host, skipped) = await LogonAsync(s, userName, password, ct);
            checks.Add(new Models.CyberArkSourceTestCheck
            {
                Item = "PVWA logon", Ok = true,
                Message = $"Logged on to {host} with {s.PvwaLogonMethod} authentication."
                    + (skipped.Count == 0 ? "" : $" Couldn't reach {string.Join("; ", skipped)}.")   // D-320
            });
            try
            {
                if (!fullRead)
                {
                    await QuickReadAsync(client, token, s, checks, ct);
                    await CheckPendingAccountsAsync(client, token, s, checks, ct);
                    return checks;
                }
                await CheckPendingAccountsAsync(client, token, s, checks, ct);
                var snapshot = await client.PullAsync(token, ct, includeBuiltInSafes: s.IncludeBuiltInSafes);
                var counts = PullCounts.Of(snapshot);
                checks.Add(new Models.CyberArkSourceTestCheck
                {
                    Item = "Read",
                    Ok = counts.SafeCount > 0,
                    Message = $"{ServerTextCulture.Count(counts.SafeCount)} Safes, {ServerTextCulture.Count(counts.AccountCount)} accounts, {ServerTextCulture.Count(counts.MemberCount)} Safe members, {ServerTextCulture.Count(counts.UserCount)} users, {ServerTextCulture.Count(counts.GroupCount)} groups, {ServerTextCulture.Count(counts.PlatformCount)} platforms."
                        + (snapshot.Warnings.Count == 0 ? "" : $" {ServerTextCulture.Count(snapshot.Warnings.Count)} warning(s): {string.Join(" ", snapshot.Warnings.Take(3))}")
                });
                var baseline = await BaselineAsync();
                if (baseline is not null)
                {
                    var rejection = PullChangeGuard.Evaluate(baseline with { UserCount = 0, GroupCount = 0, MemberCount = 0, PlatformCount = 0 },
                        counts with { UserCount = 0, GroupCount = 0, MemberCount = 0, PlatformCount = 0 }, s.DirectMaxChangePercent);
                    checks.Add(new Models.CyberArkSourceTestCheck
                    {
                        Item = "Change since the last pull",
                        Ok = rejection is null,
                        Message = rejection is null ? $"Within the allowed {s.DirectMaxChangePercent}%." : "A pull now would be rejected: " + rejection
                    });
                }
            }
            finally
            {
                await client.LogoffAsync(token, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is PvwaException or SecretRetrievalException)
        {
            checks.Add(new Models.CyberArkSourceTestCheck { Item = "PVWA", Ok = false, Message = ex.Message });
        }
        return checks;
    }

    /// <summary>D-313: the quick Test's read: the first Safe and account, PVWA's totals, and the change check on those totals.</summary>
    private async Task QuickReadAsync(PvwaClient client, string token, Models.CyberArkSourceSettings s, List<Models.CyberArkSourceTestCheck> checks, CancellationToken ct)
    {
        var probe = await client.ProbeAsync(token, ct, s.IncludeBuiltInSafes);
        var totals = probe.SafeCount is { } safeCount && probe.AccountCount is { } accountCount
            ? $" PVWA reports {ServerTextCulture.Count(safeCount)} Safes and {ServerTextCulture.Count(accountCount)} accounts."
            : " PVWA didn't report its totals.";
        checks.Add(new Models.CyberArkSourceTestCheck
        {
            Item = "Read",
            Ok = probe.SafesReturned > 0,
            Message = (probe.SafesReturned > 0 ? "Can list Safes" : "The credential sees no Safes")
                + (probe.AccountsReturned > 0 ? " and accounts." : "; it sees no accounts.") + totals
        });
        var baseline = await BaselineAsync();
        if (baseline is not null && probe.SafeCount is not null && probe.AccountCount is not null)
        {
            var rejection = PullChangeGuard.Evaluate(baseline with { UserCount = 0, GroupCount = 0, MemberCount = 0, PlatformCount = 0 },
                new PullCounts(probe.SafeCount.Value, probe.AccountCount.Value, 0, 0, 0, 0), s.DirectMaxChangePercent);
            checks.Add(new Models.CyberArkSourceTestCheck
            {
                Item = "Change since the last pull",
                Ok = rejection is null,
                Message = rejection is null ? $"Within the allowed {s.DirectMaxChangePercent}%, by PVWA's totals." : "By PVWA's totals, a pull now would be rejected: " + rejection
            });
        }
    }
}
