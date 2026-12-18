using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.CyberArkDirect;
using BlueTrack.Api.Data;
using BlueTrack.Api.DataFeeds;
using BlueTrack.Api.Models;
using BlueTrack.Api.Secrets;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-211 (Data Sources phase 3, Design_Data-Sources.md): the CyberArk
/// sources on Admin > Data Sources. The settings are read each night by
/// dbo.usp_Import_Configured, the Agent job's Import step; there is no Run
/// now for the Privilege Cloud folder (decided 2026-10-09).
/// D-248: Self-Hosted is pulled by the API from PVWA's REST API (Self-Hosted
/// Direct, the only Self-Hosted source since D-278); it has a Test, a pull log
/// and a Run now, because a pull rejected by the change guard needs a way to
/// be accepted.
/// </summary>
[ApiController]
[Route("api/admin/cyberark-sources")]
[Authorize(Policy = Permissions.ManageDataSources)]
public sealed class CyberArkSourcesController(
    CyberArkSourceConfigRepository repository,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger,
    TimeProvider timeProvider,
    Security.AllowedFileRoots allowedFileRoots,
    SelfHostedDirectRepository directRepository,
    SelfHostedDirectRunner directRunner,
    SelfHostedDirectPullService directPullService,
    CredentialRepository credentialRepository,
    SecretsStoreRepository secretsStoreRepository,
    HealthChecks.ApiRunRecorder apiRunRecorder,
    ApiRunRepository apiRunRepository) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get() => Ok(await repository.GetAsync());

    [HttpPut]
    public async Task<IActionResult> Save([FromBody] CyberArkSourceSettings request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var settings = CyberArkSourceValidation.Normalize(request);
        var errors = CyberArkSourceValidation.Validate(settings, allowedFileRoots);
        if (errors.Count > 0)
        {
            return Problem(title: "Invalid CyberArk source settings", detail: string.Join(" ", errors), statusCode: StatusCodes.Status400BadRequest);
        }

        if (settings.PvwaCredentialKey is { } credentialKey && !await repository.CredentialExistsAsync(credentialKey))
        {
            return Problem(title: "Invalid CyberArk source settings", detail: "The credential doesn't exist. Choose one from Admin > Credentials.", statusCode: StatusCodes.Status400BadRequest);
        }

        var before = await repository.GetAsync();
        await repository.SaveAsync(settings, user.UserKey);

        List<FieldChange> changes = [];
        void Track(string field, string? beforeValue, string? newValue)
        {
            if (!before.IsConfigured || beforeValue != newValue) changes.Add(new FieldChange(field, before.IsConfigured ? beforeValue : null, newValue));
        }
        var old = before.Settings;
        Track(nameof(settings.ImportPrivilegeCloud), old.ImportPrivilegeCloud.ToString(), settings.ImportPrivilegeCloud.ToString());
        Track(nameof(settings.ExportFolderPath), old.ExportFolderPath, settings.ExportFolderPath);
        foreach (var ((field, _, newName), (_, _, oldName)) in settings.Files().Zip(old.Files()))
        {
            Track(field, oldName, newName);
        }
        Track(nameof(settings.ImportSelfHosted), old.ImportSelfHosted.ToString(), settings.ImportSelfHosted.ToString());
        Track(nameof(settings.PvwaBaseUrl), old.PvwaBaseUrl, settings.PvwaBaseUrl);
        Track(nameof(settings.PvwaFallbackUrls), old.PvwaFallbackUrls, settings.PvwaFallbackUrls);   // D-320
        Track(nameof(settings.IncludeBuiltInSafes), old.IncludeBuiltInSafes.ToString(), settings.IncludeBuiltInSafes.ToString());   // D-327
        Track(nameof(settings.ReadPendingAccounts), old.ReadPendingAccounts.ToString(), settings.ReadPendingAccounts.ToString());   // D-391
        Track(nameof(settings.PvwaCredentialKey), old.PvwaCredentialKey?.ToString(), settings.PvwaCredentialKey?.ToString());
        Track(nameof(settings.PvwaLogonMethod), old.PvwaLogonMethod, settings.PvwaLogonMethod);
        Track(nameof(settings.DirectPullTime), old.DirectPullTime, settings.DirectPullTime);
        Track(nameof(settings.DirectMaxChangePercent), old.DirectMaxChangePercent.ToString(), settings.DirectMaxChangePercent.ToString());
        Track(nameof(settings.DirectPullTimeLimitMinutes), old.DirectPullTimeLimitMinutes.ToString(), settings.DirectPullTimeLimitMinutes.ToString());
        Track(nameof(settings.DetailRefreshEnabled), old.DetailRefreshEnabled.ToString(), settings.DetailRefreshEnabled.ToString());
        Track(nameof(settings.DetailRefreshDays), old.DetailRefreshDays.ToString(), settings.DetailRefreshDays.ToString());
        Track(nameof(settings.DetailRefreshMaxAccounts), old.DetailRefreshMaxAccounts.ToString(), settings.DetailRefreshMaxAccounts.ToString());
        if (changes.Count > 0)
        {
            await auditLogger.LogAsync("FieldEdit", user.UserKey, "cyberark_source_config", "1",
                detail: before.IsConfigured ? "CyberArk source settings changed" : "CyberArk source settings created", fieldChanges: changes);
        }
        return NoContent();
    }

    /// <summary>
    /// Test, on unsaved values: the PVWA logon and what it can read (Self-Hosted
    /// Direct), and whether the export folder and today's files exist as the app pool sees them,
    /// with the columns the import needs in each file's header (D-228).
    /// SQL Server's service account reads the files at import, so it needs
    /// read access as well; the page says so.
    /// </summary>
    /// <remarks>D-313: <paramref name="full"/> reads everything a pull reads; without it the Self-Hosted check is quick.</remarks>
    [HttpPost("test")]
    public async Task<IActionResult> Test([FromBody] CyberArkSourceSettings request, [FromQuery] bool full = false)
    {
        var settings = CyberArkSourceValidation.Normalize(request);
        var errors = CyberArkSourceValidation.Validate(settings, allowedFileRoots);
        if (errors.Count > 0) return BadRequest(new { error = string.Join(" ", errors) });

        var checks = new List<CyberArkSourceTestCheck>();
        if (settings.ImportSelfHosted)
        {
            checks.AddRange(await directPullService.TestAsync(settings, HttpContext.RequestAborted, full));
        }

        if (settings.ImportPrivilegeCloud)
        {
            var folder = settings.ExportFolderPath!;
            var folderFound = Directory.Exists(folder);
            checks.Add(new CyberArkSourceTestCheck
            {
                Item = "Export folder",
                Ok = folderFound,
                Message = folderFound ? $"{folder} is readable." : "Folder not found, or the app pool can't read it."
            });
            if (folderFound)
            {
                var today = timeProvider.GetLocalNow().DateTime;
                var columns = await repository.GetImportColumnsAsync();
                foreach (var (field, label, fileName) in settings.Files())
                {
                    var expanded = FeedFileResolver.ExpandPattern(fileName, today);
                    var path = Path.Combine(folder, expanded);
                    if (!System.IO.File.Exists(path))
                    {
                        checks.Add(new CyberArkSourceTestCheck { Item = label, Ok = false, Message = $"{expanded} not found today." });
                        continue;
                    }
                    var kind = CyberArkImportColumns.FileKindOf(field);
                    checks.Add(await CheckHeaderAsync(label, expanded, path, columns.Where(c => c.FileKind == kind)));
                }
            }
        }
        return Ok(checks);
    }

    /// <summary>
    /// D-248: the named credentials the Direct source can use, names only. Admin > Credentials has its own list, but
    /// it needs a different permission than this page does, and a secret never leaves the server either way.
    /// </summary>
    [HttpGet("credentials")]
    public async Task<IActionResult> Credentials()
    {
        var result = new List<object>();
        foreach (var c in await credentialRepository.GetAllAsync())
        {
            // D-250: whether the backend this credential uses is set up (CP needs an AppID), so the page can say so.
            var (ready, note) = await CredentialBackendCheck.CheckAsync(secretsStoreRepository, c.BackendType);
            result.Add(new { c.CredentialKey, c.CredentialName, c.BackendType, BackendReady = ready, BackendNote = note });
        }
        return Ok(result);
    }

    /// <summary>
    /// D-250: just enough for a warning marker on the admin menu: whether Self-Hosted Direct is the saved source and how
    /// the latest pull ended. Cheap, so the menu can ask on every admin page.
    /// </summary>
    [HttpGet("direct/status")]
    public async Task<IActionResult> DirectStatus()
    {
        var settings = (await repository.GetAsync()).Settings;
        if (!settings.ImportSelfHosted) return Ok(new { enabled = false });
        var latest = (await directRepository.GetRecentAsync(1)).FirstOrDefault();
        return Ok(new { enabled = true, latestStatus = latest?.Status, latestMessage = latest?.Message });
    }

    /// <summary>
    /// D-248: the latest Self-Hosted Direct pulls, newest first, and whether one is running now. D-337: with the
    /// steps of the newest pull while it's still Started (running, or stopped without finishing), and the server's
    /// clock, so the page can say how long the step has taken.
    /// </summary>
    [HttpGet("direct/pulls")]
    public async Task<IActionResult> DirectPulls()
    {
        var pulls = await directRepository.GetRecentAsync(15);
        IReadOnlyList<PullStepRecord> steps = pulls.Count > 0 && pulls[0].Status == "Started" ? await directRepository.GetPullStepsAsync(pulls[0].PullKey) : [];
        return Ok(new { running = directRunner.IsRunning, serverTime = timeProvider.GetUtcNow().UtcDateTime, pulls, steps, scheduler = await PullSchedulerStateAsync() });
    }

    /// <summary>
    /// D-362: when this API process started, when its pull scheduler last woke (every minute), and the next pull time
    /// (UTC; DirectPullTime is server local time). A scheduler that hasn't woken for minutes won't start the pull.
    /// </summary>
    private async Task<object> PullSchedulerStateAsync()
    {
        var run = apiRunRecorder.CurrentRunKey is { } key ? await apiRunRepository.GetAsync(key) : null;
        var settings = (await repository.GetAsync()).Settings;
        DateTime? nextPullAt = null;
        if (FeedSchedule.TryParseTime(settings.DirectPullTime, out var pullTime))
        {
            var next = FeedSchedule.NextRun(timeProvider.GetLocalNow().DateTime, pullTime);
            var zone = timeProvider.LocalTimeZone;
            // A time skipped by a daylight-saving change has no UTC equivalent; the scheduler fires on the next wake.
            if (zone.IsInvalidTime(next)) next = next.AddHours(1);
            nextPullAt = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(next, DateTimeKind.Unspecified), zone);
        }
        return new { apiStartedAt = run?.StartedAt, checkedAt = run?.PullSchedulerCheckedAt, nextPullAt, staleAfterMinutes = PullSchedulerStaleMinutes };
    }

    /// <summary>D-362: the scheduler wakes every minute; this long without a wake means it has stopped (or a pull is running).</summary>
    public const int PullSchedulerStaleMinutes = 5;

    /// <summary>D-337: one pull's steps, for Pull details.</summary>
    [HttpGet("direct/pulls/{pullKey:long}/steps")]
    public async Task<IActionResult> DirectPullSteps(long pullKey) => Ok(await directRepository.GetPullStepsAsync(pullKey));

    /// <summary>
    /// D-248: Run now for Self-Hosted Direct: starts a pull in the background (the page polls the log). With
    /// <c>acceptChange</c> a change over the allowed percentage is accepted instead of rejected. Audit-logged.
    /// </summary>
    [HttpPost("direct/pull")]
    public async Task<IActionResult> DirectPull([FromBody] DirectPullRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var settings = (await repository.GetAsync()).Settings;
        if (!SelfHostedDirectPullService.IsOn(settings))
        {
            return Problem(title: "Self-Hosted isn't turned on", detail: "Turn on Self-Hosted and save its PVWA settings first.", statusCode: StatusCodes.Status400BadRequest);
        }
        if (!directRunner.TryStart(user.DisplayName ?? "an admin", request.AcceptChange))
        {
            return Problem(title: "A pull is already running", statusCode: StatusCodes.Status409Conflict);
        }
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "cyberark_source_config", "1",
            detail: request.AcceptChange ? "Self-Hosted Direct pull started, accepting a change over the allowed percentage" : "Self-Hosted Direct pull started");
        return Accepted();
    }

    /// <summary>D-275: cancels the running pull (nightly or Pull now). It ends as Failed, saying it was cancelled. Audit-logged.</summary>
    [HttpPost("direct/cancel")]
    public async Task<IActionResult> CancelDirectPull()
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (!directRunner.Cancel()) return Problem(title: "No pull is running", statusCode: StatusCodes.Status409Conflict);
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "cyberark_source_config", "1", detail: "Self-Hosted Direct pull cancelled");
        return Accepted();
    }

    /// <summary>
    /// D-228: reads only the file's header row and reports the required
    /// columns it lacks (the import would fail), or OK, noting optional
    /// columns it lacks (they import as empty).
    /// </summary>
    private static async Task<CyberArkSourceTestCheck> CheckHeaderAsync(
        string label, string fileName, string path, IEnumerable<CyberArkImportColumn> columnsOfKind)
    {
        IReadOnlyList<string> header;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            header = await RiskScoring.CsvFileReader.ReadHeaderAsync(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CsvHelper.CsvFormatException)
        {
            return new CyberArkSourceTestCheck { Item = label, Ok = false, Message = $"{fileName} found, but it could not be read: {ex.Message}" };
        }

        var (missingRequired, missingOptional) = CyberArkImportColumns.Compare(header, columnsOfKind);
        if (missingRequired.Count > 0)
        {
            return new CyberArkSourceTestCheck
            {
                Item = label,
                Ok = false,
                Message = $"{fileName} is missing the required column(s): {string.Join(", ", missingRequired)}. The import would fail."
            };
        }
        var note = missingOptional.Count == 0 ? "" : $" Not in the file, so imported as empty: {string.Join(", ", missingOptional)}.";
        return new CyberArkSourceTestCheck { Item = label, Ok = true, Message = $"{fileName} found, with the required columns.{note}" };
    }
}

/// <summary>D-248: body of Run now for Self-Hosted Direct.</summary>
public sealed class DirectPullRequest
{
    /// <summary>Accept a Safe or account count change larger than the allowed percentage (an admin has checked it).</summary>
    public bool AcceptChange { get; init; }
}
