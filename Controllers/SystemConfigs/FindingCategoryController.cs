using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Data;
using QualiTrack.DTOs.SystemConfigs;
using QualiTrack.Helpers;
using QualiTrack.Models;

namespace QualiTrack.Controllers.SystemConfigs;

[ApiController]
[Route("api/system-config/finding-categories")]
[Authorize]
public class FindingCategoryController(AppDbContext db) : ControllerBase
{
    private readonly AppDbContext _db = db;

    [HttpGet]
    [Authorize(Roles = "Admin, QualityManager, AuditorInternal, Auditee")]
    public async Task<IActionResult> GetFindingCategories(
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var categories = await _db.FindingCategories
            .Where(c => c.IsActive)
            .AsNoTracking()
            .OrderBy(c => c.Severity)
            .ThenBy(c => c.Id)
            .Select(c => new FindingCategoryResponseDto
            {
                Id = c.Id,
                Name = c.Name,
                Description = c.Description,
                HexaCode = c.HexaCode,
                Severity = c.Severity,
                RequiresImmediateAction = c.RequiresImmediateAction,
                IsActive = c.IsActive,
                UsageCount = c.Findings.Count,
                CreatedAt = c.CreatedAt
            })
            .ToPagedResultAsync(pageNumber, pageSize);

        foreach (var category in categories.Data)
            category.CreatedAtFormatted = DateHelper.FormatDateTime(category.CreatedAt);

        Response.SetPaginationHeaders(categories, pageNumber, pageSize);
        return Ok(categories.Data);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CreateFindingCategory([FromBody] CreateFindingCategoryDto dto)
    {
        var exists = await _db.FindingCategories
            .AnyAsync(c => c.Name.ToLower() == dto.Name.ToLower());

        if (exists)
            return BadRequest(new { message = "Kategori finding dengan nama yang sama sudah ada" });

        var category = new FindingCategory
        {
            Name = dto.Name,
            Description = dto.Description,
            HexaCode = dto.HexaCode,
            Severity = dto.Severity,
            RequiresImmediateAction = dto.RequiresImmediateAction,
            CreatedAt = DateTime.UtcNow
        };

        _db.FindingCategories.Add(category);
        await _db.SaveChangesAsync();

        var response = new FindingCategoryResponseDto
        {
            Id = category.Id,
            Name = category.Name,
            Description = category.Description,
            HexaCode = category.HexaCode,
            Severity = category.Severity,
            RequiresImmediateAction = category.RequiresImmediateAction,
            IsActive = category.IsActive,
            UsageCount = 0,
            CreatedAt = category.CreatedAt,
            CreatedAtFormatted = DateHelper.FormatDateTime(category.CreatedAt)
        };

        return CreatedAtAction(nameof(GetFindingCategories), new { id = category.Id }, response);
    }

    [HttpPut("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateFindingCategory(Guid id, [FromBody] UpdateFindingCategoryDto dto)
    {
        var category = await _db.FindingCategories.FindAsync(id);

        if (category is null)
            return NotFound(new { message = "Kategori finding tidak ditemukan" });

        var duplicate = await _db.FindingCategories
            .AnyAsync(c => c.Id != id && c.Name.ToLower() == dto.Name.ToLower());

        if (duplicate)
            return BadRequest(new { message = "Kategori finding dengan nama yang sama sudah ada" });

        category.Name = dto.Name;
        category.Description = dto.Description;
        category.HexaCode = dto.HexaCode;
        category.Severity = dto.Severity;
        category.RequiresImmediateAction = dto.RequiresImmediateAction;

        await _db.SaveChangesAsync();

        var response = new FindingCategoryResponseDto
        {
            Id = category.Id,
            Name = category.Name,
            Description = category.Description,
            HexaCode = category.HexaCode,
            Severity = category.Severity,
            RequiresImmediateAction = category.RequiresImmediateAction,
            IsActive = category.IsActive,
            UsageCount = await _db.Findings.CountAsync(f => f.CategoryId == id),
            CreatedAt = category.CreatedAt,
            CreatedAtFormatted = DateHelper.FormatDateTime(category.CreatedAt)
        };

        return Ok(response);
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteFindingCategory(Guid id)
    {
        var category = await _db.FindingCategories
            .Include(c => c.Findings)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (category is null)
            return NotFound(new { message = "Kategori finding tidak ditemukan" });

        if (category.Findings.Any())
            return Conflict(new
            {
                message = "Kategori finding tidak dapat dihapus karena masih digunakan oleh finding",
                usageCount = category.Findings.Count
            });

        _db.FindingCategories.Remove(category);
        await _db.SaveChangesAsync();

        return Ok(new { message = "Kategori finding berhasil dihapus" });
    }
}
