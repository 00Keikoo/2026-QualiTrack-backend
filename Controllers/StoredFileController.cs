using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Data;
using QualiTrack.Services;
using System.Security.Claims;

namespace QualiTrack.Controllers;

[ApiController]
public sealed class StoredFileController(AppDbContext db, IStorageService storage) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("/uploads/{**name}")]
    public async Task<IActionResult> Get(string name)
    {
        if (storage is not LocalStorageService local ||
            !local.TryResolvePath($"uploads/{name}", out var path))
            return NotFound();

        var key = $"uploads/{name}";
        var privateEvidence = await db.EvidenceFiles.AsNoTracking().AnyAsync(e => e.StoragePath == key);
        var publicAsset = !privateEvidence &&
            (await db.Users.AsNoTracking().AnyAsync(u => u.ProfilePhotoUrl == key) ||
             await db.Departments.AsNoTracking().AnyAsync(d => d.LogoUrl == key));
        var signed = local.IsValidAccessUrl(key, Request.Query["expires"], Request.Query["sig"]);
        var evidence = User.Identity?.IsAuthenticated == true && privateEvidence;

        if (evidence && User.IsInRole("Auditee"))
        {
            evidence = Guid.TryParse(
                User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
                out var userId) &&
                !await db.EvidenceFiles.AsNoTracking()
                    .AnyAsync(e => e.StoragePath == key &&
                        e.CapaActionId.HasValue &&
                        (e.CapaAction == null ||
                         e.CapaAction.Capa == null ||
                         e.CapaAction.Capa.PicId != userId));
        }

        if (!publicAsset && !signed && !evidence)
            return User.Identity?.IsAuthenticated == true ? Forbid() : Unauthorized();
        if (!System.IO.File.Exists(path))
            return NotFound();

        var contentType = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".pdf" => "application/pdf",
            _ => "application/octet-stream"
        };
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cache-Control"] = publicAsset ? "public, max-age=300" : "private, no-store";
        return PhysicalFile(path, contentType, enableRangeProcessing: true);
    }
}
