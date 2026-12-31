using BlueTrack.Api.Audit;
using BlueTrack.Api.Formatting;

namespace BlueTrack.Api.Dna;

/// <summary>A DNA workbook that can't be imported; the message is for the admin.</summary>
public sealed class DnaImportException(string message) : Exception(message);

/// <summary>What an import did.</summary>
public sealed record DnaImportOutcome(int AccountCount, string SheetCounts, int TrackedByRules, DnaImportSummary? Latest, int HardCodedCount = 0,
    int SkippedAccounts = 0, DateTime? ScannedAt = null)
{
    public string Summary => $"{ServerTextCulture.Count(AccountCount)} accounts ({SheetCounts})"
        + (HardCodedCount > 0 ? $"; {ServerTextCulture.Count(HardCodedCount)} hard-coded credentials" : "")
        + (SkippedAccounts > 0 ? $"; {ServerTextCulture.Count(SkippedAccounts)} left out (their systems have a newer scan)" : "")
        + (TrackedByRules > 0 ? $"; {ServerTextCulture.Count(TrackedByRules)} tracked by the DNA tracking rules" : "");
}

/// <summary>
/// D-325, D-341, D-342: one DNA import, from an upload or a data feed: read the workbook, merge it with the stored DNA
/// data by system (D-446) or put it in its place, then let the enabled tracking rules track what they match, and audit it
/// (the file name and counts, never a cell).
/// </summary>
public sealed class DnaImportService(DnaRepository repository, AuditLogger auditLogger, ILogger<DnaImportService> logger,
    TimeProvider timeProvider, Data.MemoryReleaser? memoryReleaser = null)
{
    /// <summary>
    /// Imports one workbook. <paramref name="scanDate"/> is used when the workbook doesn't say when its scan ran.
    /// <paramref name="finish"/> false leaves out <see cref="FinishAsync"/>, for a caller importing several workbooks,
    /// which calls it once after the last.
    /// </summary>
    public async Task<DnaImportOutcome> ImportAsync(Stream workbook, string fileName, int userKey, string how,
        DnaImportMode mode = DnaImportMode.Merge, DateTime? scanDate = null, bool finish = true)
    {
        try
        {
            return await ImportCoreAsync(workbook, fileName, userKey, how, mode, scanDate, finish);
        }
        finally
        {
            // D-371: the workbook's rows are garbage once this returns; give their memory back to Windows.
            memoryReleaser?.ReleaseSoon("a DNA import");
        }
    }

    /// <summary>After an import: rebuilds the risk findings from the DNA data, then applies the tracking rules. Returns the accounts they tracked.</summary>
    public async Task<int> FinishAsync(int userKey, bool relink = false)
    {
        if (relink) await repository.RelinkAsync();
        await repository.RefreshRiskFindingsAsync();
        return await TrackByRulesAsync(userKey);
    }

    private async Task<DnaImportOutcome> ImportCoreAsync(Stream workbook, string fileName, int userKey, string how,
        DnaImportMode mode, DateTime? scanDate, bool finish)
    {
        DnaWorkbook content;
        try
        {
            content = DnaReportReader.ReadWorkbook(workbook);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException)
        {
            throw new DnaImportException($"The workbook couldn't be read: {ex.Message}");
        }
        var (rows, hardCoded) = content;
        if (rows.Count == 0 && hardCoded.Count == 0)
            throw new DnaImportException("The workbook has no account sheets (sheets with an \"Account Name\" column), so nothing was changed.");

        var sheetCounts = string.Join("; ", rows.GroupBy(r => r.SheetCode).Select(g => $"{g.Key}={g.Count()}"));
        // A date in the future would win over every later scan, so it isn't believed (a day's allowance for time zones).
        var latestBelievable = timeProvider.GetLocalNow().DateTime.AddDays(1);
        var scannedAt = content.ScannedAt is { } own && own <= latestBelievable ? own : scanDate;
        if (scannedAt is null)
            throw new DnaImportException("The workbook doesn't say when its scan ran, so nothing was changed. Give the scan date and import it again.");
        if (scannedAt > latestBelievable) throw new DnaImportException("The scan date is in the future, so nothing was changed.");

        var stored = await repository.StoreAsync(fileName, userKey, content, sheetCounts, scannedAt.Value, mode);
        await auditLogger.LogAsync("DnaImported", userKey, "dna_import", entityKey: null,
            detail: AuditLogger.ClipDetail($"DNA workbook '{fileName}' imported ({how}): {rows.Count} accounts ({sheetCounts}), {hardCoded.Count} hard-coded credentials; scan of {scannedAt:yyyy-MM-dd HH:mm}; "
                + (mode == DnaImportMode.Replace ? "it replaced all DNA data." : $"merged by system, {stored.SkippedAccounts} accounts left out (their systems have a newer scan).")));

        var tracked = finish ? await FinishAsync(userKey) : 0;
        return new DnaImportOutcome(rows.Count, sheetCounts, tracked, await repository.GetLatestImportAsync(), hardCoded.Count, stored.SkippedAccounts, scannedAt);
    }

    /// <summary>D-342: tracks what each enabled rule matches, in rule order; never fails the import (a problem is logged).</summary>
    public async Task<int> TrackByRulesAsync(int userKey)
    {
        try
        {
            var matches = await repository.GetRuleMatchesAsync();
            var total = 0;
            foreach (var rule in matches.GroupBy(m => (m.RuleKey, m.RuleName)))
            {
                var linked = await repository.TrackAsync(rule.Select(m => m.DnaAccountKey).ToList(), $"Rule: {rule.Key.RuleName}");
                if (linked == 0) continue;
                total += linked;
                await auditLogger.LogAsync("DnaAccountsTracked", userKey, "dna_track_rule", entityKey: rule.Key.RuleKey.ToString(),
                    detail: $"The DNA tracking rule '{rule.Key.RuleName}' tracked {linked} DNA account(s) in BlueTrack.");
            }
            return total;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "The DNA tracking rules couldn't be applied after the import.");
            return 0;
        }
    }
}
