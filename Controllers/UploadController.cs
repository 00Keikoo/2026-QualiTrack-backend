using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Data;
using QualiTrack.Helpers;
using QualiTrack.Models;
using QualiTrack.Services;
using System.Security.Claims;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/uploads")]
[Authorize]
public class UploadController(AppDbContext db, 
    IStorageService storage, 
    FileValidationService fileValidation,
    ILogger<UploadController> logger) : ControllerBase
{
    private readonly string[] _allowedTypes = ["image/jpeg", "image/png", "image/jpg", "application/pdf"];
    private const int MaxImageWidth = 1280;
    private const int JpegQuality = 75;
    private const long MaxFileSizeBytes = 10 * 1024 * 1024; // 10MB

    [HttpPost("finding/{findingId}")]
    public async Task<IActionResult> UploadForFinding(Guid findingId, IFormFile file)
    {
        var finding = await db.Findings.FindAsync(findingId);
        if (finding is null) return NotFound("Finding tidak ditemukan");
        if (!await CanManageFindingAsync(finding)) return Forbid();

        var (isValid, errorMessage) = fileValidation.Validate(file);
        if (!isValid)
            return BadRequest(new { message = errorMessage });

        var key = await storage.UploadFileAsync(file);
        if (key is null) return BadRequest(new { message = "Gagal menyimpan file" });

        var evidence = new EvidenceFile
        {
            Id = Guid.NewGuid(),
            FileName = file.FileName,
            StoragePath = key,
            ContentType = file.ContentType,
            FileSizeBytes = file.Length,
            UploadedAt = DateTime.UtcNow,
            FindingId = findingId
        };

        await SaveEvidenceAsync(evidence, key);

        return Ok(new
        {
            fileId = evidence.Id,
            fileName = evidence.FileName,
            url = storage.GetPresignedUrl(key),
        });
    }

    [HttpPost("capa-action/{actionId}")]
    public async Task<IActionResult> UploadForCapaAction(Guid actionId, IFormFile file)
    {
        var action = await db.CAPAActions.FindAsync(actionId);
        if (action is null) return NotFound("CAPA Action tidak ditemukan");
        var picId = await db.CAPAs.Where(c => c.Id == action.CapaId).Select(c => (Guid?)c.PicId).SingleOrDefaultAsync();
        if (!User.IsInRole("AuditorInternal") && !CanManage(picId))
            return Forbid();

        var (isValid, errorMessage) = fileValidation.Validate(file);
        if (!isValid)
            return BadRequest(new { message = errorMessage });

        var key = await storage.UploadFileAsync(file);
        if (key is null) return BadRequest(new { message = "Gagal menyimpan file" });

        var evidence = new EvidenceFile
        {
            Id = Guid.NewGuid(),
            FileName = file.FileName,
            StoragePath = key,
            ContentType = file.ContentType,
            FileSizeBytes = file.Length,
            UploadedAt = DateTime.UtcNow,
            CapaActionId = actionId
        };

        await SaveEvidenceAsync(evidence, key);

        return Ok(new
        {
            fileId = evidence.Id,
            fileName = evidence.FileName,
            url = storage.GetPresignedUrl(key),
            originalSize = file.Length,
            compressedSize = file.Length,
            savedPercent = 0
        });
    }

    [HttpGet("finding/{findingId}")]
    public async Task<IActionResult> GetFindingFiles(
        Guid findingId,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var files = await db.EvidenceFiles
            .Where(e => e.FindingId == findingId)
            .OrderBy(e => e.Id)
            .Select(e => new { e.Id, e.FileName, e.StoragePath })
            .ToPagedResultAsync(pageNumber, pageSize);

        Response.SetPaginationHeaders(files, pageNumber, pageSize);
        return Ok(files.Data.Select(e => new
        {
            id = e.Id,
            fileName = e.FileName,
            url = storage.GetPresignedUrl(e.StoragePath)
        }).ToList());
    }

    [HttpDelete("{fileId}")]
    public async Task<IActionResult> Delete(Guid fileId)
    {
        var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var userRole = User.FindFirst(ClaimTypes.Role)?.Value;

        var evidence = await db.EvidenceFiles
            .Include(e => e.Finding)
            .Include(e => e.AuditResponse)
                .ThenInclude(r => r!.Session)
                    .ThenInclude(s => s.Schedule)
            .Include(e => e.CapaAction)
                .ThenInclude(a => a!.Capa)
            .FirstOrDefaultAsync(e => e.Id == fileId);

        if (evidence is null)
            return NotFound(new { message = "File tidak ditemukan" });

        // Validasi ownership berdasarkan relasi
        var canDelete = userRole == "Admin" || userRole =="QualityManager";
        if (!canDelete && evidence.FindingId.HasValue)
        {
            var finding = evidence.Finding;
            canDelete = finding?.ReporterId == userId;
        }

        if (!canDelete && evidence.AuditResponseId.HasValue)
        {
            var response = evidence.AuditResponse;
            canDelete = response?.Session?.Schedule?.AuditorId == userId;
        }

        if (!canDelete && evidence.CapaActionId.HasValue)
        {
            var action = evidence.CapaAction;
            canDelete = action?.Capa?.PicId == userId;
        }
        if (!canDelete)
            return Forbid();

        db.EvidenceFiles.Remove(evidence);
        await db.SaveChangesAsync();
        if (!await IsReferencedAsync(evidence.StoragePath))
            await DeleteAfterCommitAsync(evidence.StoragePath);

        return Ok(new { message = "File berhasil dihapus", fileId = fileId });
    }

    [HttpGet("file/{fileId}")]
    [Authorize]
    public async Task<IActionResult> GetFileById(Guid fileId)
    {
        var evidence = await db.EvidenceFiles.FindAsync(fileId);
        if (evidence is null) return NotFound(new { message = "File tidak ditemukan" });

        if (User.IsInRole("Auditee") && evidence.CapaActionId.HasValue)
        {
            if (!Guid.TryParse(
                User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
                out var userId))
                return Forbid();

            var allowed = await db.CAPAActions.AsNoTracking()
                .AnyAsync(a => a.Id == evidence.CapaActionId.Value &&
                    a.Capa != null && a.Capa.PicId == userId);

            if (!allowed) return Forbid();
        }

        return Ok(new
        {
            fileId = evidence.Id,
            fileName = evidence.FileName,
            url = storage.GetPresignedUrl(evidence.StoragePath),
            ContentType = evidence.ContentType,
            fileSizeBytes = evidence.FileSizeBytes,
            uploadedAt = evidence.UploadedAt,
            uploadedAtFormatted = DateHelper.FormatDateTime(evidence.UploadedAt)
        });
    }

    // POST /api/uploads/audit-response/{responseId}
    [HttpPost("audit-response/{responseId}")]
    [Authorize]
    public async Task<IActionResult> UploadForAuditResponse(Guid responseId, IFormFile file)
    {
        var response = await db.AuditResponses.FindAsync(responseId);
        if (response is null) return NotFound(new { message = "Response tidak ditemukan" });
        var auditorId = await db.AuditSessions.Where(s => s.Id == response.SessionId)
            .Select(s => (Guid?)s.Schedule.AuditorId).SingleOrDefaultAsync();
        if (!CanManage(auditorId)) return Forbid();

        if (response.Answer != ResponseAnswer.Conform)
            return BadRequest(new { message = "Upload evidence hanya untuk jawaban PASS" });

        var (isValid, errorMessage) = fileValidation.Validate(file);
        if (!isValid)
            return BadRequest(new { message = errorMessage });

        var key = await storage.UploadFileAsync(file);
        if (key is null) return BadRequest(new { message = "Gagal menyimpan file" });

        var evidence = new EvidenceFile
        {
            Id = Guid.NewGuid(),
            FileName = file.FileName,
            StoragePath = key,
            ContentType = file.ContentType,
            FileSizeBytes = file.Length,
            UploadedAt = DateTime.UtcNow,
            AuditResponseId = responseId
        };

        await SaveEvidenceAsync(evidence, key);

        return Ok(new
        {
            fileId = evidence.Id,
            fileName = evidence.FileName,
            url = storage.GetPresignedUrl(key)
        });
    }

    // GET /api/uploads/audit-response/{responseId}
    [HttpGet("audit-response/{responseId}")]
    [Authorize]
    public async Task<IActionResult> GetAuditResponseFiles(
        Guid responseId,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var files = await db.EvidenceFiles
            .Where(e => e.AuditResponseId == responseId)
            .OrderBy(e => e.Id)
            .Select(e => new { e.Id, e.FileName, e.StoragePath })
            .ToPagedResultAsync(pageNumber, pageSize);

        Response.SetPaginationHeaders(files, pageNumber, pageSize);
        return Ok(files.Data.Select(e => new
        {
            id = e.Id,
            fileName = e.FileName,
            url = storage.GetPresignedUrl(e.StoragePath)
        }).ToList());
    }

    private async Task SaveEvidenceAsync(EvidenceFile evidence, string key)
    {
        db.EvidenceFiles.Add(evidence);
        try
        {
            await db.SaveChangesAsync();
        }
        catch
        {
            try { await storage.DeleteFileAsync(key); }
            catch (Exception ex) { logger.LogWarning(ex, "Evidence upload compensation failed for {EvidenceId}", evidence.Id); }
            throw;
        }
    }

    private async Task<bool> CanManageFindingAsync(Finding finding)
    {
        if (User.IsInRole("Admin") || User.IsInRole("QualityManager"))
            return true;

        if (!Guid.TryParse(
            User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
            out var userId))
            return false;

        if (User.IsInRole("AuditorInternal"))
        {
            if (!finding.SessionId.HasValue)
                return true;

            return await db.AuditSessions.AsNoTracking()
                .AnyAsync(s => s.Id == finding.SessionId.Value &&
                    s.Schedule.AuditorId == userId);
        }

        return User.IsInRole("Auditee") &&
            finding.ReporterId == userId;
    }

    private bool CanManage(Guid? ownerId)
    {
        var role = User.FindFirst(ClaimTypes.Role)?.Value;
        if (role is "Admin" or "QualityManager") return true;
        return ownerId.HasValue && Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) && ownerId == id;
    }

    private async Task<bool> IsReferencedAsync(string key) =>
        await db.EvidenceFiles.AsNoTracking().AnyAsync(e => e.StoragePath == key) ||
        await db.Users.AsNoTracking().AnyAsync(u => u.ProfilePhotoUrl == key) ||
        await db.Departments.AsNoTracking().AnyAsync(d => d.LogoUrl == key);

    private async Task DeleteAfterCommitAsync(string key)
    {
        try { await storage.DeleteFileAsync(key); }
        catch (Exception ex) { logger.LogWarning(ex, "Committed evidence deletion left an orphan file"); }
    }
}
