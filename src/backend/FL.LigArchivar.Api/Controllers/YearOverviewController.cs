using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FL.LigArchivar.Api.Controllers;

[ApiController]
[Route("api/archive/year-overview")]
[Authorize]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class YearOverviewController(YearOverviewService overview, VideoOverviewJobs jobs,
    ILogger<YearOverviewController> logger) : ControllerBase
{
    [HttpGet("photos")]
    public IActionResult GetPhotos([FromQuery] string year, CancellationToken cancellationToken)
    {
        if (!YearOverviewService.IsYearName(year))
            return BadRequest(new { message = "Ungültiges Archivjahr." });
        try
        {
            var result = overview.GetPhotos(year, cancellationToken);
            return result is null ? NotFound(new { message = "Das Archivjahr wurde nicht gefunden." }) : Ok(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Could not read the photo overview for archive year {Year}.", year);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { message = "Die Fotoübersicht konnte nicht erstellt werden.", detail = ex.Message });
        }
    }

    [HttpPost("video")]
    public IActionResult StartVideo(StartVideoOverviewDto request)
    {
        if (User.Identity?.Name is not { } account)
            return Unauthorized();
        if (!YearOverviewService.IsYearName(request.Year) || request.JobId == Guid.Empty)
            return BadRequest(new { message = "Ungültiges Archivjahr oder ungültige Auftragskennung." });
        if (!jobs.TryStart(request.JobId, account, request.Year))
            return Conflict(new { message = "Dieser Auftrag kann nicht gestartet werden." });
        return AcceptedAtAction(nameof(GetVideo), new { id = request.JobId }, new { id = request.JobId });
    }

    [HttpGet("video/{id:guid}")]
    public IActionResult GetVideo(Guid id)
    {
        if (User.Identity?.Name is not { } account)
            return Unauthorized();
        var status = jobs.Get(id, account);
        return status is null ? NotFound(new { message = "Der Auftrag wurde nicht gefunden oder ist abgelaufen." }) : Ok(status);
    }

    [HttpDelete("video/{id:guid}")]
    public IActionResult CancelVideo(Guid id)
    {
        if (User.Identity?.Name is not { } account)
            return Unauthorized();
        return jobs.Cancel(id, account) ? NoContent() : NotFound();
    }
}
