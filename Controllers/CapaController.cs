using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using QualiTrack.Data;
using QualiTrack.Models;
using QualiTrack.DTOs;
using QualiTrack.Filters;
using QualiTrack.Helpers;
using QualiTrack.Constants;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/capas")]
[Authorize]
[ValidateModelAttribute]
public class CapaController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal,Auditee")]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? statusName,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var query = db.CAPAs.AsQueryable();

        if (!string.IsNullOrEmpty(statusName))
            query = query.Where(c => c.Status!.Name == statusName);

        if (User.IsInRole("Auditee"))
        {
            var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            query = query.Where(c => c.PicId == userId);
        }

        var pagedResult = await query
            .OrderBy(c => c.Id)
            .AsSplitQuery()
            .Select(c => new CAPAResponseDto
            {
                Id = c.Id,
                FindingId = c.FindingId,
                FindingTitle = c.Finding != null
                    ? (string.IsNullOrEmpty(c.Finding.ClauseRef) ? c.Finding.Title : c.Finding.ClauseRef + " - " + c.Finding.Title)
                    : string.Empty,
                FindingCategory = c.Finding != null && c.Finding.Category != null ? c.Finding.Category.Name : string.Empty,
                RootCause = c.RootCause,
                CorrectiveAction = c.CorrectiveAction,
                PreventiveAction = c.PreventiveAction,
                Deadline = c.Deadline,
                StatusId = c.StatusId,
                StatusName = c.Status != null ? c.Status.Name : string.Empty,
                PicId = c.PicId,
                PicName = c.Pic != null ? c.Pic.FullName : null,
                CreatedAt = c.CreatedAt,
                ClosedAt = c.ClosedAt,
                Actions = c.Actions
                    .OrderBy(a => a.DoneAt)
                    .ThenBy(a => a.Id)
                    .Select(a => new CAPAActionResponseDto
                {
                    Id = a.Id,
                    CapaId = a.CapaId,
                    Description = a.Description,
                    DoneById = a.DoneById,
                    DoneByName = a.DoneBy != null ? a.DoneBy.FullName : null,
                    DoneAt = a.DoneAt
                }).ToList(),
                CloseOut = c.CloseOut == null ? null : new CloseOutResponseDto
                {
                    Id = c.CloseOut.Id,
                    CapaId = c.CloseOut.CapaId,
                    IsEffective = c.CloseOut.IsEffective,
                    VerificationNotes = c.CloseOut.VerificationNotes,
                    VerifiedById = c.CloseOut.VerifiedById,
                    VerifiedByName = c.CloseOut.VerifiedBy != null ? c.CloseOut.VerifiedBy.FullName : null,
                    VerifiedAt = c.CloseOut.VerifiedAt
                }
            })
            .ToPagedResultAsync(pageNumber, pageSize);

        foreach (var item in pagedResult.Data) FillFormatted(item);

        Response.SetPaginationHeaders(pagedResult, pageNumber, pageSize);
        return Ok(pagedResult.Data);
    }

    [HttpGet("overdue")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal,Auditee")]
    public async Task<IActionResult> GetOverdue(
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var query = db.CAPAs
            .Where(c => c.Deadline < today && !c.Status!.IsTerminal)
            .AsQueryable();

        if (User.IsInRole("Auditee"))
        {
            var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            query = query.Where(c => c.PicId == userId);
        }

        var pagedResult = await query
            .OrderBy(c => c.Id)
            .AsSplitQuery()
            .Select(c => new CAPAResponseDto
            {
                Id = c.Id,
                FindingId = c.FindingId,
                FindingTitle = c.Finding != null
                    ? (string.IsNullOrEmpty(c.Finding.ClauseRef) ? c.Finding.Title : c.Finding.ClauseRef + " - " + c.Finding.Title)
                    : string.Empty,
                FindingCategory = c.Finding != null && c.Finding.Category != null ? c.Finding.Category.Name : string.Empty,
                RootCause = c.RootCause,
                CorrectiveAction = c.CorrectiveAction,
                PreventiveAction = c.PreventiveAction,
                Deadline = c.Deadline,
                StatusId = c.StatusId,
                StatusName = c.Status != null ? c.Status.Name : string.Empty,
                PicId = c.PicId,
                PicName = c.Pic != null ? c.Pic.FullName : null,
                CreatedAt = c.CreatedAt,
                ClosedAt = c.ClosedAt,
                Actions = c.Actions
                    .OrderBy(a => a.DoneAt)
                    .ThenBy(a => a.Id)
                    .Select(a => new CAPAActionResponseDto
                {
                    Id = a.Id,
                    CapaId = a.CapaId,
                    Description = a.Description,
                    DoneById = a.DoneById,
                    DoneByName = a.DoneBy != null ? a.DoneBy.FullName : null,
                    DoneAt = a.DoneAt
                }).ToList(),
                CloseOut = c.CloseOut == null ? null : new CloseOutResponseDto
                {
                    Id = c.CloseOut.Id,
                    CapaId = c.CloseOut.CapaId,
                    IsEffective = c.CloseOut.IsEffective,
                    VerificationNotes = c.CloseOut.VerificationNotes,
                    VerifiedById = c.CloseOut.VerifiedById,
                    VerifiedByName = c.CloseOut.VerifiedBy != null ? c.CloseOut.VerifiedBy.FullName : null,
                    VerifiedAt = c.CloseOut.VerifiedAt
                }
            })
            .ToPagedResultAsync(pageNumber, pageSize);

        foreach (var item in pagedResult.Data) FillFormatted(item);

        Response.SetPaginationHeaders(pagedResult, pageNumber, pageSize);
        return Ok(pagedResult.Data);
    }

    [HttpGet("{id}")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal,Auditee")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var capa = await db.CAPAs
            .Include(c => c.Actions)
                .ThenInclude(a => a.DoneBy)
            .Include(c => c.CloseOut)
                .ThenInclude(co => co!.VerifiedBy)
            .Include(c => c.Pic)
            .Include(c => c.Status)
            .Include(c => c.Finding!)
                .ThenInclude(f => f.Category!)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (capa is null) return NotFound(new { message = "CAPA tidak ditemukan"});

        if (User.IsInRole("Auditee"))
        {
            var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            if (capa.PicId != userId) return Forbid();
        }
        return Ok(MapToResponseDto(capa));
    }

    [HttpPost("finding/{findingId}")]
    [Authorize(Roles = "QualityManager,AuditorInternal")]
    public async Task<IActionResult> Create(Guid findingId, [FromBody] CreateCapaRequest req)
    {
        var finding = await db.Findings.FindAsync(findingId);
        if (finding is null) return NotFound(new { message = "Finding tidak ditemukan"});

        if (!req.Deadline.HasValue)
            return BadRequest(new { message = "Deadline wajib diisi" });

        if (!req.PicId.HasValue || req.PicId == Guid.Empty)
        {
            if (string.IsNullOrEmpty(req.PicName))
                return BadRequest(new { message = "PIC harus diisi dengan PicId atau PicName" });

            var user = await db.Users
                .FirstOrDefaultAsync(u => u.FullName == req.PicName);
            if (user is null)
                return BadRequest(new { message = "PIC tidak ditemukan berdasarkan nama" });

            req.PicId = user.Id;
        }

        var openStatus = await db.CapaStatuses
            .FirstOrDefaultAsync(s => s.Name == DefaultStatuses.Open && s.IsActive);

        if (openStatus == null)
            return BadRequest(new { message = "Status 'Open' tidak ditemukan" });
        
        var capa = new CAPA
        {
            Id = Guid.NewGuid(),
            FindingId = findingId,
            RootCause = req.RootCause,
            CorrectiveAction = req.CorrectiveAction,
            PreventiveAction = req.PreventiveAction,
            PicId = req.PicId.Value,
            Deadline = req.Deadline.Value,
            StatusId = openStatus.Id,
            CreatedAt = DateTime.UtcNow
        };

        db.CAPAs.Add(capa);
        finding.Status = FindingStatus.InProgress;
        await db.SaveChangesAsync();

        var createdCapa = await db.CAPAs
            .Include(c => c.Actions)
            .Include(c => c.Pic)
            .Include(c => c.Status)
            .Include(c => c.Finding!)
                .ThenInclude(f => f.Category!)
            .FirstOrDefaultAsync(c => c.Id == capa.Id);

        if (createdCapa is null)
            return StatusCode(500, new { message = "Gagal memuat ulang CAPA setelah dibuat" });
        return CreatedAtAction(nameof(GetById), new { id = capa.Id }, MapToResponseDto(createdCapa));
    }

    [HttpPut("{id}")]
    [Authorize(Roles = "QualityManager,AuditorInternal")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCapaRequestDto req)
    {
        var capa = await db.CAPAs.FindAsync(id);
        if (capa is null) return NotFound(new { message = "CAPA tidak ditemukan"});

        if (User.IsInRole("Auditee"))
        {
            var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            if (capa.PicId != userId) return Forbid();
        }

        if (!req.Deadline.HasValue)
            return BadRequest(new { message = "Deadline wajib diisi" });
        if (req.PicId.HasValue && req.PicId == Guid.Empty)
            return BadRequest(new { message = "PIC tidak boleh Guid kosong" });

        capa.RootCause = req.RootCause;
        capa.CorrectiveAction = req.CorrectiveAction;
        capa.PreventiveAction = req.PreventiveAction;
        capa.Deadline = req.Deadline.Value;
        if (req.PicId.HasValue)
            capa.PicId = req.PicId.Value;

        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPatch("{id}/status")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal,Auditee")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] Guid statusId)
    {
        var capa = await db.CAPAs
            .Include(c => c.Status)
            .Include(c => c.CloseOut)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (capa is null) 
            return NotFound(new { message = "CAPA tidak ditemukan"});
        if (User.IsInRole("Auditee"))
        {
            var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            if (capa.PicId != userId) return Forbid();
        }

        if (capa.Status!.IsTerminal && capa.CloseOut != null)
            return BadRequest(new { message = "CAPA yang sudah ditutup dan terverifikasi tidak dapat diubah statusnya" });

        // Validate new status exists and active
        var newStatus = await db.CapaStatuses.FindAsync(statusId);
        if (newStatus == null || !newStatus.IsActive)
            return BadRequest(new { message = "Status tidak valid" });

        if (User.IsInRole("Auditee") && newStatus.IsTerminal)
            return BadRequest(new { message = "Auditee tidak dapat mengubah status ke terminal. Gunakan CloseOut untuk menutup CAPA." });

        capa.StatusId = statusId;
        await db.SaveChangesAsync();

        return Ok(new { message = "Status CAPA berhasil diupdate" });
    }

    [HttpPost("{id}/actions")]
    [Authorize(Roles = "QualityManager,AuditorInternal")]
    public async Task<IActionResult> AddAction(Guid id, [FromBody] AddCapaActionRequest req)
    {
        var capa = await db.CAPAs
            .Include(c => c.Status)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (capa is null) return NotFound(new { message = "CAPA tidak ditemukan"});
        if (User.IsInRole("Auditee"))
        {
            var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            if (capa.PicId != userId) return Forbid();
        }
        if (!req.DoneById.HasValue || req.DoneById == Guid.Empty)
            return BadRequest(new { message = "DoneById harus diisi dan bukan Guid kosong" });

        if (User.IsInRole("Auditee"))
        {
            var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            if ( req.DoneById != userId)
                return BadRequest(new { message = "Auditee hanya dapat menambahkan action atas nama sendiri" });
        }

        var doneByUser = await db.Users.FindAsync(req.DoneById.Value);
        if (doneByUser == null || doneByUser.Status != UserStatus.Active)
            return BadRequest(new { message = "User yang ditugaskan tidak valid atau tidak aktif" });

        var action = new CAPAAction
        {
            Id = Guid.NewGuid(),
            CapaId = id,
            Description = req.Description,
            DoneById = req.DoneById.Value,
            DoneAt = DateTime.UtcNow
        };

        db.CAPAActions.Add(action);
        if (!capa.Status!.IsTerminal)
        {
            var inProgressStatus = await db.CapaStatuses
                .FirstOrDefaultAsync(s => s.Name == DefaultStatuses.InProgress);
            if (inProgressStatus != null)
                capa.StatusId = inProgressStatus.Id;
        }
        await db.SaveChangesAsync();

        var doneBy = await db.Users.FindAsync(req.DoneById.Value);
        var response = new CAPAActionResponseDto
        {
            Id = action.Id,
            CapaId = action.CapaId,
            Description = action.Description,
            DoneById = action.DoneById,
            DoneByName = doneBy?.FullName,
            DoneAt = action.DoneAt,
            DoneAtFormatted = DateHelper.FormatDateTime(action.DoneAt)
        };
        return Ok(response);
    }

    [HttpPost("{id}/closeout")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal")]
    public async Task<IActionResult> CloseOut(Guid id, [FromBody] CloseOutVerificationRequest req)
    {
        var capa = await db.CAPAs.FirstOrDefaultAsync(c => c.Id == id);

        if (capa is null) return NotFound(new { message = "CAPA tidak ditemukan"});
        if (User.IsInRole("Auditee"))
        {
            var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            if (capa.PicId != userId) return Forbid();
        }
        if (capa.PicId == req.VerifiedById)
            return BadRequest(new { message = "PIC tidak boleh memverifikasi CAPA sendiri" });

        var existingCloseOut = await db.CloseOutVerifications
            .AnyAsync(co => co.CapaId == id);

        if (existingCloseOut)
            return BadRequest(new { message = "Capa sudah memiliki verifikasi CloseOut" });

        if (!req.IsEffective.HasValue)
            return BadRequest(new { message = "IsEffective wajib diisi" });
        if (!req.VerifiedById.HasValue || req.VerifiedById == Guid.Empty)
            return BadRequest(new { message = "VerifiedById harus diisi dan bukan Guid kosong" });

        var verification = new CloseOutVerification
        {
            Id = Guid.NewGuid(),
            CapaId = id,
            IsEffective = req.IsEffective.Value,
            VerificationNotes = req.VerificationNotes,
            VerifiedById = req.VerifiedById.Value,
            VerifiedAt = DateTime.UtcNow
        };

        using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            db.CloseOutVerifications.Add(verification);

            var closedStatus = await db.CapaStatuses
                .FirstOrDefaultAsync(s => s.IsTerminal == true && s.IsActive);

            if (closedStatus == null)
            {
                await transaction.RollbackAsync();
                return BadRequest(new { message = "Status closed tidak ditemukan" });
            }

            capa.StatusId = closedStatus.Id;
            capa.ClosedAt = DateTime.UtcNow;

            await db.Findings
                .Where(f => f.Id == capa.FindingId)
                .ExecuteUpdateAsync(f => f.SetProperty(f => f.Status, FindingStatus.Closed));

            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }

        var verifiedBy = await db.Users.FindAsync(req.VerifiedById.Value);
        var response = new CloseOutResponseDto
        {
            Id = verification.Id,
            CapaId = verification.CapaId,
            IsEffective = verification.IsEffective,
            VerificationNotes = verification.VerificationNotes,
            VerifiedById = verification.VerifiedById,
            VerifiedByName = verifiedBy?.FullName,
            VerifiedAt = verification.VerifiedAt,
            VerifiedAtFormatted = DateHelper.FormatDateTime(verification.VerifiedAt)
        };
        return Ok(response);
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin,QualityManager")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var capa = await db.CAPAs.FindAsync(id);
        if (capa is null) return NotFound(new { message = "CAPA tidak ditemukan"});
        db.CAPAs.Remove(capa);
        await db.SaveChangesAsync();
        return NoContent();
    }

    private CAPAResponseDto MapToResponseDto(CAPA capa)
    {
        var dto = new CAPAResponseDto
        {
            Id = capa.Id,
            FindingId = capa.FindingId,
            FindingTitle = capa.Finding != null
                ? (string.IsNullOrEmpty(capa.Finding.ClauseRef) ? capa.Finding.Title : $"{capa.Finding.ClauseRef} - {capa.Finding.Title}")
                    : string.Empty,
            FindingCategory = capa.Finding?.Category?.Name ?? string.Empty,
            RootCause = capa.RootCause,
            CorrectiveAction = capa.CorrectiveAction,
            PreventiveAction = capa.PreventiveAction,
            Deadline = capa.Deadline,
            StatusId = capa.StatusId,
            StatusName = capa.Status?.Name ?? string.Empty,
            PicId = capa.PicId,
            PicName = capa.Pic?.FullName,
            CreatedAt = capa.CreatedAt,
            ClosedAt = capa.ClosedAt,
            Actions = capa.Actions.Select(a => new CAPAActionResponseDto
            {
                Id = a.Id,
                CapaId = a.CapaId,
                Description = a.Description,
                DoneById = a.DoneById,
                DoneByName = a.DoneBy?.FullName,
                DoneAt = a.DoneAt
            }).ToList(),
            CloseOut = capa.CloseOut == null ? null : new CloseOutResponseDto
            {
                Id = capa.CloseOut.Id,
                CapaId = capa.CloseOut.CapaId,
                IsEffective = capa.CloseOut.IsEffective,
                VerificationNotes = capa.CloseOut.VerificationNotes,
                VerifiedById = capa.CloseOut.VerifiedById,
                VerifiedByName = capa.CloseOut.VerifiedBy?.FullName,
                VerifiedAt = capa.CloseOut.VerifiedAt
            }
        };

        FillFormatted(dto);
        return dto;
    }

    // Melengkapi field tanggal human-readable (contoh: "21 August 2026").
    // Dipisah dari projection LINQ supaya tidak perlu diterjemahkan oleh EF Core.
    private static void FillFormatted(CAPAResponseDto dto)
    {
        dto.DeadlineFormatted = DateHelper.FormatDate(dto.Deadline);
        dto.CreatedAtFormatted = DateHelper.FormatDateTime(dto.CreatedAt);
        dto.ClosedAtFormatted = DateHelper.FormatDateTime(dto.ClosedAt);
        dto.UpdatedAtFormatted = DateHelper.FormatDateTime(dto.UpdatedAt);

        foreach (var action in dto.Actions)
            action.DoneAtFormatted = DateHelper.FormatDateTime(action.DoneAt);

        if (dto.CloseOut is not null)
            dto.CloseOut.VerifiedAtFormatted = DateHelper.FormatDateTime(dto.CloseOut.VerifiedAt);
    }
}
