using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using BlueTrack.Api.Notifications.Webhooks;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-432: the webhooks on Admin > Notifications. A webhook's URL is the password of a stored credential, so choosing
/// or changing its credential is a credential decision as well (D-198's rule for the SMTP login): it also needs
/// ManageCredentials, and the credentials to choose from are listed only to that permission anyway.
/// </summary>
[ApiController]
[Route("api/admin/notifications/webhooks")]
[Authorize(Policy = Permissions.ManageNotifications)]
public sealed class NotificationWebhooksController(
    NotificationWebhookRepository repository,
    CredentialRepository credentialRepository,
    NotificationWebhookDispatcher dispatcher,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll() => Ok(await repository.GetAllAsync());

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveNotificationWebhookRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (await ValidateAsync(request, null) is { } invalid) return invalid;
        int key;
        try
        {
            key = await repository.CreateAsync(request, user.UserKey);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return DuplicateName(request.DisplayName);
        }
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "notification_webhook", key.ToString(), detail: AuditLogger.ClipDetail($"Webhook {Describe(request)} added"));
        return CreatedAtAction(nameof(GetAll), new { }, new { webhookKey = key });
    }

    [HttpPut("{webhookKey:int}")]
    public async Task<IActionResult> Update(int webhookKey, [FromBody] SaveNotificationWebhookRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await repository.GetAsync(webhookKey);
        if (before is null) return NotFound();
        if (await ValidateAsync(request, before) is { } invalid) return invalid;
        try
        {
            await repository.UpdateAsync(webhookKey, request, user.UserKey);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return DuplicateName(request.DisplayName);
        }
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "notification_webhook", webhookKey.ToString(), detail: AuditLogger.ClipDetail($"Webhook {Describe(request)} updated"));
        return NoContent();
    }

    [HttpDelete("{webhookKey:int}")]
    public async Task<IActionResult> Delete(int webhookKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await repository.GetAsync(webhookKey);
        if (before is null) return NotFound();
        await repository.DeleteAsync(webhookKey);
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "notification_webhook", webhookKey.ToString(), detail: AuditLogger.ClipDetail($"Webhook '{before.DisplayName}' deleted"));
        return NoContent();
    }

    /// <summary>Posts a test message now, in the webhook's format. Audit-logged as a ConnectionTest, as Send Test Email is.</summary>
    [HttpPost("{webhookKey:int}/test")]
    public async Task<IActionResult> Test(int webhookKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var target = await repository.GetTargetAsync(webhookKey);
        if (target is null) return NotFound();
        var error = await dispatcher.PostAsync(target, "Test", "BlueTrack: test message",
            "This is a test message from BlueTrack's Notifications admin page. If you can read this, the webhook works.");
        await auditLogger.LogAsync("ConnectionTest", user.UserKey, "notification_webhook", webhookKey.ToString(),
            detail: AuditLogger.ClipDetail(error is null ? $"Test post to webhook '{target.DisplayName}' ({target.Format}) worked" : $"Test post to webhook '{target.DisplayName}' ({target.Format}) failed: {error}"));
        return Ok(error is null ? new { success = true, error = (string?)null } : new { success = false, error = (string?)error });
    }

    private async Task<IActionResult?> ValidateAsync(SaveNotificationWebhookRequest request, NotificationWebhook? before)
    {
        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Length > 200) errors.Add("Enter a name of up to 200 characters.");
        if (!WebhookFormats.All.Contains(request.Format)) errors.Add($"Format must be one of {string.Join(", ", WebhookFormats.All)}.");
        if ((await credentialRepository.GetAllAsync()).All(c => c.CredentialKey != request.CredentialKey)) errors.Add("Choose a stored credential whose password is the webhook's URL.");
        var known = await repository.GetTypeNamesAsync();
        var unknown = request.NotificationTypeNames.Where(t => !known.Contains(t)).ToList();
        if (unknown.Count > 0) errors.Add($"Unknown notification type: {string.Join(", ", unknown)}.");
        if (errors.Count > 0) return Problem(title: "Invalid webhook", detail: string.Join(" ", errors), statusCode: StatusCodes.Status400BadRequest);

        if (before?.CredentialKey != request.CredentialKey
            && !User.HasClaim(PermissionClaimsTransformation.PermissionClaimType, Permissions.ManageCredentials))
        {
            return Problem(title: "Credential permission needed", statusCode: StatusCodes.Status403Forbidden,
                detail: "Choosing the credential that holds a webhook's URL also needs the ManageCredentials permission.");
        }
        return null;
    }

    private ObjectResult DuplicateName(string name) =>
        Problem(title: "Name in use", detail: $"Another webhook is already called '{name}'.", statusCode: StatusCodes.Status409Conflict);

    private static string Describe(SaveNotificationWebhookRequest r) =>
        $"'{r.DisplayName}' ({r.Format}, credential {r.CredentialKey}, {(r.IsActive ? "active" : "inactive")}; types: {(r.NotificationTypeNames.Count == 0 ? "none" : string.Join(", ", r.NotificationTypeNames))})";
}
