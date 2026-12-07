using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Api.Services;
using Microsoft.Data.Sqlite;

namespace FL.LigArchivar.Api.Controllers;

[ApiController]
[Route("api/events")]
[Authorize]
public class EventsController(ArchiveService archiveService, RawConversionJobs raw, ILogger<EventsController> logger)
    : ControllerBase
{
    /// <summary>
    /// Returns event details including file list.
    /// GET /api/events?path=Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung
    /// </summary>
    [HttpGet]
    public ActionResult<EventDetailDto> GetEvent([FromQuery] string path)
    {
        if (!ArchiveService.ValidatePath(path))
            return BadRequest("Invalid path.");

        var dto = archiveService.GetEvent(path);
        if (dto == null)
            return NotFound();

        return Ok(dto);
    }

    /// <summary>
    /// Sequential rename. Acquires write lock; returns 409 if locked.
    /// POST /api/events/rename?path=Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung
    /// </summary>
    [HttpPost("rename")]
    public IActionResult Rename([FromQuery] string path, [FromBody] RenameRequestDto request) =>
        ToActionResult(archiveService.Rename(path, request, User.Identity!.Name!));

    /// <summary>
    /// DateTime-based rename. Acquires write lock; returns 409 if locked.
    /// POST /api/events/rename-by-datetime?path=Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung
    /// </summary>
    [HttpPost("rename-by-datetime")]
    public IActionResult RenameByDateTime([FromQuery] string path,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RenameByDateTimeRequestDto? request) =>
        ToActionResult(archiveService.RenameByDateTime(path, request?.ConfirmationToken, User.Identity!.Name!));

    [HttpPost("rename-folder")]
    public IActionResult RenameFolder([FromQuery] string path, RenameFolderRequestDto request) =>
        ToActionResult(archiveService.RenameFolder(path, request.NewName, User.Identity!.Name!));

    [HttpGet("raw/preview")]
    public async Task<IActionResult> PreviewRaw([FromQuery] string path, CancellationToken token)
    {
        if (!ArchiveService.ValidatePath(path))
            return BadRequest(new { Message = "Ungültiger Veranstaltungspfad." });
        try
        {
            var preview = await raw.PreviewAsync(path, User.Identity!.Name!, token);
            return preview is null ? NotFound() : Ok(preview);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "RAW preview could not read event {Path}.", path);
            return UnprocessableEntity(new { Message = "Die RAW-Kandidaten konnten nicht sicher geprüft werden." });
        }
    }

    [HttpPost("raw")]
    public async Task<IActionResult> StartRaw([FromQuery] string path, StartRawConversionDto request, CancellationToken token)
    {
        if (!ArchiveService.ValidatePath(path))
            return BadRequest(new { Message = "Ungültiger Veranstaltungspfad." });
        try
        {
            var job = await raw.StartAsync(path, User.Identity!.Name!, request.ConfirmationToken, token);
            return job is null ? NotFound() : AcceptedAtAction(nameof(GetRaw), new { path, id = job.Id }, job);
        }
        catch (RawConversionConflict ex)
        {
            return Conflict(new { ex.Message });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return RawUnavailable(ex, path);
        }
    }

    [HttpGet("raw")]
    public IActionResult GetRaw([FromQuery] string path, [FromQuery] Guid? id)
    {
        if (!ArchiveService.ValidatePath(path))
            return BadRequest(new { Message = "Ungültiger Veranstaltungspfad." });
        try
        {
            var job = raw.Get(path, User.Identity!.Name!, id);
            return job is null ? NotFound() : Ok(job);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return RawUnavailable(ex, path);
        }
    }

    [HttpDelete("raw")]
    public IActionResult CancelRaw([FromQuery] string path, [FromQuery] Guid id)
    {
        if (!ArchiveService.ValidatePath(path))
            return BadRequest(new { Message = "Ungültiger Veranstaltungspfad." });
        try
        {
            return raw.Cancel(path, User.Identity!.Name!, id) ? NoContent() : NotFound();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return RawUnavailable(ex, path);
        }
    }

    private ObjectResult RawUnavailable(Exception ex, string path)
    {
        logger.LogError(ex, "RAW conversion data unavailable for event {Path}.", path);
        return StatusCode(StatusCodes.Status503ServiceUnavailable,
            new { Message = "Die Veranstaltung oder das Konvertierungsprotokoll ist vorübergehend nicht verfügbar." });
    }

    private IActionResult ToActionResult(RenameOutcome outcome) => outcome switch
    {
        RenameCompleted completed => Ok(completed.Event),
        FolderRenameCompleted completed => Ok(new { completed.Path }),
        RenameNeedsConfirmation confirmation => Accepted(confirmation.Preview),
        RenameFailure { Rename: null } failure => StatusCode(failure.StatusCode, new { failure.Message }),
        RenameFailure failure => StatusCode(failure.StatusCode, new { failure.Message, failure.Rename }),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };
}
