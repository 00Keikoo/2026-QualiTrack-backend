using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using QualiTrack.Data;
using QualiTrack.DTOs;
using QualiTrack.Helpers;
using QualiTrack.Models;
using System.Security.Claims;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Roles = "Admin")]
public class AdminDashboardController(AppDbContext db, IMemoryCache cache) : ControllerBase
{
    // GET /api/admin/dashboard
    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard()
    {
        var adminId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var cacheKey = $"admin_dashboard_{adminId}";

        var result = await cache.GetOrCreateAsync(cacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);

            // DbContext hanya mendukung satu operasi aktif pada satu waktu.
            var counts = new[]
            {
                await db.Users.CountAsync(),
                await db.IsoStandards.CountAsync(),
                await db.Departments.CountAsync(),
                await db.Checklists.CountAsync(),
                await db.SpcUnits.CountAsync()
            };

            // Optimized: Projection only needed fields, limit 10 di database
            var capaActions = await db.CAPAActions
                .AsNoTracking()
                .OrderByDescending(a => a.DoneAt)
                .Take(10)
                .Select(a => new RecentActivityDto
                {
                    ActivityType = "CapaAction",
                    Description = a.Description + " oleh " + (a.DoneBy != null ? a.DoneBy.FullName : "Unknown"),
                    Timestamp = a.DoneAt,
                    RelatedId = a.CapaId
                })
                .ToListAsync();

            var verifications = await db.CloseOutVerifications
                .AsNoTracking()
                .OrderByDescending(v => v.VerifiedAt)
                .Take(10)
                .Select(v => new RecentActivityDto
                {
                    ActivityType = "CapaVerified",
                    Description = v.IsEffective
                        ? "Memverifikasi CAPA sebagai efektif"
                        : "Memverifikasi CAPA sebagai tidak efektif",
                    Timestamp = v.VerifiedAt,
                    RelatedId = v.CapaId
                })
                .ToListAsync();

            var reportedFindings = await db.Findings
                .AsNoTracking()
                .Where(f => f.ReporterId != null)
                .OrderByDescending(f => f.FoundAt)
                .Take(10)
                .Select(f => new RecentActivityDto
                {
                    ActivityType = "FindingReported",
                    Description = "Melaporkan finding: " + f.Title + " oleh " + (f.Reporter != null ? f.Reporter.FullName : "Unknown"),
                    Timestamp = f.FoundAt,
                    RelatedId = f.Id
                })
                .ToListAsync();

            var recentChangeLogs = await db.AdminActivityLogs
                .AsNoTracking()
                .Where(l => l.AdminId == adminId)
                .OrderByDescending(l => l.CreatedAt)
                .Take(10)
                .ToListAsync();

            var recentActivities = capaActions
                .Concat(verifications)
                .Concat(reportedFindings)
                .OrderByDescending(a => a.Timestamp)
                .Take(10)
                .ToList();

            foreach (var activity in recentActivities)
                activity.TimestampFormatted = DateHelper.FormatDateTime(activity.Timestamp);

            var recentChanges = recentChangeLogs.Select(l => new
            {
                action = l.Action,
                entityType = l.EntityType,
                entityName = l.EntityName,
                description = l.Description,
                timestamp = l.CreatedAt,
                timestampFormatted = DateHelper.FormatDateTime(l.CreatedAt)
            }).ToList();

            return new
            {
                totalUsers = counts[0],
                totalIsoStandards = counts[1],
                totalDepartments = counts[2],
                totalChecklistTemplates = counts[3],
                totalSpcUnits = counts[4],
                recentActivities,
                recentChanges
            };
        });

        return Ok(result);
    }
}
