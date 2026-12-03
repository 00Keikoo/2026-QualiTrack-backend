using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using QualiTrack.Constants;
using QualiTrack.Data;
using QualiTrack.Models;
using QualiTrack.Helpers;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/dashboard")]
[Authorize]
public class DashboardController(AppDbContext db, IMemoryCache cache) : ControllerBase
{
    [HttpGet("summary")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal,Auditee")]
    public async Task<IActionResult> GetSummary([FromQuery] int? year)
    {
        var targetYear = year ?? DateTime.UtcNow.Year;
        var cacheKey = $"dashboard_summary_{targetYear}";
        var result = await cache.GetOrCreateAsync(cacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            var today = DateHelper.TodayWib();

            var activeAudit = await db.AuditSessions
                .CountAsync(s => s.Status == AuditSessionStatus.InProgress
                    && (!year.HasValue || s.Schedule.AuditPlan.Year == year.Value));

            var totalCapa = await db.CAPAs.CountAsync();

            var capaOpen = await db.CAPAs
                .CountAsync(c => c.Status != null && !c.Status.IsTerminal);

            var capaOverdue = await db.CAPAs
                .CountAsync(c => c.Deadline < today && c.Status != null && !c.Status.IsTerminal);

            return new
            {
                activeAudit,
                totalCapa,
                capaOpen,
                capaOverdue
            };
        });

        return Ok(result);
    }

