using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-434: a status-only health endpoint for load balancers and monitoring, which can't sign in: "Healthy" (200) or
/// "Unhealthy" (503), as plain text, and nothing else, so it tells an anonymous caller nothing about the
/// installation. Unhealthy means BlueTrack can't serve: its database can't be read. The detailed checks (Secrets
/// Store, SIEM, backups) stay on the signed-in Deployment page (D-96). Its one query, reading whether it is on, is
/// the probe. Turned off on Global Application Configuration, it answers 404.
/// </summary>
[ApiController]
[Route("api/health")]
[AllowAnonymous]
public sealed class HealthController(AppConfigRepository appConfigRepository, ILogger<HealthController> logger) : ControllerBase
{
    [HttpGet]
    [HttpHead]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        bool enabled;
        try
        {
            enabled = await appConfigRepository.IsHealthEndpointEnabledAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Health endpoint: the database couldn't be read.");
            return Text("Unhealthy", StatusCodes.Status503ServiceUnavailable);
        }
        return enabled ? Text("Healthy", StatusCodes.Status200OK) : NotFound();
    }

    private ContentResult Text(string status, int code) => new() { Content = status, ContentType = "text/plain; charset=utf-8", StatusCode = code };
}
