using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Data;
using QualiTrack.DTOs;
using QualiTrack.Filters;
using QualiTrack.Helpers;
using QualiTrack.Models;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/checklists")]
[Authorize]
[ValidateModelAttribute]
public class ChecklistController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal")]
    public async Task<IActionResult> GetAll(
        [FromQuery] Guid? isoStandardId,
        [FromQuery] Guid? departmentId,
        [FromQuery] bool? isSystemTemplate,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var query = db.Checklists
            .AsNoTracking()
            .Include(c => c.IsoStandard)
            .Include(c => c.DepartmentNavigation)
            .Include(c => c.Items)
            .AsQueryable();

        if (isoStandardId.HasValue)
            query = query.Where(c => c.IsoStandardId == isoStandardId.Value);

        if (departmentId.HasValue)
            query = query.Where(c => c.DepartmentId == departmentId.Value);

        if (isSystemTemplate.HasValue)
            query = query.Where(c => c.IsSystemTemplate == isSystemTemplate.Value);

        var pagedResult = await query
            .OrderBy(c => c.Title)
            .ThenBy(c => c.Id)
            .Select(c => new ChecklistTemplateListDto
            {
                Id = c.Id,
                Title = c.Title,
                IsoStandardId = c.IsoStandardId,
                IsoStandardName = c.IsoStandard != null ? c.IsoStandard.Name : c.Standard,
                DepartmentId = c.DepartmentId,
                DepartmentName = c.DepartmentNavigation != null ? c.DepartmentNavigation.Name : c.Department,
                IsSystemTemplate = c.IsSystemTemplate,
                ItemCount = c.Items.Count,
                CreatedAt = c.CreatedAt
            })
            .ToPagedResultAsync(pageNumber, pageSize);

        foreach (var template in pagedResult.Data)
            template.CreatedAtFormatted = DateHelper.FormatDateTime(template.CreatedAt);

        Response.SetPaginationHeaders(pagedResult, pageNumber, pageSize);
        return Ok(pagedResult.Data);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var template = await db.Checklists
            .AsNoTracking()
            .Include(c => c.IsoStandard)
            .Include(c => c.DepartmentNavigation)
            .Include(c => c.Items)
            .Where(c => c.Id == id)
            .Select(c => new ChecklistTemplateDetailDto
            {
                Id = c.Id,
                Title = c.Title,
                IsoStandardId = c.IsoStandardId,
                IsoStandardName = c.IsoStandard != null ? c.IsoStandard.Name : c.Standard,
                DepartmentId = c.DepartmentId,
                DepartmentName = c.DepartmentNavigation != null ? c.DepartmentNavigation.Name : c.Department,
                IsSystemTemplate = c.IsSystemTemplate,
                Items = c.Items.OrderBy(i => i.OrderIndex).Select(i => new ChecklistItemDto
                {
                    Id = i.Id,
                    Question = i.Question,
                    Description = i.Description,
                    ClauseRef = i.ClauseRef,
                    OrderIndex = i.OrderIndex
                }).ToList(),
                CreatedAt = c.CreatedAt
            })
            .FirstOrDefaultAsync();

        if (template is null)
            return NotFound(new { message = "Checklist template tidak ditemukan" });

        template.CreatedAtFormatted = DateHelper.FormatDateTime(template.CreatedAt);

        return Ok(template);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create([FromBody] CreateChecklistTemplateDto dto)
    {
        var isoStandardExists = await db.IsoStandards
            .AnyAsync(iso => iso.Id == dto.IsoStandardId && iso.IsActive);

        if (!isoStandardExists)
            return BadRequest(new { message = "ISO Standard tidak ditemukan atau tidak aktif" });

        var departmentExists = await db.Departments
            .AnyAsync(d => d.Id == dto.DepartmentId && d.IsActive);

        if (!departmentExists)
            return BadRequest(new { message = "Department tidak ditemukan atau tidak aktif" });

        using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            var isoStandard = await db.IsoStandards.FindAsync(dto.IsoStandardId);
            var department = await db.Departments.FindAsync(dto.DepartmentId);

            var checklist = new Checklist
            {
                Title = dto.Title.Trim(),
                IsoStandardId = dto.IsoStandardId,
                Standard = isoStandard!.Code,
                DepartmentId = dto.DepartmentId,
                Department = department!.Name,
                IsSystemTemplate = false,
                CreatedAt = DateTime.UtcNow
            };

            db.Checklists.Add(checklist);
            await db.SaveChangesAsync();

            if (dto.Items.Count > 0)
            {
                for (var i = 0; i < dto.Items.Count; i++)
                {
                    var itemDto = dto.Items[i];
                    var item = new ChecklistItem
                    {
                        ChecklistId = checklist.Id,
                        Question = itemDto.Question.Trim(),
                        Description = string.IsNullOrWhiteSpace(itemDto.Description)
                            ? null 
                            : itemDto.Description.Trim(),
                        ClauseRef = itemDto.ClauseRef.Trim(),
                        OrderIndex = i + 1
                    };
                    db.ChecklistItems.Add(item);
                }
                await db.SaveChangesAsync();
            }

            await transaction.CommitAsync();

            return CreatedAtAction(
                nameof(GetById),
                new { id = checklist.Id },
                new { id = checklist.Id, message = "Checklist template berhasil dibuat" }
            );
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateChecklistDto dto)
    {
        var checklist = await db.Checklists
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (checklist is null)
            return NotFound(new { message = "Checklist template tidak ditemukan" });

        if (checklist.IsSystemTemplate)
            return BadRequest(new { message = "Template sistem tidak dapat diubah" });

        if (dto.Items.Count == 0)
            return BadRequest(new { message = "Template harus memiliki minimal 1 item" });

        var keptIds = dto.Items
            .Where(i => i.Id.HasValue)
            .Select(i => i.Id!.Value)
            .ToHashSet();
        var removedItems = checklist.Items
            .Where(i => !keptIds.Contains(i.Id))
            .ToList();

        if (removedItems.Count > 0)
        {
            var removedIds = removedItems.Select(i => i.Id).ToList();
            var usedInAudit = await db.AuditResponses
                .AnyAsync(r => removedIds.Contains(r.ChecklistItemId));

            var usedInFinding = await db.Findings
                .AnyAsync(f => f.ChecklistItemId.HasValue && removedIds.Contains(f.ChecklistItemId.Value));

            if (usedInAudit || usedInFinding)
            {
                var usedQuestions = removedItems.Select(i => $"\"{i.Question}\"");
                return BadRequest(new
                {
                    message = $"Item berikut sudah digunakan dalam audit dan tidak dapat dihapus:{string.Join(", ", usedQuestions)}"
                });
            }
            db.ChecklistItems.RemoveRange(removedItems);
        }

        checklist.Title = dto.Title.Trim();
        checklist.Standard = dto.Standard.Trim();
        checklist.Department = dto.Department.Trim();

        if (dto.IsoStandardId.HasValue)
        {
            var isoExists = await db.IsoStandards
                .AnyAsync(iso => iso.Id == dto.IsoStandardId && iso.IsActive);
            if (!isoExists)
                return BadRequest(new { message = "ISO Standard tidak valid "});

            checklist.IsoStandardId = dto.IsoStandardId;
            var iso = await db.IsoStandards.FindAsync(dto.IsoStandardId);
            checklist.Standard = iso!.Code;
        }

        if (dto.DepartmentId.HasValue)
        {
            var deptExists = await db.Departments
                .AnyAsync(d => d.Id == dto.DepartmentId && d.IsActive);
            if (!deptExists)
                return BadRequest(new { message = "Department tidak valid" });

            checklist.DepartmentId = dto.DepartmentId;
            var dept = await db.Departments.FindAsync(dto.DepartmentId);
            checklist.Department = dept!.Name;
        }

        for (var index = 0; index < dto.Items.Count; index++)
        {
            var itemDto = dto.Items[index];
            var existing = itemDto.Id.HasValue
                ? checklist.Items.FirstOrDefault(i => i.Id == itemDto.Id.Value)
                : null;

            if (itemDto.Id.HasValue && existing is null)
                return BadRequest(new { message = $"Item {itemDto.Id} bukan bagian dari checklist ini" });

            if (existing is null)
            {
                db.ChecklistItems.Add(new ChecklistItem
                {
                    ChecklistId = checklist.Id,
                    Question = itemDto.Question.Trim(),
                    Description = string.IsNullOrWhiteSpace(itemDto.Description)
                      ? null
                      : itemDto.Description.Trim(),
                    ClauseRef = itemDto.ClauseRef.Trim(),
                    OrderIndex = index + 1
                });
            }
            else
            {
                existing.Question = itemDto.Question.Trim();
                existing.Description = string.IsNullOrWhiteSpace(itemDto.Description)
                    ? null
                    : itemDto.Description.Trim();
                existing.ClauseRef = itemDto.ClauseRef.Trim();
                existing.OrderIndex = index + 1;
            }
        }

        await db.SaveChangesAsync();
        return await GetById(id);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var checklist = await db.Checklists.FindAsync(id);
        if (checklist is null)
            return NotFound(new { message = "Checklist template tidak ditemukan" });

        if (checklist.IsSystemTemplate)
            return BadRequest(new { message = "Template sistem tidak dapat dihapus" });

        db.Checklists.Remove(checklist);
        await db.SaveChangesAsync();

        return Ok(new { message = "Checklist template berhasil dihapus" });
    }

    [HttpGet("{id:guid}/items")]
    public async Task<IActionResult> GetItems(
        Guid id,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var checklist = await db.Checklists
            .AsNoTracking()
            .Select(c => new { c.Id, c.Title, c.IsSystemTemplate })
            .FirstOrDefaultAsync(c => c.Id == id);

        if (checklist is null)
            return NotFound(new { message = "Checklist template tidak ditemukan" });

        var items = await db.ChecklistItems
            .AsNoTracking()
            .Where(i => i.ChecklistId == id)
            .OrderBy(i => i.OrderIndex)
            .ThenBy(i => i.Id)
            .Select(i => new { i.Id, i.Question, i.Description, i.ClauseRef, i.OrderIndex })
            .ToPagedResultAsync(pageNumber, pageSize);

        Response.SetPaginationHeaders(items, pageNumber, pageSize);
        return Ok(new
        {
            checklistId = checklist.Id,
            title = checklist.Title,
            isSystemTemplate = checklist.IsSystemTemplate,
            totalItems = items.TotalCount,
            items = items.Data
        });
    }
}
