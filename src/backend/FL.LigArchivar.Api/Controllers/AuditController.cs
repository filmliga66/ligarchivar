using FL.LigArchivar.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace FL.LigArchivar.Api.Controllers;

[ApiController]
[Route("api/audit")]
[Authorize]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AuditController(RenameAuditStore audit, ILogger<AuditController> logger) : ControllerBase
{
    [HttpGet]
    public IActionResult List([FromQuery] long? before, [FromQuery] int limit = 25)
    {
        if (before is <= 0 || limit is < 1 or > 100)
            return BadRequest(new { message = "Ungültige Seitengröße oder Position." });

        try
        {
            return Ok(audit.List(before, limit));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return ReadError(ex);
        }
    }

    [HttpGet("{operationId}")]
    public IActionResult GetOperation(Guid operationId)
    {
        try
        {
            var entries = audit.GetOperation(operationId);
            return entries.Length == 0 ? NotFound(new { message = "Vorgang nicht im Protokoll gefunden." }) : Ok(entries);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return ReadError(ex);
        }
    }

    private ObjectResult ReadError(Exception ex)
    {
        logger.LogError(ex, "Could not read the rename audit database.");
        return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Das Protokoll ist nicht lesbar." });
    }
}
