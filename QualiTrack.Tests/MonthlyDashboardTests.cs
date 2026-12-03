using System.Net;
using System.Text.Json;
using QualiTrack.Models;
using QualiTrack.Constants;
using Microsoft.EntityFrameworkCore;

namespace QualiTrack.Tests;

public class MonthlyDashboardTests : BaseIntegrationTest
{
    [Fact]
    public async Task MonthlyReport_PreservesCountsAndResponseShape()
    {
        var plan = new AuditPlan { Id = Guid.NewGuid(), Title = "Plan", Year = 2026, Standard = "ISO" };
        var schedule = new AuditSchedule
        {
            Id = Guid.NewGuid(), AuditPlan = plan, ScheduledDate = new DateTime(2026, 6, 15),
            Department = "QA", AuditorName = "Auditor"
        };
        var unscheduled = new AuditSchedule
        {
            Id = Guid.NewGuid(), AuditPlan = plan, ScheduledDate = new DateTime(2026, 6, 16),
            Department = "QA", AuditorName = "Auditor"
        };
        var checklist = new Checklist { Id = Guid.NewGuid(), Title = "Checklist", Standard = "ISO" };
        var firstItem = new ChecklistItem { Id = Guid.NewGuid(), Checklist = checklist, Question = "First" };
        var secondItem = new ChecklistItem { Id = Guid.NewGuid(), Checklist = checklist, Question = "Second" };
        var session = new AuditSession
        {
            Id = Guid.NewGuid(), Schedule = schedule, Checklist = checklist,
            Status = AuditSessionStatus.Completed,
            Responses =
            [
                new AuditResponse { Id = Guid.NewGuid(), ChecklistItem = firstItem, Answer = ResponseAnswer.Conform },
                new AuditResponse { Id = Guid.NewGuid(), ChecklistItem = secondItem, Answer = ResponseAnswer.NotConform }
            ]
        };
        DbContext.AuditSessions.Add(session);
        DbContext.AuditSchedules.Add(unscheduled);
        var category = await DbContext.FindingCategories
            .FirstAsync(c => c.Name == DefaultCategories.Major);
        var status = new CapaStatus { Id = Guid.NewGuid(), Name = "InProgress", IsActive = true };
        var finding = new Finding
        {
            Id = Guid.NewGuid(), Session = session, Category = category,
            Title = "Fixture finding"
        };
        DbContext.CAPAs.Add(new CAPA
        {
            Id = Guid.NewGuid(), Finding = finding, Status = status,
            PicId = Factory.TestAdminId, Deadline = new DateOnly(2020, 1, 1)
        });
        await DbContext.SaveChangesAsync();

        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var response = await Client.GetAsync("/api/dashboard/monthly-report?month=6&year=2026");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var summary = json.RootElement.GetProperty("summary");
        Assert.Equal(2, summary.GetProperty("totalSchedules").GetInt32());
        Assert.Equal(1, summary.GetProperty("completedAudit").GetInt32());
        Assert.Equal(1, summary.GetProperty("notStartedAudit").GetInt32());
        Assert.Equal(50, summary.GetProperty("complianceScore").GetDouble());
        Assert.Equal(1, summary.GetProperty("totalFindings").GetInt32());
        Assert.Equal(1, summary.GetProperty("totalCapa").GetInt32());
        Assert.Equal(1, summary.GetProperty("capaOpen").GetInt32());
        Assert.Equal(1, summary.GetProperty("capaOverdue").GetInt32());
        Assert.Equal(2, json.RootElement.GetProperty("schedules").GetArrayLength());
        var details = json.RootElement.GetProperty("schedules").EnumerateArray()
            .Single(s => s.GetProperty("scheduleId").GetGuid() == schedule.Id);
        Assert.Equal(1, details.GetProperty("majorNC").GetInt32());

        using var pdfResponse = await Client.GetAsync($"/api/pdf/audit-report/{session.Id}");
        Assert.Equal(HttpStatusCode.OK, pdfResponse.StatusCode);
        Assert.Equal("application/pdf", pdfResponse.Content.Headers.ContentType?.MediaType);
        var pdf = await pdfResponse.Content.ReadAsByteArrayAsync();
        Assert.True(pdf.Length > 4);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }
}
