using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using BlueTrack.Api.Reports;

namespace BlueTrack.Api.Controllers;

/// <summary>Design_Risk-Scoring.md, D-101-105, Phase A: single add/edit/delete for the Target inventory. Bulk CSV upload/import-template follow in Phase B.</summary>
[ApiController]
[Route("api/admin/targets")]
[Authorize(Policy = Permissions.ManageTargets)]
public sealed class TargetsController(
    TargetRepository repository,
    TagRepository tags,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger) : ControllerBase
{
    /// <summary>D-121: stacked filters (type/application) plus sort, and an X-Total-Count header carrying the unfiltered grand total (the JSON body stays a bare array, unchanged). D-124 Phase 2: the type filter is now the FK key (TargetTypeKey), not the old raw TargetType string. D-124 Phase 3: page/pageSize add server-side paging (2,380 real rows today); X-Filtered-Count carries how many rows match the current filter, ignoring paging.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] int? targetTypeKey = null,
        [FromQuery] int? applicationKey = null,
        [FromQuery] string? sort = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null,
        [FromQuery] string? linked = null,
        [FromQuery] string? search = null,
        [FromQuery] string? tag = null)
    {
        // D-229: linked = Hide (default) / Show, as Account Progress's linked feed accounts (D-212). D-409: tag = one tag's name.
        var sortBy = SortParser.Parse(sort);
        var results = await repository.GetAllAsync(targetTypeKey, applicationKey, sortBy, page, pageSize, linked, search, tag);
        var tagsByKey = await tags.GetForAsync(TagOwner.Target, results.Select(r => r.TargetKey).ToList());
        foreach (var row in results) row.Tags = tagsByKey.GetValueOrDefault(row.TargetKey) ?? [];
        Response.Headers["X-Total-Count"] = (await repository.GetTotalCountAsync()).ToString();
        Response.Headers["X-Filtered-Count"] = (await repository.GetFilteredCountAsync(targetTypeKey, applicationKey, linked, search, tag)).ToString();
        return Ok(results);
    }

    /// <summary>D-420: every target the list's filters match, in its sort, as CSV or Excel in the Target Inventory import's columns.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromServices] ReportExportService exportService, [FromQuery] string? format,
        [FromQuery] int? targetTypeKey = null, [FromQuery] int? applicationKey = null, [FromQuery] string? sort = null,
        [FromQuery] string? linked = null, [FromQuery] string? search = null, [FromQuery] string? tag = null)
    {
        var matching = await repository.GetFilteredCountAsync(targetTypeKey, applicationKey, linked, search, tag);
        var parameters = new Dictionary<string, string?>
        {
            ["targetTypeKey"] = targetTypeKey?.ToString(), ["applicationKey"] = applicationKey?.ToString(), ["sort"] = sort,
            ["linked"] = linked, ["search"] = search, ["tag"] = tag
        };
        return await exportService.ExportAsync(this, ReportExports.Targets, format, parameters, matching, async limit =>
        {
            var rows = await repository.GetAllAsync(targetTypeKey, applicationKey, SortParser.Parse(sort), null, null, linked, search, tag, exportLimit: limit);
            var tagsByKey = await tags.GetForAsync(TagOwner.Target, rows.Select(r => r.TargetKey).ToList());
            foreach (var row in rows) row.Tags = tagsByKey.GetValueOrDefault(row.TargetKey) ?? [];
            var identifierTypes = (await repository.GetIdentifierTypesAsync()).Select(t => t.IdentifierType).ToList();
            return ReportExports.TargetsTable(rows, identifierTypes);
        });
    }

    /// <summary>D-190: "Select all matching" for the list's bulk actions -- no keys if more match than the bulk limit.</summary>
    [HttpGet("keys")]
    public async Task<IActionResult> GetMatchingKeys([FromQuery] int? targetTypeKey, [FromQuery] int? applicationKey,
        [FromServices] BulkActions.BulkActionRunner runner, [FromQuery] string? linked = null, [FromQuery] string? search = null, [FromQuery] string? tag = null)
    {
        // D-383: the list's text filter too, so "select all matching" selects what the list shows. D-409: and its tag.
        var max = await runner.GetMaxItemsAsync();
        var matching = await repository.GetFilteredCountAsync(targetTypeKey, applicationKey, linked, search, tag);
        var keys = matching > max ? [] : await repository.GetFilteredKeysAsync(targetTypeKey, applicationKey, max, linked, search, tag);
        return Ok(new BulkKeysResult { MatchingCount = matching, MaxItems = max, Keys = keys });
    }

    private static readonly HashSet<string> BulkEditableFields = new(StringComparer.OrdinalIgnoreCase)
        { "TargetTypeKey", "ApplicationKey", "RiskScore", "Description", "DomainName", "AddTags", "RemoveTags" };

    /// <summary>D-190: the same values for the chosen fields on every selected target; each is saved (and audited) as a single edit would be.</summary>
    [HttpPost("bulk-edit")]
    public async Task<IActionResult> BulkEdit([FromBody] BulkEditTargetsRequest request, [FromServices] BulkActions.BulkActionRunner runner)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var error = await runner.ValidateAsync(request.Keys);
        bool Has(string field) => request.Fields.Contains(field, StringComparer.OrdinalIgnoreCase);
        if (error is null && request.Fields is not { Count: > 0 }) error = "Choose at least one field to change.";
        if (error is null && request.Fields.FirstOrDefault(f => !BulkEditableFields.Contains(f)) is { } unknown) error = $"'{unknown}' can't be bulk edited.";
        if (error is null && Has("TargetTypeKey") && (request.TargetTypeKey is null || !(await repository.GetTargetTypesAsync()).Any(t => t.TargetTypeKey == request.TargetTypeKey))) error = "Choose a valid Target Type.";
        if (error is null && Has("RiskScore") && request.RiskScore is null or < 0) error = "Risk Score must be 0 or more.";
        if (error is null && Has("DomainName")) error = TargetDomains.Normalize(request.DomainName).Error;   // D-408
        // D-409: tags to add and to remove, comma-separated.
        var (addError, addTags) = Has("AddTags") ? TagEdits.Parse(request.AddTags) : (null, []);
        var (removeError, removeTags) = Has("RemoveTags") ? TagEdits.Parse(request.RemoveTags) : (null, []);
        error ??= addError ?? removeError;
        var editsFields = request.Fields.Any(f => !TagEdits.BulkFields.Contains(f));
        if (error is not null) return Problem(title: "Invalid bulk edit", detail: error, statusCode: StatusCodes.Status400BadRequest);

        var result = await BulkActions.BulkActionRunner.RunAsync(request.Keys, async key =>
        {
            var before = await repository.GetByKeyAsync(key) ?? throw new BulkActions.BulkActionRunner.SkipException("Target not found.");
            var save = new SaveTargetRequest
            {
                TargetTypeKey = Has("TargetTypeKey") ? request.TargetTypeKey!.Value : before.TargetTypeKey,
                TargetName = before.TargetName,
                ApplicationKey = Has("ApplicationKey") ? request.ApplicationKey : before.ApplicationKey,
                RiskScore = Has("RiskScore") ? request.RiskScore!.Value : before.RiskScore,
                Description = Has("Description") ? (string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim()) : before.Description,
                DiscoverySource = before.DiscoverySource,
                DomainName = Has("DomainName") ? TargetDomains.Normalize(request.DomainName).Domain : before.DomainName,
                Identifiers = before.Identifiers.Select(i => new SaveTargetIdentifierRequest { IdentifierType = i.IdentifierType, IdentifierValue = i.IdentifierValue }).ToList()
            };
            if (editsFields) await repository.UpdateAsync(key, save, user.UserKey);
            List<FieldChange> changes = [];
            void Track(string name, object? oldValue, object? newValue)
            {
                if (oldValue?.ToString() != newValue?.ToString()) changes.Add(new FieldChange(name, oldValue?.ToString(), newValue?.ToString()));
            }
            Track("TargetTypeKey", before.TargetTypeKey, save.TargetTypeKey);
            Track("ApplicationKey", before.ApplicationKey, save.ApplicationKey);
            Track("RiskScore", before.RiskScore, save.RiskScore);
            Track("Description", before.Description, save.Description);
            Track("DomainName", before.DomainName, save.DomainName);
            if (addTags.Count > 0 || removeTags.Count > 0)
            {
                IReadOnlyList<string> tagsBefore, tagsAfter;
                try
                {
                    (tagsBefore, tagsAfter) = await tags.ChangeAsync(TagOwner.Target, key, addTags, removeTags);
                }
                catch (InvalidOperationException ex)
                {
                    throw new BulkActions.BulkActionRunner.SkipException(ex.Message, before.TargetName);
                }
                Track("Tags", TagEdits.Join(tagsBefore), TagEdits.Join(tagsAfter));
            }
            await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_target", key.ToString(),
                detail: $"Target '{before.TargetName}' updated (bulk edit)", fieldChanges: changes);
            return before.TargetName;
        });
        return Ok(result);
    }

    /// <summary>D-190: deletes the selected targets; a reason is required and recorded on each one's audit event.</summary>
    [HttpPost("bulk-delete")]
    public async Task<IActionResult> BulkDelete([FromBody] BulkDeleteRequest request, [FromServices] BulkActions.BulkActionRunner runner)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (await runner.ValidateAsync(request.Keys, reasonRequired: true, request.Reason) is { } error)
        {
            return Problem(title: "Invalid bulk delete", detail: error, statusCode: StatusCodes.Status400BadRequest);
        }

        var reason = request.Reason.Trim();
        var result = await BulkActions.BulkActionRunner.RunAsync(request.Keys, async key =>
        {
            var target = await repository.GetByKeyAsync(key) ?? throw new BulkActions.BulkActionRunner.SkipException("Target not found.");
            try
            {
                await repository.DeleteAsync(key);
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 547)
            {
                throw new BulkActions.BulkActionRunner.SkipException("Access groups or accounts still point at it, so it can't be deleted.", target.TargetName);
            }
            await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_target", key.ToString(),
                detail: $"Target '{target.TargetName}' deleted (bulk delete)", reason: reason);
            return target.TargetName;
        });
        return Ok(result);
    }

    /// <summary>D-225: the typeahead behind Target Match Review's link target (D-229) -- name or identifier value contains q (at least 2 characters), at most 20 results; linked targets are never offered.</summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search([FromQuery] string? q)
    {
        var text = q?.Trim() ?? "";
        if (text.Length < 2)
        {
            return Problem(title: "Search text too short", detail: "Type at least 2 characters to search.", statusCode: StatusCodes.Status400BadRequest);
        }
        if (text.Length > 300)
        {
            return Problem(title: "Search text too long", detail: "Search text can be at most 300 characters.", statusCode: StatusCodes.Status400BadRequest);
        }
        return Ok(await repository.SearchAsync(text));
    }

    [HttpGet("identifier-types")]
    public async Task<IActionResult> GetIdentifierTypes() => Ok(await repository.GetIdentifierTypesAsync());

    /// <summary>D-409: every tag in use (shared with Access Groups), for the edit page's suggestions and the list's Tag filter.</summary>
    [HttpGet("tags")]
    public async Task<IActionResult> GetTags() => Ok(await tags.GetAllAsync());

    /// <summary>D-124 Phase 2: web.dim_target_type reference data for the Type dropdown, mirroring the identifier-types route above.</summary>
    [HttpGet("target-types")]
    public async Task<IActionResult> GetTargetTypes() => Ok(await repository.GetTargetTypesAsync());

    /// <summary>D-124 Phase 4: backs the new routed Target Edit page, mirroring RiskExceptionsController.GetByKey's shape (a direct-navigation-safe single-row lookup, distinct from the paginated GetAll above).</summary>
    [HttpGet("{targetKey:int}")]
    public async Task<IActionResult> GetByKey(int targetKey)
    {
        var target = await repository.GetByKeyAsync(targetKey);
        if (target is null)
        {
            return NotFound();
        }

        target.Tags = (await tags.GetForAsync(TagOwner.Target, [targetKey])).GetValueOrDefault(targetKey) ?? [];   // D-409
        return Ok(target);
    }

    /// <summary>D-229: unlinks a linked target from its primary (never linked again automatically). 409 if it isn't linked.</summary>
    [HttpPost("{targetKey:int}/unlink")]
    public async Task<IActionResult> Unlink(int targetKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var unlinked = await repository.UnlinkAsync(targetKey, user.UserKey);
        if (unlinked is not { } link)
        {
            return Problem(title: "Not linked", detail: "This target isn't linked to another target.", statusCode: StatusCodes.Status409Conflict);
        }
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_target", targetKey.ToString(),
            detail: $"Target '{link.TargetName}' unlinked from target '{link.PrimaryTargetName}' (key {link.PrimaryTargetKey})",
            fieldChanges: [new FieldChange("LinkedToTargetKey", link.PrimaryTargetKey.ToString(), null)]);
        return NoContent();
    }

    public sealed record LinkTargetRequest(int PrimaryTargetKey);

    /// <summary>D-245: links this target to another (the primary) by hand. 400/409 say why not: itself, linked now, has linked targets, or the primary is itself linked.</summary>
    [HttpPost("{targetKey:int}/link")]
    public async Task<IActionResult> Link(int targetKey, [FromBody] LinkTargetRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var (targetName, primaryName) = await repository.LinkAsync(targetKey, request.PrimaryTargetKey, user.UserKey);
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_target", targetKey.ToString(),
            detail: $"Target '{targetName}' linked to target '{primaryName}' (key {request.PrimaryTargetKey}) by hand",
            fieldChanges: [new FieldChange("LinkedToTargetKey", null, request.PrimaryTargetKey.ToString())]);
        return NoContent();
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveTargetRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        if (TargetDomains.Normalize(request.DomainName).Error is { } domainError)   // D-408
            return Problem(title: "Invalid domain", detail: domainError, statusCode: StatusCodes.Status400BadRequest);
        var (tagError, newTags) = TagRepository.Normalize(request.Tags);   // D-409
        if (tagError is not null) return Problem(title: "Invalid tags", detail: tagError, statusCode: StatusCodes.Status400BadRequest);
        var key = await repository.CreateAsync(request, user.UserKey);
        if (newTags.Count > 0) await tags.ReplaceAsync(TagOwner.Target, key, newTags);
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_target", key.ToString(), detail: $"Target '{request.TargetName}' created",
            fieldChanges: newTags.Count > 0 ? [new FieldChange("Tags", null, TagEdits.Join(newTags))] : null);
        return CreatedAtAction(nameof(GetAll), new { }, new { targetKey = key });
    }

    [HttpPut("{targetKey:int}")]
    public async Task<IActionResult> Update(int targetKey, [FromBody] SaveTargetRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        if (TargetDomains.Normalize(request.DomainName).Error is { } domainError)   // D-408
            return Problem(title: "Invalid domain", detail: domainError, statusCode: StatusCodes.Status400BadRequest);
        var (tagError, newTags) = TagRepository.Normalize(request.Tags);   // D-409
        if (tagError is not null) return Problem(title: "Invalid tags", detail: tagError, statusCode: StatusCodes.Status400BadRequest);
        await repository.UpdateAsync(targetKey, request, user.UserKey);
        List<FieldChange>? tagChange = null;
        if (request.Tags is not null)
        {
            var tagsBefore = await tags.ReplaceAsync(TagOwner.Target, targetKey, newTags);
            var after = TagEdits.Join(newTags.Order(StringComparer.OrdinalIgnoreCase));
            if (TagEdits.Join(tagsBefore) != after) tagChange = [new FieldChange("Tags", TagEdits.Join(tagsBefore), after)];
        }
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_target", targetKey.ToString(), detail: $"Target '{request.TargetName}' updated", fieldChanges: tagChange);
        return NoContent();
    }

    [HttpDelete("{targetKey:int}")]
    public async Task<IActionResult> Delete(int targetKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        await repository.DeleteAsync(targetKey);
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_target", targetKey.ToString(), detail: "Target deleted");
        return NoContent();
    }
}