    [HttpGet("compliance-score")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal,Auditee")]
    public async Task<IActionResult> GetComplianceScore([FromQuery] int? year)
    {
        var targetYear = year ?? DateTime.UtcNow.Year;
        if (targetYear is < 1 or >= 9999)
            return BadRequest(new { message = "Tahun tidak valid" });
        var yearStart = new DateTime(targetYear, 1, 1);
        var yearEnd = yearStart.AddYears(1);
        var cacheKey = $"compliance_score_{targetYear}";

        if (!cache.TryGetValue(cacheKey, out object? cachedResult))
        {
            // Optimized: Projection instead of Include, computed in database
            var sessions = await db.AuditSessions
                .AsNoTracking()
                .Where(s => s.Status == AuditSessionStatus.Completed
                         && s.Schedule.ScheduledDate >= yearStart
                         && s.Schedule.ScheduledDate < yearEnd)
                .Select(s => new
                {
                    Department = s.Schedule.Department,
                    Month = s.Schedule.ScheduledDate.Month,
                    TotalResponses = s.Responses.Count,
                    ConformResponses = s.Responses.Count(r => r.Answer == ResponseAnswer.Conform)
                })
                .ToListAsync();

            if (!sessions.Any())
                return Ok(new { message = "Belum ada audit yang selesai", data = new List<object>() });

            var scorePerDepartment = sessions
                .Where(s => s.TotalResponses > 0)
                .GroupBy(s => s.Department)
                .Select(g =>
                {
                    var totalResponses = g.Sum(s => s.TotalResponses);
                    var conformResponses = g.Sum(s => s.ConformResponses);

                    var score = totalResponses > 0
                        ? Math.Round((double)conformResponses / totalResponses * 100, 1)
                        : 0;

                    var monthlyBreakdown = g
                        .GroupBy(s => s.Month)
                        .Select(mg => new
                        {
                            month = mg.Key,
                            score = mg.Sum(s => s.TotalResponses) > 0
                                ? Math.Round((double)mg.Sum(s => s.ConformResponses) / mg.Sum(s => s.TotalResponses) * 100, 1)
                                : 0,
                            totalResponses = mg.Sum(s => s.TotalResponses),
                            conformResponses = mg.Sum(s => s.ConformResponses)
                        })
                        .OrderBy(x => x.month)
                        .ToList();

                    return new
                    {
                        department = g.Key,
                        score,
                        totalAudit = g.Count(),
                        totalResponses,
                        conformResponses,
                        monthlyBreakdown
                    };
                })
                .OrderByDescending(x => x.score)
                .ToList();

            var totalAll = scorePerDepartment.Sum(x => x.totalResponses);
            var conformAll = scorePerDepartment.Sum(x => x.conformResponses);
            var overallScore = totalAll > 0
                ? Math.Round((double)conformAll / totalAll * 100, 1)
                : 0;

            cachedResult = new { overallScore, data = scorePerDepartment };

            var cacheOptions = new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(TimeSpan.FromMinutes(10));
            cache.Set(cacheKey, cachedResult, cacheOptions);
        }

        return Ok(cachedResult);
    }

    [HttpGet("audit-schedule")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal,Auditee")]
    public async Task<IActionResult> GetAuditSchedule(
        [FromQuery] int? month,
        [FromQuery] int? year)
    {
        var targetMonth = month ?? DateTime.UtcNow.Month;
        var targetYear = year ?? DateTime.UtcNow.Year;
        if (targetYear is < 1 or > 9999 || targetMonth is < 1 or > 12 || (targetYear == 9999 && targetMonth == 12))
            return BadRequest(new { message = "Bulan atau tahun tidak valid" });
        var monthStart = new DateTime(targetYear, targetMonth, 1);
        var monthEnd = monthStart.AddMonths(1);
        var cacheKey = $"audit_schedule_{targetYear}_{targetMonth}";

        if (!cache.TryGetValue(cacheKey, out object? cachedSchedule))
        {
            var schedules = await db.AuditSchedules
                .AsNoTracking()
                .Where(s => s.ScheduledDate >= monthStart
                        && s.ScheduledDate < monthEnd)
                .OrderBy(s => s.ScheduledDate)
                .Select(s => new
                {
                    s.Id,
                    s.ScheduledDate,
                    s.Department,
                    AuditPlanTitle = s.AuditPlan.Title,
                    AuditPlanStandard = s.AuditPlan.Standard
                })
                .ToListAsync();

            var grouped = schedules
                .GroupBy(s => s.ScheduledDate.Day)
                .Select(g => new
                {
                    day = g.Key,
                    dateFormatted = DateHelper.FormatDate(targetYear, targetMonth, g.Key),
                    departments = g.Select(s => new
                    {
                        department = s.Department,
                        scheduleId = s.Id,
                        planTitle = s.AuditPlanTitle,
                        standard = s.AuditPlanStandard
                    }).ToList()
                })
                .OrderBy(x => x.day)
                .ToList();

            cachedSchedule = new
            {
                month = targetMonth,
                year = targetYear,
                data = grouped
            };

            var cacheOptions = new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(TimeSpan.FromMinutes(15));
            cache.Set(cacheKey, cachedSchedule, cacheOptions);
        }

        return Ok(cachedSchedule);
    }

    [HttpGet("monthly-report")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal,Auditee")]
    public async Task<IActionResult> GetMonthlyReport(
        [FromQuery] int? month,
        [FromQuery] int? year)
    {
        var targetMonth = month ?? DateTime.UtcNow.Month;
        var targetYear = year ?? DateTime.UtcNow.Year;
        if (targetYear is < 1 or > 9999 || targetMonth is < 1 or > 12 || (targetYear == 9999 && targetMonth == 12))
            return BadRequest(new { message = "Bulan atau tahun tidak valid" });
        var monthStart = new DateTime(targetYear, targetMonth, 1);
        var monthEnd = monthStart.AddMonths(1);

        var schedulesQuery = db.AuditSchedules
            .AsNoTracking()
            .Where(s => s.ScheduledDate >= monthStart && s.ScheduledDate < monthEnd);

        var schedules = await schedulesQuery
            .Select(s => new
            {
                s.Id,
                s.AuditPlanId,
                s.Department,
                s.AuditorName,
                AuditorFullName = s.Auditor != null ? s.Auditor.FullName : null,
                s.ScheduledDate
            })
            .ToListAsync();

        var scheduleIds = schedules.Select(s => s.Id).ToArray();

        var sessions = await db.AuditSessions
            .AsNoTracking()
            .Where(s => scheduleIds.Contains(s.ScheduleId))
            .Select(s => new
            {
                s.Id,
                s.ScheduleId,
                s.Status,
                TotalResponses = s.Responses.Count,
                ConformResponses = s.Responses.Count(r => r.Answer == ResponseAnswer.Conform)
            })
            .ToListAsync();

        var sessionIds = sessions.Select(s => s.Id).ToArray();
        var findings = await db.Findings
            .AsNoTracking()
            .Where(f => f.SessionId.HasValue && sessionIds.Contains(f.SessionId.Value))
            .GroupBy(f => new { f.SessionId, CategoryName = f.Category!.Name })
            .Select(g => new { g.Key.SessionId, g.Key.CategoryName, Count = g.Count() })
            .ToListAsync();

        var capaQuery = db.CAPAs.AsNoTracking()
            .Where(c => c.Finding != null && c.Finding.SessionId.HasValue
                && sessionIds.Contains(c.Finding.SessionId.Value));
        var today = DateHelper.TodayWib();
        var capaCounts = await capaQuery
            .GroupBy(c => 1)
            .Select(group => new
            {
                Total = group.Count(),
                Open = group.Count(c => c.Status != null && !c.Status.IsTerminal),
                Overdue = group.Count(c => c.Deadline < today
                    && c.Status != null && !c.Status.IsTerminal)
            })
            .SingleOrDefaultAsync();
        var sessionBySchedule = sessions
            .GroupBy(s => s.ScheduleId)
            .ToDictionary(g => g.Key, g => g.First());
        var findingsBySession = findings.ToLookup(f => f.SessionId);

        var totalResponses = sessions.Sum(s => s.TotalResponses);
        var conformResponses = sessions.Sum(s => s.ConformResponses);
        var complianceScore = totalResponses > 0
            ? Math.Round((double)conformResponses / totalResponses * 100, 1)
            : 0;

        var generatedAt = DateTime.UtcNow;

        return Ok(new
        {
            month = targetMonth,
            year = targetYear,
            generatedAt,
            generatedAtFormatted = DateHelper.FormatDateTime(generatedAt),
            summary = new
            {
                totalSchedules = schedules.Count,
                completedAudit = sessions.Count(s => s.Status == AuditSessionStatus.Completed),
                inProgressAudit = sessions.Count(s => s.Status == AuditSessionStatus.InProgress),
                notStartedAudit = Math.Max(0, schedules.Count - sessions.Count),
                complianceScore,
                totalFindings = findings.Sum(f => f.Count),
                totalCapa = capaCounts?.Total ?? 0,
                capaOpen = capaCounts?.Open ?? 0,
                capaOverdue = capaCounts?.Overdue ?? 0
            },
            schedules = schedules.Select(s =>
            {
                var session = sessionBySchedule.GetValueOrDefault(s.Id);
                var sessionFindings = session != null
                    ? findingsBySession[session.Id].ToList()
                    : [];

                return new
                {
                    scheduleId = s.Id,
                    planId = s.AuditPlanId,
                    department = s.Department,
                    auditorName = s.AuditorFullName ?? s.AuditorName,
                    scheduledDate = s.ScheduledDate,
                    scheduledDateFormatted = DateHelper.FormatDate(s.ScheduledDate),
                    status = session == null ? "NotStarted" : session.Status.ToString(),
                    sessionId = session?.Id,
                    totalFindings = sessionFindings.Sum(f => f.Count),
                    majorNC = sessionFindings.Where(f => f.CategoryName == DefaultCategories.Major).Sum(f => f.Count),
                    minorNC = sessionFindings.Where(f => f.CategoryName == DefaultCategories.Minor).Sum(f => f.Count),
                    observation = sessionFindings.Where(f => f.CategoryName == DefaultCategories.Observation).Sum(f => f.Count)
                };
            })
        });
    }
}
