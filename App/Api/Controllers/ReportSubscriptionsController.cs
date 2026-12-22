using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using BlueTrack.Api.ScheduledReports;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-444: scheduled reports. Anyone with ScheduleReports subscribes to an export
/// they can run (checked by requesting it as them); the owner edits, pauses,
/// sends now and deletes their own. An administrator (ManageApplicationConfiguration)
/// sees everyone's and can pause, resume or delete them.
/// </summary>
[ApiController]
[Route("api/report-subscriptions")]
[Authorize]
public sealed partial class ReportSubscriptionsController(
    ReportSubscriptionRepository repository,
    AppConfigRepository appConfigRepository,
    CurrentUserResolver currentUserResolver,
    SafeScopeResolver scopeResolver,
    ReportRequestRunner requestRunner,
    AuditLogger auditLogger,
    TimeProvider timeProvider) : ControllerBase
{
    private const string AuditEntity = "report_subscription";

    [GeneratedRegex("^/api/[a-z0-9][a-z0-9/_-]*/export$")]
    private static partial Regex ExportPathPattern();

    private bool IsAdmin => User.HasClaim(PermissionClaimsTransformation.PermissionClaimType, Permissions.ManageApplicationConfiguration);

    /// <summary>The caller's own; with all=true, an administrator gets everyone's.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] bool all = false)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (all && !IsAdmin) return Forbid();
        return Ok(await repository.GetAllAsync(all ? null : user.UserKey));
    }

    /// <summary>What the subscribe form checks recipients against.</summary>
    [HttpGet("rules")]
    public async Task<IActionResult> GetRules()
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var config = await appConfigRepository.GetAsync();
        return Ok(new ReportSubscriptionRules
        {
            AllowedDomains = RecipientRules.ParseDomains(config.ScheduledReportRecipientDomains),
            OwnEmail = string.IsNullOrWhiteSpace(user.Email) ? null : user.Email.Trim(),
            MaxAttachmentMb = config.ScheduledReportMaxAttachmentMb,
            MaxRecipients = RecipientRules.MaxRecipients
        });
    }

    [HttpGet("{subscriptionKey:int}")]
    public async Task<IActionResult> Get(int subscriptionKey)
    {
        var (_, subscription, error) = await FindAsync(subscriptionKey, ownerOnly: false);
        return error ?? Ok(subscription);
    }

    [Authorize(Policy = Permissions.ScheduleReports)]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveReportSubscriptionRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var (clean, error) = await ValidateAsync(request, user, existing: null);
        if (error is not null) return error;
        var probeError = await ProbeAsync(clean!, user);
        if (probeError is not null) return probeError;

        var key = await repository.InsertAsync(clean!, user.UserKey, NextRun(clean!));
        var created = (await repository.GetAsync(key))!;
        await auditLogger.LogAsync("FieldEdit", user.UserKey, AuditEntity, Key(key),
            detail: AuditLogger.ClipDetail($"Scheduled report '{created.SubscriptionName}' created"), fieldChanges: Changes(null, created));
        return StatusCode(StatusCodes.Status201Created, created);
    }

    /// <summary>The name, format, schedule and recipients; the report and its filters stay as subscribed.</summary>
    [Authorize(Policy = Permissions.ScheduleReports)]
    [HttpPut("{subscriptionKey:int}")]
    public async Task<IActionResult> Update(int subscriptionKey, [FromBody] SaveReportSubscriptionRequest request)
    {
        var (user, before, findError) = await FindAsync(subscriptionKey, ownerOnly: true);
        if (findError is not null) return findError;

        var (clean, error) = await ValidateAsync(request, user!, before);
        if (error is not null) return error;

        await repository.UpdateAsync(subscriptionKey, clean!, before!.IsPaused ? before.NextRunAt : NextRun(clean!));
        var after = (await repository.GetAsync(subscriptionKey))!;
        var changes = Changes(before, after);
        if (changes.Count > 0)
            await auditLogger.LogAsync("FieldEdit", user!.UserKey, AuditEntity, Key(subscriptionKey),
                detail: AuditLogger.ClipDetail($"Scheduled report '{after.SubscriptionName}' changed"), fieldChanges: changes);
        return Ok(after);
    }

    [HttpPost("{subscriptionKey:int}/pause")]
    public Task<IActionResult> Pause(int subscriptionKey) => SetPausedAsync(subscriptionKey, true);

    [HttpPost("{subscriptionKey:int}/resume")]
    public Task<IActionResult> Resume(int subscriptionKey) => SetPausedAsync(subscriptionKey, false);

    /// <summary>Sends it at the next check, within a minute.</summary>
    [Authorize(Policy = Permissions.ScheduleReports)]
    [HttpPost("{subscriptionKey:int}/send-now")]
    public async Task<IActionResult> SendNow(int subscriptionKey)
    {
        var (_, subscription, error) = await FindAsync(subscriptionKey, ownerOnly: true);
        if (error is not null) return error;
        if (subscription!.IsPaused)
            return Problem(title: "Paused", detail: "Resume the scheduled report before sending it.", statusCode: StatusCodes.Status409Conflict);
        await repository.SendNowAsync(subscriptionKey, timeProvider.GetLocalNow().DateTime);
        return Ok(await repository.GetAsync(subscriptionKey));
    }

    [HttpDelete("{subscriptionKey:int}")]
    public async Task<IActionResult> Delete(int subscriptionKey)
    {
        var (user, before, error) = await FindAsync(subscriptionKey, ownerOnly: false);
        if (error is not null) return error;
        if (!await repository.DeleteAsync(subscriptionKey)) return NotFound();
        await auditLogger.LogAsync("FieldEdit", user!.UserKey, AuditEntity, Key(subscriptionKey),
            detail: AuditLogger.ClipDetail($"Scheduled report '{before!.SubscriptionName}' of {before.OwnerName} deleted"), fieldChanges: Changes(before, null));
        return NoContent();
    }

    private async Task<IActionResult> SetPausedAsync(int subscriptionKey, bool paused)
    {
        var (user, before, error) = await FindAsync(subscriptionKey, ownerOnly: false);
        if (error is not null) return error;
        if (before!.IsPaused != paused)
        {
            var nextRunAt = paused ? before.NextRunAt : NextRun(before.Frequency, before.RunTime, before.RunDayOfWeek, before.RunDayOfMonth);
            await repository.SetPausedAsync(subscriptionKey, paused, nextRunAt);
            await auditLogger.LogAsync("FieldEdit", user!.UserKey, AuditEntity, Key(subscriptionKey),
                detail: AuditLogger.ClipDetail($"Scheduled report '{before.SubscriptionName}' of {before.OwnerName} {(paused ? "paused" : "resumed")}"),
                fieldChanges: [new FieldChange("IsPaused", before.IsPaused.ToString(), paused.ToString())]);
        }
        return Ok(await repository.GetAsync(subscriptionKey));
    }

    /// <summary>The subscription, if the caller may act on it: its owner, or (unless owner only) an administrator. Else 404.</summary>
    private async Task<(AppUser? User, ReportSubscription? Subscription, IActionResult? Error)> FindAsync(int subscriptionKey, bool ownerOnly)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return (null, null, Unauthorized());
        var subscription = await repository.GetAsync(subscriptionKey);
        if (subscription is null || (subscription.OwnerUserKey != user.UserKey && (ownerOnly || !IsAdmin))) return (user, null, NotFound());
        return (user, subscription, null);
    }

    private ObjectResult Invalid(string detail) =>
        Problem(title: "Invalid scheduled report", detail: detail, statusCode: StatusCodes.Status400BadRequest);

    private DateTime NextRun(SaveReportSubscriptionRequest s) => NextRun(s.Frequency!, s.RunTime!, s.RunDayOfWeek, s.RunDayOfMonth);

    private DateTime NextRun(string frequency, string runTime, int? dayOfWeek, int? dayOfMonth) =>
        ReportSchedule.Next(timeProvider.GetLocalNow().DateTime, frequency, TimeOnly.ParseExact(runTime, "HH:mm", CultureInfo.InvariantCulture), dayOfWeek, dayOfMonth);

    // The request, cleaned, or the 400 that says what's wrong. An edit keeps the subscribed report.
    private async Task<(SaveReportSubscriptionRequest? Clean, ObjectResult? Error)> ValidateAsync(
        SaveReportSubscriptionRequest request, AppUser user, ReportSubscription? existing)
    {
        var name = request.SubscriptionName?.Trim() ?? "";
        if (name.Length is 0 or > ReportSubscriptionRepository.MaxNameLength)
            return (null, Invalid($"A scheduled report needs a name of up to {ReportSubscriptionRepository.MaxNameLength} characters."));

        string title, exportPath, query, pagePath;
        if (existing is not null)
        {
            (title, exportPath, query, pagePath) = (existing.ReportTitle, existing.ExportPath, existing.Query, existing.PagePath);
        }
        else
        {
            title = request.ReportTitle?.Trim() ?? "";
            if (title.Length is 0 or > ReportSubscriptionRepository.MaxTitleLength)
                return (null, Invalid($"The report's title is up to {ReportSubscriptionRepository.MaxTitleLength} characters."));
            exportPath = request.ExportPath?.Trim() ?? "";
            if (exportPath.Length > ReportSubscriptionRepository.MaxExportPathLength || !ExportPathPattern().IsMatch(exportPath) || exportPath.Contains("//", StringComparison.Ordinal))
                return (null, Invalid("That isn't a report export."));
            if (RequestQuery(request.Query) is not { } cleaned || cleaned.Length > ReportSubscriptionRepository.MaxQueryLength)
                return (null, Invalid($"The report's filters can't be read, or are longer than {ReportSubscriptionRepository.MaxQueryLength} characters."));
            query = cleaned;
            pagePath = request.PagePath?.Trim() ?? "";
            // A path from the site root only: SiteUrl + PagePath must stay on the site.
            if (pagePath.Length is 0 or > ReportSubscriptionRepository.MaxPagePathLength || !pagePath.StartsWith('/') || pagePath.StartsWith("//", StringComparison.Ordinal)
                || pagePath.Contains('\\') || pagePath.Any(char.IsControl))
                return (null, Invalid("The report's page address must be a path on this site, starting with /."));
        }

        var format = request.Format?.Trim().ToLowerInvariant();
        if (format is not ("csv" or "xlsx")) return (null, Invalid("Format must be csv or xlsx."));
        var frequency = ReportSchedule.Frequencies.FirstOrDefault(f => string.Equals(f, request.Frequency, StringComparison.OrdinalIgnoreCase));
        if (frequency is null) return (null, Invalid("Frequency must be Daily, Weekly or Monthly."));
        if (!TimeOnly.TryParseExact(request.RunTime?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var runTime))
            return (null, Invalid("The time must be HH:mm (24-hour)."));
        int? dayOfWeek = frequency == ReportSchedule.Weekly ? request.RunDayOfWeek : null;
        int? dayOfMonth = frequency == ReportSchedule.Monthly ? request.RunDayOfMonth : null;
        if (frequency == ReportSchedule.Weekly && dayOfWeek is not (>= 0 and <= 6)) return (null, Invalid("Choose the day of the week."));
        if (frequency == ReportSchedule.Monthly && dayOfMonth is not (>= 0 and <= 28)) return (null, Invalid("Choose a day of the month from 1 to 28, or the last day."));

        var recipients = RecipientRules.ParseRecipients(request.Recipients);
        var config = await appConfigRepository.GetAsync();
        if (RecipientRules.Check(recipients, RecipientRules.ParseDomains(config.ScheduledReportRecipientDomains), user.Email) is { } recipientError)
            return (null, Invalid(recipientError));
        var recipientList = string.Join("; ", recipients);
        if (recipientList.Length > ReportSubscriptionRepository.MaxRecipientsLength)
            return (null, Invalid($"The recipients are up to {ReportSubscriptionRepository.MaxRecipientsLength} characters."));

        return (new SaveReportSubscriptionRequest
        {
            SubscriptionName = name, ReportTitle = title, ExportPath = exportPath, Query = query, PagePath = pagePath, Format = format,
            Frequency = frequency, RunTime = runTime.ToString("HH:mm", CultureInfo.InvariantCulture), RunDayOfWeek = dayOfWeek, RunDayOfMonth = dayOfMonth,
            Recipients = recipientList
        }, null);
    }

    private static string? RequestQuery(string? query) => ReportRequestRunner.CleanQuery(query);

    /// <summary>
    /// Asks the export, as the caller, for a format no export knows: one they may run
    /// answers 400 "Invalid export format" before reading any rows.
    /// </summary>
    private async Task<ObjectResult?> ProbeAsync(SaveReportSubscriptionRequest s, AppUser user)
    {
        var roles = PermissionClaimsTransformation.RoleNamesOf(User);
        var run = new ScheduledRunFeature
        {
            UserKey = user.UserKey,
            ExternalIdentifier = user.ExternalIdentifier,
            DisplayName = user.DisplayName,
            Permissions = User.FindAll(PermissionClaimsTransformation.PermissionClaimType).Select(c => c.Value).Distinct(StringComparer.Ordinal).ToList(),
            Roles = roles,
            SeesAllData = await scopeResolver.SeesAllDataAsync(roles)
        };
        var response = await requestRunner.RunAsync(run, s.ExportPath!, s.Query!, ReportRequestRunner.ProbeFormat, HttpContext.RequestAborted);
        return response switch
        {
            { StatusCode: StatusCodes.Status400BadRequest, ProblemTitle: ReportRequestRunner.InvalidFormatTitle } => null,
            { StatusCode: StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden } =>
                Problem(title: "No permission", detail: "You don't have permission to this report.", statusCode: StatusCodes.Status403Forbidden),
            { StatusCode: StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed } => Invalid("That isn't a report export."),
            { StatusCode: StatusCodes.Status400BadRequest } => Invalid("The report's filters aren't valid: " + (response.ProblemDetail ?? response.ProblemTitle ?? "no detail")),
            _ => Invalid($"The report couldn't be checked ({response.StatusCode}).")
        };
    }

    private static string Key(int key) => key.ToString(CultureInfo.InvariantCulture);

    private static List<FieldChange> Changes(ReportSubscription? before, ReportSubscription? after)
    {
        List<FieldChange> changes = [];
        void Add(string field, Func<ReportSubscription, string?> value)
        {
            string? old = before is null ? null : value(before), now = after is null ? null : value(after);
            if (old != now) changes.Add(new FieldChange(field, old, now));
        }
        Add("SubscriptionName", s => s.SubscriptionName);
        Add("OwnerUserKey", s => s.OwnerUserKey.ToString(CultureInfo.InvariantCulture));
        Add("ReportTitle", s => s.ReportTitle);
        Add("ExportPath", s => s.ExportPath);
        Add("Query", s => s.Query);
        Add("Format", s => s.Format);
        Add("Frequency", s => s.Frequency);
        Add("RunTime", s => s.RunTime);
        Add("RunDayOfWeek", s => s.RunDayOfWeek?.ToString(CultureInfo.InvariantCulture));
        Add("RunDayOfMonth", s => s.RunDayOfMonth?.ToString(CultureInfo.InvariantCulture));
        Add("Recipients", s => s.Recipients);
        return changes;
    }
}
