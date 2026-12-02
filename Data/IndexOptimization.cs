using Microsoft.EntityFrameworkCore;

namespace QualiTrack.Data;

public static class IndexOptimization
{
    public static async Task CreateOptimizedIndexesAsync(AppDbContext db)
    {
        var sql = @"
-- Foreign Key Indexes (Critical for JOIN performance)
CREATE INDEX IF NOT EXISTS idx_findings_sessionid ON ""Findings"" (""SessionId"");
CREATE INDEX IF NOT EXISTS idx_findings_categoryid ON ""Findings"" (""CategoryId"");
CREATE INDEX IF NOT EXISTS idx_findings_reporterid ON ""Findings"" (""ReporterId"");
CREATE INDEX IF NOT EXISTS idx_findings_checklistitemid ON ""Findings"" (""ChecklistItemId"");

CREATE INDEX IF NOT EXISTS idx_capas_findingid ON ""CAPAs"" (""FindingId"");
CREATE INDEX IF NOT EXISTS idx_capas_picid ON ""CAPAs"" (""PicId"");
CREATE INDEX IF NOT EXISTS idx_capas_statusid ON ""CAPAs"" (""StatusId"");

CREATE INDEX IF NOT EXISTS idx_sessions_scheduleid ON ""AuditSessions"" (""ScheduleId"");
CREATE INDEX IF NOT EXISTS idx_schedules_auditplanid ON ""AuditSchedules"" (""AuditPlanId"");
CREATE INDEX IF NOT EXISTS idx_schedules_auditorid ON ""AuditSchedules"" (""AuditorId"");

CREATE INDEX IF NOT EXISTS idx_responses_checklistitemid ON ""AuditResponses"" (""ChecklistItemId"");
CREATE INDEX IF NOT EXISTS idx_checklists_isostandardid ON ""Checklists"" (""IsoStandardId"");
CREATE INDEX IF NOT EXISTS idx_checklists_departmentid ON ""Checklists"" (""DepartmentId"");

-- Filter & Sort Indexes (untuk WHERE dan ORDER BY)
CREATE INDEX IF NOT EXISTS idx_findings_status_foundat ON ""Findings"" (""Status"", ""FoundAt"" DESC);
CREATE INDEX IF NOT EXISTS idx_users_emailverified_status ON ""Users"" (""EmailVerified"", ""Status"");
CREATE INDEX IF NOT EXISTS idx_users_role_status ON ""Users"" (""Role"", ""Status"");

CREATE INDEX IF NOT EXISTS idx_sessions_status_scheduledate ON ""AuditSessions"" (""Status"");

CREATE INDEX IF NOT EXISTS idx_schedules_date_year ON ""AuditSchedules"" (""ScheduledDate"");

CREATE INDEX IF NOT EXISTS idx_auditplans_year ON ""AuditPlans"" (""Year"", ""CreatedAt"" DESC);

-- Composite Indexes untuk query filtering kompleks
CREATE INDEX IF NOT EXISTS idx_capas_deadline_statuspic ON ""CAPAs"" (""Deadline"", ""StatusId"", ""PicId"");
CREATE INDEX IF NOT EXISTS idx_findings_session_category ON ""Findings"" (""SessionId"", ""CategoryId"");
";

        await db.Database.ExecuteSqlRawAsync(sql);
        Console.WriteLine("✅ Optimized indexes created successfully");
    }
}
