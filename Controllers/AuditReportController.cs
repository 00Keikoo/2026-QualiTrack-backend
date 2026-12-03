using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using QualiTrack.Data;
using QualiTrack.DTOs;
using QualiTrack.Helpers;
using QualiTrack.Models;
using QualiTrack.Services;
using QualiTrack.Constants;
using System.Collections.Concurrent;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/audit-reports")]
[Authorize]
public class AuditReportController(
    AppDbContext db,
    PdfReportService pdfService,
    ILogger<AuditReportController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? standard,
        [FromQuery] string? department,
        [FromQuery] int? year,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var query = db.AuditSessions
            .AsNoTracking()
            .Where(s => s.Status == AuditSessionStatus.Completed);

        // Filter di IQueryable
        if (!string.IsNullOrEmpty(standard))
            query = query.Where(s => s.Schedule.AuditPlan.Standard.ToLower() == standard.ToLower());

        if (!string.IsNullOrEmpty(department))
            query = query.Where(s => s.Schedule.Department.ToLower() == department.ToLower());

        if (year.HasValue)
            query = query.Where(s => s.Schedule.AuditPlan.Year == year.Value);

        var paginationRequested = pageNumber.HasValue || pageSize.HasValue;
        if (paginationRequested && (pageNumber.GetValueOrDefault(1) < 1 || pageSize.GetValueOrDefault(10) is < 1 or > 100))
            return BadRequest(new { message = "pageNumber harus >= 1 dan pageSize harus antara 1 dan 100." });

        var totalCount = paginationRequested ? await query.CountAsync() : 0;

        IQueryable<AuditSession> sessionsQuery = query
            .AsSplitQuery()
            .Include(s => s.Schedule)
                .ThenInclude(sch => sch.AuditPlan)
            .Include(s => s.Schedule)
                .ThenInclude(sch => sch.Auditor)
            .Include(s => s.Summary)
            .Include(s => s.Findings)
                .ThenInclude(f => f.Category!)
            .Include(s => s.Findings)
                .ThenInclude(f => f.Capa)
                    .ThenInclude(c => c!.Status)
            .OrderByDescending(s => s.CompletedAt)
            .ThenBy(s => s.Id);

        if (paginationRequested)
            sessionsQuery = sessionsQuery.Skip(checked((pageNumber.GetValueOrDefault(1) - 1) * pageSize.GetValueOrDefault(10))).Take(pageSize.GetValueOrDefault(10));

        var sessions = await sessionsQuery.ToListAsync();

        var result = new List<AuditReportListItemDto>();

        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        var metadataResults = new ConcurrentDictionary<Guid, PdfReportMetadata>();

        await Parallel.ForEachAsync(sessions, parallelOptions, async (s, ct) =>
        {
            try
            {
                var metadata = await pdfService.GetOrGeneratePdfMetadata(s.Id, s);
                metadataResults.TryAdd(s.Id, metadata);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to generate PDF metadata for session {SessionId}", s.Id);
            }
        });

        foreach (var s in sessions)
        {
            var item = new AuditReportListItemDto
            {
                AuditPlanId = s.Schedule.AuditPlanId,
                AuditPlanTitle = s.Schedule.AuditPlan.Title,
                Standard = s.Schedule.AuditPlan.Standard,
                Priority = s.Schedule.AuditPlan.Priority,
                ScheduleId = s.ScheduleId,
                Department = s.Schedule.Department,
                AuditorName = s.Schedule.Auditor?.FullName ?? s.Schedule.AuditorName,
                ScheduledDate = s.Schedule.ScheduledDate,
                ScheduledDateFormatted = DateHelper.FormatDate(s.Schedule.ScheduledDate),
                SessionId = s.Id,
                CompletedAt = s.CompletedAt,
                CompletedAtFormatted = DateHelper.FormatDateTime(s.CompletedAt),
                SummaryContent = s.Summary?.Content,
                TotalFindings = s.Findings.Count,
                TotalMajorNC = s.Findings.Count(f => f.Category?.Name == DefaultCategories.Major),
                TotalMinorNC = s.Findings.Count(f => f.Category?.Name == DefaultCategories.Minor),
                TotalCAPAs = s.Findings.Count(f => f.Capa != null),
                ClosedCAPAs = s.Findings.Count(f => f.Capa != null && f.Capa.Status?.IsTerminal == true)
            };

            if (metadataResults.TryGetValue(s.Id, out var metadata))
            {
                item.PageCount = metadata.PageCount;
                item.FileSizeBytes = metadata.FileSizeBytes;
                item.FileSizeFormatted = metadata.FileSizeFormatted;
            }
            else
            {
                item.PageCount = null;
                item.FileSizeBytes = null;
                item.FileSizeFormatted = null;
            }

            result.Add(item);
        }

        result = result.OrderByDescending(r => r.CompletedAt).ToList();

        if (paginationRequested)
        {
            var number = pageNumber.GetValueOrDefault(1);
            var size = pageSize.GetValueOrDefault(10);

            Response.Headers["X-Total-Count"] = totalCount.ToString();
            Response.Headers["X-Total-Pages"] = ((int)Math.Ceiling(totalCount / (double)size)).ToString();
            Response.Headers["X-Current-Page"] = number.ToString();
            Response.Headers["X-Page-Size"] = size.ToString();
        }

        return Ok(new { message = "Data laporan audit berhasil diambil", total = paginationRequested ? totalCount : result.Count, data = result });
    }

    [HttpGet("{sessionId}")]
    public async Task<IActionResult> GetDetail(Guid sessionId)
    {
        var session = await db.AuditSessions
            .Where(s => s.Id == sessionId)
            .Include(s => s.Schedule).ThenInclude(sch => sch.AuditPlan)
            .Include(s => s.Schedule).ThenInclude(sch => sch.Auditor)
            .Include(s => s.Summary)
            .Include(s => s.Findings).ThenInclude(f => f.Category)
            .Include(s => s.Findings).ThenInclude(f => f.Capa).ThenInclude(c => c!.Pic)
            .Include(s => s.Findings).ThenInclude(f => f.Capa).ThenInclude(c => c!.Status)
            .FirstOrDefaultAsync();

        if (session is null)
            return NotFound(new { message = "Session tidak ditemukan" });

        var result = new AuditReportDetailDto
        {
            AuditPlanId = session.Schedule.AuditPlanId,
            AuditPlanTitle = session.Schedule.AuditPlan.Title,
            Standard = session.Schedule.AuditPlan.Standard,
            Description = session.Schedule.AuditPlan.Description,
            Priority = session.Schedule.AuditPlan.Priority,
            Year = session.Schedule.AuditPlan.Year,
            ScheduleId = session.ScheduleId,
            Department = session.Schedule.Department,
            AuditorName = session.Schedule.Auditor?.FullName ?? session.Schedule.AuditorName,
            ScheduledDate = session.Schedule.ScheduledDate,
            ScheduledDateFormatted = DateHelper.FormatDate(session.Schedule.ScheduledDate),
            SessionId = session.Id,
            StartedAt = session.StartedAt,
            StartedAtFormatted = DateHelper.FormatDateTime(session.StartedAt),
            CompletedAt = session.CompletedAt,
            CompletedAtFormatted = DateHelper.FormatDateTime(session.CompletedAt),
            SummaryContent = session.Summary?.Content,
            Findings = session.Findings.Select(f => new FindingReportDto
            {
                Id = f.Id,
                Title = f.Title,
                Category = f.Category?.Name ?? string.Empty,
                Description = f.Description,
                ClauseRef = f.ClauseRef,
                Status = f.Status!.ToString(),
                FoundAt = f.FoundAt,
                FoundAtFormatted = DateHelper.FormatDate(f.FoundAt),
                Capa = f.Capa == null ? null : new CapaReportDto
                {
                    Id = f.Capa.Id,
                    RootCause = f.Capa.RootCause,
                    CorrectiveAction = f.Capa.CorrectiveAction,
                    PreventiveAction = f.Capa.PreventiveAction,
                    PicName = f.Capa.Pic?.FullName ?? string.Empty,
                    Deadline = f.Capa.Deadline.ToString("yyyy-MM-dd"),
                    DeadlineFormatted = DateHelper.FormatDate(f.Capa.Deadline),
                    Status = f.Capa.Status?.Name ?? string.Empty
                }
            }).ToList()
        };

        return Ok(new { message = "Detail laporan audit berhasil diambil", data = result });
    }
}
