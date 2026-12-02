using Microsoft.EntityFrameworkCore;
using QualiTrack.DTOs;
using QualiTrack.Data;
using QualiTrack.Helpers;
using QualiTrack.Models;

namespace QualiTrack.Services;

public class RecentActivityService(AppDbContext db) : IRecentActivityService
{

    private static readonly TimeZoneInfo WibTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jakarta");
    
    public async Task<List<RecentActivityDto>> GetUserRecentActivityAsync(Guid userId, int limit = 10, int offset = 0)
    {
        var take = checked(offset + limit);
        var capaActions = await db.CAPAActions
            .Where(a => a.DoneById == userId)
            .OrderByDescending(a => a.DoneAt)
            .Take(take)
            .Select(a => new RecentActivityDto
            {
                ActivityType = "CapaAction",
                Description = a.Description,
                Timestamp = a.DoneAt,
                RelatedId = a.CapaId
            })
            .ToListAsync();

        var verifications = await db.CloseOutVerifications
            .Where(v => v.VerifiedById == userId)
            .OrderByDescending(v => v.VerifiedAt)
            .Take(take)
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
            .Where(f => f.ReporterId == userId)
            .OrderByDescending(f => f.FoundAt)
            .Take(take)
            .Select(f => new RecentActivityDto
            {
                ActivityType = "FindingReported",
                Description = $"Melaporkan finding: {f.Title}",
                Timestamp = f.FoundAt,
                RelatedId = f.Id
            })
            .ToListAsync();

        var completedAudits = await db.AuditSessions
            .Where(s => s.Schedule.AuditorId == userId
                && s.Status == AuditSessionStatus.Completed
                && s.CompletedAt.HasValue)
            .OrderByDescending(s => s.CompletedAt)
            .Take(take)
            .Select(s => new RecentActivityDto
            {
                ActivityType = "AuditCompleted",
                Description = $"Menyelesaikan audit: {s.Schedule.ClauseRef} - {s.Schedule.Department}",
                Timestamp = s.CompletedAt!.Value,
                RelatedId = s.Id
            })
            .ToListAsync();

        var result = capaActions
            .Concat(verifications)
            .Concat(reportedFindings)
            .Concat(completedAudits)
            .OrderByDescending(a => a.Timestamp)
            .Skip(offset)
            .Take(limit)
            .ToList();

        foreach (var activity in result)
        {
            // Format dilakukan dari nilai UTC asli sebelum Timestamp diubah ke WIB.
            activity.TimestampFormatted = DateHelper.FormatDateTime(activity.Timestamp);
            activity.Timestamp = TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(activity.Timestamp, DateTimeKind.Utc),
                WibTimeZone);
        }

        return result;
    }

    public async Task<int> CountUserRecentActivityAsync(Guid userId) =>
        await db.CAPAActions.CountAsync(a => a.DoneById == userId)
        + await db.CloseOutVerifications.CountAsync(v => v.VerifiedById == userId)
        + await db.Findings.CountAsync(f => f.ReporterId == userId)
        + await db.AuditSessions.CountAsync(s => s.Schedule.AuditorId == userId
            && s.Status == AuditSessionStatus.Completed && s.CompletedAt.HasValue);
}
