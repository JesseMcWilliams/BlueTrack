using System.Text.Json;
using BlueTrack.Api.Data;
using BlueTrack.Api.Imports;
using BlueTrack.Api.Models;
using BlueTrack.Api.RiskScoring;
using BlueTrack.Api.Formatting;

namespace BlueTrack.Api.DataFeeds;

/// <summary>
/// D-181: runs data feeds -- for each feed, finds its newest matching file,
/// reads it as CSV and hands the rows to the same import service the Bulk
/// Actions upload uses (phase 1, App/Api/Imports/), then records the run in
/// web.data_feed_run. Feeds run one at a time, in DisplayOrder, and one
/// feed's failure doesn't stop the next.
///
/// Singleton, so the "one run at a time" gate is shared by the nightly
/// schedule and every Run now click: a Run now while a run is going is
/// refused (409 at the API), while the nightly run waits its turn. Each run
/// gets its own DI scope, as the background services here do.
/// </summary>
public sealed class DataFeedRunner(
    IServiceScopeFactory scopeFactory,
    ILogger<DataFeedRunner> logger,
    TimeProvider timeProvider)
{
    public const string TriggerSchedule = "Schedule";
    public const string TriggerRunNow = "RunNow";

    private static readonly JsonSerializerOptions ResultJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile string? runningFeed;

    public bool IsRunning => gate.CurrentCount == 0;
    public string? RunningFeed => runningFeed;

    /// <summary>
    /// Run now: starts the given feeds (all enabled feeds when null) in the
    /// background and returns at once. False if a run is already going.
    /// </summary>
    public bool TryStartRunNow(IReadOnlyCollection<int>? dataFeedKeys, int userKey)
    {
        if (!gate.Wait(0)) return false;
        _ = Task.Run(async () =>
        {
            DataScope.Clear();   // D-429: a job started from a request is never scoped to that user's Safes
            try
            {
                await RunFeedsAsync(dataFeedKeys, TriggerRunNow, userKey, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Data feed Run now failed unexpectedly.");
            }
            finally
            {
                runningFeed = null;
                gate.Release();
            }
        });
        return true;
    }

    /// <summary>
    /// A scheduled run: the given feeds (D-435: those that fell due), or every
    /// enabled feed when null, attributed to the system user. A feed disabled
    /// since it fell due is skipped. Waits for a run in progress to finish, so
    /// a feed that falls due meanwhile is queued, not missed.
    /// </summary>
    public async Task RunScheduledAsync(IReadOnlyCollection<int>? dataFeedKeys, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await RunFeedsAsync(dataFeedKeys, TriggerSchedule, userKey: null, cancellationToken);
        }
        finally
        {
            runningFeed = null;
            gate.Release();
        }
    }

    private async Task RunFeedsAsync(IReadOnlyCollection<int>? dataFeedKeys, string triggerType, int? userKey, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<DataFeedRepository>();

        // Scheduled runs: the system user. Run now: the user who clicked.
        var attributedUserKey = userKey ?? await repository.GetSystemUserKeyAsync();

        // Run now may run a disabled feed by name; the schedule never does.
        var feeds = dataFeedKeys is null
            ? await repository.GetEnabledAsync()
            : (triggerType == TriggerSchedule ? await repository.GetEnabledAsync() : await repository.GetAllAsync())
                .Where(f => dataFeedKeys.Contains(f.DataFeedKey)).ToList();

        foreach (var feed in feeds)
        {
            if (cancellationToken.IsCancellationRequested) break;
            runningFeed = feed.DisplayName;

            // A fresh scope per feed, so one feed's state (e.g. a broken
            // connection) can't leak into the next.
            using var feedScope = scopeFactory.CreateScope();
            var run = await RunOneAsync(feedScope.ServiceProvider, feed, triggerType, attributedUserKey);
            try
            {
                await repository.InsertRunAsync(run);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not record the run of data feed {Feed}.", feed.DisplayName);
            }
        }
        // D-436: owners a feed brought in as text (account inventory, Applications) are matched in the background.
        if (feeds.Count > 0) scope.ServiceProvider.GetRequiredService<Owners.OwnerMatchSignal>().RequestMatch();
    }

    private async Task<NewDataFeedRun> RunOneAsync(IServiceProvider services, DataFeedSummary feed, string triggerType, int? userKey)
    {
        var startedAt = timeProvider.GetUtcNow().UtcDateTime;
        NewDataFeedRun Failed(string message, string? fileName = null) => new()
        {
            DataFeedKey = feed.DataFeedKey, TriggerType = triggerType, TriggeredBy = userKey,
            StartedAt = startedAt, FinishedAt = timeProvider.GetUtcNow().UtcDateTime,
            Outcome = "Failed", FileName = fileName, ErrorMessage = Truncate(message, 2000)
        };

        FileInfo file;
        IReadOnlyList<FileInfo> matches;
        try
        {
            // D-197: checked again at run time -- the allowed folders may have changed since the feed was saved.
            if (services.GetRequiredService<Security.AllowedFileRoots>().Check(feed.FolderPath) is { } folderError)
                return Failed(folderError);
            if (!Directory.Exists(feed.FolderPath))
                return Failed($"Folder not found, or the app pool can't read it: {feed.FolderPath}");
            matches = FeedFileResolver.FindMatches(feed.FolderPath, feed.FileNamePattern, timeProvider.GetLocalNow().DateTime);
            if (feed.FeedType == Controllers.DataFeedsController.DnaReportFeedType) matches = FeedFileResolver.WithoutExcelLockFiles(matches);
            if (matches.Count == 0)
                return Failed($"No file matching '{FeedFileResolver.ExpandPattern(feed.FileNamePattern, timeProvider.GetLocalNow().DateTime)}' in {feed.FolderPath}");
            file = matches[0];
        }
        catch (Exception ex)
        {
            return Failed($"Could not search the folder: {ex.Message}");
        }

        if (feed.FeedType == Controllers.DataFeedsController.DnaReportFeedType) return await RunDnaAsync(services, feed, matches, triggerType, userKey, startedAt, Failed);

        try
        {
            IReadOnlyList<IReadOnlyDictionary<string, string>> rows;
            // FileShare.ReadWrite: the file is left in place, and whatever
            // drops it there may still have it open.
            await using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                rows = await CsvFileReader.ReadRowsAsync(stream);
            }

            var (totalRows, errorRows, summary, result) = await ImportAsync(services, feed, rows, file.Name, userKey);
            return new NewDataFeedRun
            {
                DataFeedKey = feed.DataFeedKey, TriggerType = triggerType, TriggeredBy = userKey,
                StartedAt = startedAt, FinishedAt = timeProvider.GetUtcNow().UtcDateTime,
                Outcome = errorRows == 0 ? "Succeeded" : "CompletedWithErrors",
                FileName = Truncate(file.FullName, 500), TotalRows = totalRows, ErrorRows = errorRows,
                Summary = Truncate(summary, 500), ResultJson = JsonSerializer.Serialize(result, ResultJsonOptions)
            };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Data feed {Feed} failed on {File}.", feed.DisplayName, file.FullName);
            return Failed(ex.Message, Truncate(file.FullName, 500));
        }
    }

    /// <summary>
    /// D-341: a DNA feed imports workbooks as the upload does (DnaImportService). D-446: every matching workbook it hasn't
    /// loaded yet, merged by system, or with DnaReplaceAll the newest one in place of everything. A workbook it can't read
    /// doesn't stop the others, isn't marked loaded (so the next run tries it again), and fails the run when none was loaded.
    /// With no new workbook the DNA accounts are still linked to BlueTrack's accounts again, and the tracking rules applied.
    /// </summary>
    private async Task<NewDataFeedRun> RunDnaAsync(IServiceProvider services, DataFeedSummary feed, IReadOnlyList<FileInfo> matches, string triggerType, int? userKey,
        DateTime startedAt, Func<string, string?, NewDataFeedRun> failed)
    {
        if (userKey is null)
            return failed("No user to attribute the import to: the 'BlueTrack Data Feeds (system)' user is missing (it's seeded by Database/05_BlueTrack_Baseline_WebSeed.sql).", null);
        try
        {
            var repository = services.GetRequiredService<DataFeedRepository>();
            var importService = services.GetRequiredService<Dna.DnaImportService>();
            var files = feed.DnaReplaceAll
                ? [matches[0]]
                : (await repository.NotLoadedYetAsync(feed.DataFeedKey, matches)).OrderBy(f => f.LastWriteTimeUtc).ToList();
            var mode = feed.DnaReplaceAll ? Dna.DnaImportMode.Replace : Dna.DnaImportMode.Merge;

            var loaded = new List<(FileInfo File, Dna.DnaImportOutcome Outcome)>();
            var problems = new List<string>();
            foreach (var file in files)
            {
                try
                {
                    await using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        var outcome = await importService.ImportAsync(stream, file.Name, userKey.Value, $"data feed '{feed.DisplayName}'", mode, file.LastWriteTime, finish: false);
                        loaded.Add((file, outcome));
                    }
                    if (!feed.DnaReplaceAll) await repository.MarkLoadedAsync(feed.DataFeedKey, file);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    logger.LogWarning(ex, "Data feed {Feed} couldn't import {File}.", feed.DisplayName, file.FullName);
                    problems.Add(files.Count == 1 ? ex.Message : $"{file.Name}: {ex.Message}");
                }
            }

            var fileName = Truncate(files.Count switch { 0 => feed.FolderPath, 1 => files[0].FullName, _ => $"{feed.FolderPath} ({files.Count} workbooks)" }, 500);
            var tracked = await importService.FinishAsync(userKey.Value, relink: loaded.Count == 0);
            if (loaded.Count == 0 && problems.Count > 0) return failed(string.Join(" ", problems), fileName);

            var accounts = loaded.Sum(l => l.Outcome.AccountCount);
            var summary = loaded.Count switch
            {
                0 => $"No new workbook: every matching file ({matches.Count}) was imported before.",
                1 => (loaded[0].Outcome with { TrackedByRules = tracked }).Summary,
                _ => $"{loaded.Count} workbooks: " + (new Dna.DnaImportOutcome(accounts, string.Join(", ", loaded.Select(l => l.File.Name)), tracked, null,
                    loaded.Sum(l => l.Outcome.HardCodedCount), loaded.Sum(l => l.Outcome.SkippedAccounts))).Summary
            };
            if (problems.Count > 0) summary += $" Not imported: {string.Join(" ", problems)}";
            return new NewDataFeedRun
            {
                DataFeedKey = feed.DataFeedKey, TriggerType = triggerType, TriggeredBy = userKey,
                StartedAt = startedAt, FinishedAt = timeProvider.GetUtcNow().UtcDateTime,
                Outcome = problems.Count == 0 ? "Succeeded" : "CompletedWithErrors",
                FileName = fileName, TotalRows = accounts, ErrorRows = problems.Count,
                Summary = Truncate(summary, 500), ErrorMessage = problems.Count == 0 ? null : Truncate(string.Join(" ", problems), 2000),
                ResultJson = JsonSerializer.Serialize(new
                {
                    AccountCount = accounts, TrackedByRules = tracked,
                    Workbooks = loaded.Select(l => new { File = l.File.Name, l.Outcome.ScannedAt, l.Outcome.AccountCount, l.Outcome.SkippedAccounts, l.Outcome.SheetCounts })
                }, ResultJsonOptions)
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Data feed {Feed} failed.", feed.DisplayName);
            return failed(ex.Message, null);
        }
    }

    /// <summary>Hands the rows to the import that matches the feed type; returns counts, a one-line summary and the import's own result.</summary>
    private static async Task<(int Total, int Errors, string Summary, object Result)> ImportAsync(
        IServiceProvider services, DataFeedSummary feed, IReadOnlyList<IReadOnlyDictionary<string, string>> rows, string fileName, int? userKey)
    {
        var riskScoring = services.GetRequiredService<RiskScoringImportService>();
        var applications = services.GetRequiredService<ApplicationMappingImportService>();
        var profile = feed.ImportMappingProfileKey;

        if (feed.FeedType is "Applications" or "SafeAssignments" or "TargetInventory" or "AccountInventory" or "AccountAssignments" && userKey is null)
            throw new InvalidOperationException("No user to attribute the import to: the 'BlueTrack Data Feeds (system)' user is missing (it's seeded by Database/05_BlueTrack_Baseline_WebSeed.sql).");

        switch (feed.FeedType)
        {
            case "Applications":
            {
                var r = await applications.ImportApplicationsAsync(rows, userKey!.Value);
                return (r.TotalRows, r.Errors.Count, $"{ServerTextCulture.Count(r.CreatedCount)} created, {ServerTextCulture.Count(r.UpdatedCount)} updated, {ServerTextCulture.Count(r.UnchangedCount)} unchanged, {ServerTextCulture.Count(r.Errors.Count)} errors", r);
            }
            case "SafeAssignments":
            {
                var r = await applications.ImportSafeAssignmentsAsync(rows, userKey!.Value);
                return (r.TotalRows, r.Errors.Count, $"{ServerTextCulture.Count(r.AssignedCount)} assigned, {ServerTextCulture.Count(r.ChangedCount)} changed, {ServerTextCulture.Count(r.UnchangedCount)} unchanged, {ServerTextCulture.Count(r.Errors.Count)} errors", r);
            }
            case "AccountAssignments":   // D-241
            {
                var r = await applications.ImportAccountAssignmentsAsync(rows, userKey!.Value);
                return (r.TotalRows, r.Errors.Count, $"{ServerTextCulture.Count(r.AssignedCount)} assigned, {ServerTextCulture.Count(r.ChangedCount)} changed, {ServerTextCulture.Count(r.UnchangedCount)} unchanged, {ServerTextCulture.Count(r.Errors.Count)} errors", r);
            }
            case "AccountInventory":   // D-212
            {
                if (feed.SourceSystemKey is not { } sourceKey) throw new InvalidOperationException("This account inventory feed has no source system.");
                var r = await services.GetRequiredService<AccountInventoryImportService>()
                    .ImportAsync(rows, sourceKey, feed.SourceSystemName ?? sourceKey.ToString(), userKey!.Value, feed.SkipGroupRows);
                return (r.TotalRows, r.Errors.Count, r.Summary, r);
            }
        }

        var result = feed.FeedType switch
        {
            "TargetInventory" => await riskScoring.ImportTargetInventoryAsync(rows, profile, fileName, userKey!.Value),
            "AccessGroupInventory" => await riskScoring.ImportAccessGroupInventoryAsync(rows, profile, fileName),
            "AccessGroupTargetMap" => await riskScoring.ImportAccessGroupTargetMapAsync(rows, profile, fileName),
            "AccountAccessGroupMembership" => await riskScoring.ImportAccountAccessGroupMembershipAsync(rows, profile, fileName),
            "AccountTargetMap" => await riskScoring.ImportAccountTargetMapAsync(rows, profile, fileName),
            _ => throw new InvalidOperationException($"Unknown feed type '{feed.FeedType}'.")
        };
        var summary = $"{ServerTextCulture.Count(result.SucceededCount)} succeeded ({ServerTextCulture.Count(result.CreatedCount)} created, {ServerTextCulture.Count(result.MergedCount)} merged, {ServerTextCulture.Count(result.PendingReviewCount)} pending review{(result.IgnoredCount > 0 ? $", {ServerTextCulture.Count(result.IgnoredCount)} ignored before" : "")}), {ServerTextCulture.Count(result.Errors.Count)} errors";
        return (result.TotalRows, result.Errors.Count, summary, result);
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..(max - 1)] + "…";
}
