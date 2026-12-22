using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Api.Services;

namespace FL.LigArchivar.Api.Controllers;

[ApiController]
[Route("api/archive")]
[Authorize]
public class ArchiveController : ControllerBase
{
    private readonly ArchiveService _archiveService;

    public ArchiveController(ArchiveService archiveService)
    {
        _archiveService = archiveService;
    }

    /// <summary>
    /// Returns the archive tree or a subtree, optionally skipping event content inspection.
    /// </summary>
    [HttpGet("tree")]
    public ActionResult<TreeNodeDto[]> GetTree([FromQuery] string? path = null, [FromQuery] bool includeContent = true,
        CancellationToken cancellationToken = default)
    {
        if (path != null && !ArchiveService.ValidatePath(path))
            return BadRequest("Invalid path.");

        var tree = _archiveService.GetTree(path, includeContent, cancellationToken);
        return Ok(tree);
    }
}
