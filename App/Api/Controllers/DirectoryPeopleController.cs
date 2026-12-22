using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Owners;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-436: the owner picker on an account's page and an Application's page. Searches the AD domains with Use for
/// integration on; a chosen person is read again from the directory and stored, and the page saves its key. Open to
/// whoever may set an owner: EditAccountProgress (accounts) or CurateApplicationMapping (Applications).
/// </summary>
[ApiController]
[Route("api/directory/people")]
[Authorize]
public sealed class DirectoryPeopleController(
    IPeopleDirectory directory,
    OwnerDirectoryService ownerDirectory,
    DirectoryPersonRepository repository) : ControllerBase
{
    public const int MinSearchLength = 2;
    public const int MaxResults = 20;

    public sealed record SelectPersonRequest(string DomainName, string SamAccountName);

    private bool MaySetOwners() =>
        User.HasClaim(PermissionClaimsTransformation.PermissionClaimType, Permissions.EditAccountProgress)
        || User.HasClaim(PermissionClaimsTransformation.PermissionClaimType, Permissions.CurateApplicationMapping);

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? search, CancellationToken cancellationToken)
    {
        if (!MaySetOwners()) return Forbid();
        if (string.IsNullOrWhiteSpace(search) || search.Trim().Length < MinSearchLength)
        {
            return BadRequest(new { error = $"Type at least {MinSearchLength} characters." });
        }
        var result = await directory.SearchAsync(search.Trim(), MaxResults, cancellationToken);
        return Ok(new
        {
            People = result.People.Select(p => new { p.DomainName, p.SamAccountName, p.DisplayName, p.UserPrincipalName, p.Email, p.IsEnabled }),
            result.FailedDomains,
            NoDomains = result.DomainCount == 0
        });
    }

    [HttpPost("select")]
    public async Task<IActionResult> Select([FromBody] SelectPersonRequest request, CancellationToken cancellationToken)
    {
        if (!MaySetOwners()) return Forbid();
        if (string.IsNullOrWhiteSpace(request.DomainName) || string.IsNullOrWhiteSpace(request.SamAccountName)) return BadRequest(new { error = "A domain and an account name are needed." });
        var person = await ownerDirectory.SelectAsync(request.DomainName.Trim(), request.SamAccountName.Trim(), cancellationToken);
        return person is null ? NotFound(new { error = "That person wasn't found in the directory." }) : Ok(person);
    }

    [HttpGet("{directoryPersonKey:int}")]
    public async Task<IActionResult> Get(int directoryPersonKey)
    {
        if (!MaySetOwners()) return Forbid();
        return await repository.GetAsync(directoryPersonKey) is { } person ? Ok(person) : NotFound();
    }
}
