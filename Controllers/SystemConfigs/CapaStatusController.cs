using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Data;
using QualiTrack.DTOs.SystemConfigs;
using QualiTrack.Helpers;
using QualiTrack.Models;
using QualiTrack.Constants;

namespace QualiTrack.Controllers.SystemConfigs;

[ApiController]
[Route("api/system-config/capa-statuses")]
[Authorize]

public class CapaStatusController(AppDbContext db) : ControllerBase
{
    private readonly AppDbContext _db = db;

    [HttpGet]
    [Authorize(Roles = "Admin, QualityManager, AuditorInternal, Auditee")]
    public async Task<IActionResult> GetCapaStatuses(
        [FromQuery] bool includeInactive = false,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var showAll = includeInactive && User.IsInRole(UserRoles.Admin);

        var query = _db.CapaStatuses
            .AsNoTracking()
            .AsQueryable();

        if (!showAll)
        {
            query = query.Where(s => s.IsActive);
        }

        var statuses = await query
            .OrderBy(s => s.OrderIndex)
            .ThenBy(s => s.Id)
            .Select(s => new CapaStatusResponseDto
            {
                Id = s.Id,
                Name = s.Name,
                Description = s.Description,
                HexaCode = s.HexaCode,
                OrderIndex = s.OrderIndex,
                IsTerminal = s.IsTerminal,
                IsActive = s.IsActive,
                UsageCount = s.Capas.Count,
                CreatedAt = s.CreatedAt
            })
            .ToPagedResultAsync(pageNumber, pageSize);

        foreach (var status in statuses.Data)
            status.CreatedAtFormatted = DateHelper.FormatDateTime(status.CreatedAt);

        Response.SetPaginationHeaders(statuses, pageNumber, pageSize);
        return Ok(statuses.Data);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CreateCapaStatus([FromBody] CreateCapaStatusDto dto)
    {
        var exists = await _db.CapaStatuses
            .AnyAsync(s => s.Name.ToLower() == dto.Name.ToLower());

        if (exists)
            return BadRequest(new { message = "Status CAPA dengan nama yang sama sudah ada" });

        var orderExists = await _db.CapaStatuses
            .AnyAsync(s => s.OrderIndex == dto.OrderIndex);

        if (orderExists)
            return BadRequest(new { message = "Order index sudah digunakan oleh status lain" });

        var status = new CapaStatus
        {
            Name = dto.Name,
            Description = dto.Description,
            HexaCode = dto.HexaCode,
            OrderIndex = dto.OrderIndex,
            IsTerminal = dto.IsTerminal,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        _db.CapaStatuses.Add(status);
        await _db.SaveChangesAsync();

        var response = new CapaStatusResponseDto
        {
            Id = status.Id,
            Name = status.Name,
            Description = status.Description,
            HexaCode = status.HexaCode,
            OrderIndex = status.OrderIndex,
            IsTerminal = status.IsTerminal,
            IsActive = status.IsActive,
            UsageCount = 0,
            CreatedAt = status.CreatedAt,
            CreatedAtFormatted = DateHelper.FormatDateTime(status.CreatedAt)
        };

        return CreatedAtAction(nameof(GetCapaStatuses), new { id = status.Id }, response);
    }

    [HttpPut("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateCapaStatus(Guid id, [FromBody] UpdateCapaStatusDto dto)
    {
        var status = await _db.CapaStatuses.FindAsync(id);

        if (status is null)
            return NotFound(new { message = "Status CAPA tidak ditemukan" });

        var duplicate = await _db.CapaStatuses
            .AnyAsync(s => s.Id != id && s.Name.ToLower() == dto.Name.ToLower());

        if (duplicate)
            return BadRequest(new { message = "Status CAPA dengan nama yang sama sudah ada" });

        var orderExists = await _db.CapaStatuses
            .AnyAsync(s => s.Id != id && s.OrderIndex == dto.OrderIndex);

        if (orderExists)
            return BadRequest(new { message = "Order index sudah digunakan oleh status lain" });

        status.Name = dto.Name;
        status.Description = dto.Description;
        status.HexaCode = dto.HexaCode;
        status.OrderIndex = dto.OrderIndex;
        status.IsTerminal = dto.IsTerminal;

        await _db.SaveChangesAsync();

        var response = new CapaStatusResponseDto
        {
            Id = status.Id,
            Name = status.Name,
            Description = status.Description,
            HexaCode = status.HexaCode,
            OrderIndex = status.OrderIndex,
            IsTerminal = status.IsTerminal,
            IsActive = status.IsActive,
            UsageCount = await _db.CAPAs.CountAsync(c => c.StatusId == id),
            CreatedAt = status.CreatedAt,
            CreatedAtFormatted = DateHelper.FormatDateTime(status.CreatedAt)
        };
        return Ok(response);
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteCapaStatus(Guid id)
    {
        var status = await _db.CapaStatuses
            .Include(s => s.Capas)
            .FirstOrDefaultAsync(s => s.Id == id);

        if (status is null)
            return NotFound(new { message = "Status CAPA tidak ditemukan" });

        if (status.Capas.Any())
            return Conflict(new
            {
                message = "Status CAPA tidak dapat dihapus karena masih digunakan",
                usageCount = status.Capas.Count
            });

        _db.CapaStatuses.Remove(status);
        await _db.SaveChangesAsync();

        return Ok(new { message = "Status CAPA berhasil dihapus" });
    }
}
