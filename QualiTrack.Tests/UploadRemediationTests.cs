using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QualiTrack.Models;
using QualiTrack.Services;
using SkiaSharp;

namespace QualiTrack.Tests;

public class UploadRemediationTests : BaseIntegrationTest
{
    [Fact]
    public async Task FindingUpload_MisleadingContentType_IsRejected()
    {
        var finding = new Finding { Id = Guid.NewGuid(), Title = "Fixture" };
        DbContext.Findings.Add(finding);
        await DbContext.SaveChangesAsync();
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "wrong.pdf");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Client.PostAsync($"/api/uploads/finding/{finding.Id}", form)).StatusCode);
    }

    [Fact]
    public async Task ProfilePhoto_ValidPng_IsAccepted()
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(encoded.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "valid.png");
        using var response = await Client.PostAsync("/api/profile/photo", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        ClearAuthentication();
        Assert.Equal(HttpStatusCode.OK,
            (await Client.GetAsync("/" + json.RootElement.GetProperty("url").GetString())).StatusCode);
    }
    [Fact]
    public async Task EvidenceDelete_DatabaseFailure_PreservesReferencedFile()
    {
        var env = Factory.Services.GetRequiredService<IWebHostEnvironment>();
        var storage = Factory.Services.GetRequiredService<IStorageService>();
        using var stream = new MemoryStream("%PDF-1.4"u8.ToArray());
        var file = new FormFile(stream, 0, stream.Length, "file", "old.pdf")
        { Headers = new HeaderDictionary(), ContentType = "application/pdf" };
        var key = await storage.UploadFileAsync(file);
        var finding = new Finding { Id = Guid.NewGuid(), Title = "Fixture" };
        var evidence = new EvidenceFile { Id = Guid.NewGuid(), FindingId = finding.Id,
            FileName = "old.pdf", StoragePath = key, ContentType = "application/pdf" };
        DbContext.Findings.Add(finding);
        DbContext.EvidenceFiles.Add(evidence);
        await DbContext.SaveChangesAsync();
        await DbContext.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_test_evidence_delete() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'injected evidence deletion failure'; END $$;
            CREATE TRIGGER reject_test_evidence_delete BEFORE DELETE ON "EvidenceFiles"
            FOR EACH ROW EXECUTE FUNCTION reject_test_evidence_delete();
            """);
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        await Assert.ThrowsAnyAsync<Exception>(() => Client.DeleteAsync($"/api/uploads/{evidence.Id}"));
        Assert.True(File.Exists(Path.Combine(env.ContentRootPath, "uploads", Path.GetFileName(key))));
    }

    [Fact]
    public async Task EvidenceDelete_StorageCleanupFailure_DoesNotUndoCommittedDeletion()
    {
        var finding = new Finding { Id = Guid.NewGuid(), Title = "Fixture" };
        var evidence = new EvidenceFile { Id = Guid.NewGuid(), FindingId = finding.Id,
            FileName = "bad.pdf", StoragePath = "uploads/../bad", ContentType = "application/pdf" };
        DbContext.Findings.Add(finding);
        DbContext.EvidenceFiles.Add(evidence);
        await DbContext.SaveChangesAsync();
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var response = await Client.DeleteAsync($"/api/uploads/{evidence.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(await DbContext.EvidenceFiles.AsNoTracking().AnyAsync(e => e.Id == evidence.Id));
    }

    [Fact]
    public async Task EvidenceDelete_SharedStorageKey_PreservesOtherReference()
    {
        var env = Factory.Services.GetRequiredService<IWebHostEnvironment>();
        var storage = Factory.Services.GetRequiredService<IStorageService>();
        using var stream = new MemoryStream("%PDF-1.4"u8.ToArray());
        var file = new FormFile(stream, 0, stream.Length, "file", "shared.pdf")
        { Headers = new HeaderDictionary(), ContentType = "application/pdf" };
        var key = await storage.UploadFileAsync(file);
        var finding = new Finding { Id = Guid.NewGuid(), Title = "Fixture" };
        var first = new EvidenceFile { Id = Guid.NewGuid(), FindingId = finding.Id,
            FileName = "shared.pdf", StoragePath = key, ContentType = "application/pdf" };
        var second = new EvidenceFile { Id = Guid.NewGuid(), FindingId = finding.Id,
            FileName = "shared.pdf", StoragePath = key, ContentType = "application/pdf" };
        DbContext.Findings.Add(finding);
        DbContext.EvidenceFiles.AddRange(first, second);
        await DbContext.SaveChangesAsync();
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var response = await Client.DeleteAsync($"/api/uploads/{first.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(File.Exists(Path.Combine(env.ContentRootPath, "uploads", Path.GetFileName(key))));
    }
    [Fact]
    public async Task ProfilePhoto_CorruptPngPayload_IsRejectedAfterHeaderParsing()
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
        var valid = encoded.ToArray();
        var truncated = valid.ToArray();
        truncated[^20] ^= 0x7f;
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(truncated);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "corrupt.png");
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.PostAsync("/api/profile/photo", form)).StatusCode);
    }
    [Fact]
    public async Task EvidenceUrl_RejectsAnonymousDirectRead()
    {
        var finding = new Finding { Id = Guid.NewGuid(), Title = "Private fixture" };
        DbContext.Findings.Add(finding);
        await DbContext.SaveChangesAsync();
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "private.pdf");
        using var uploaded = await Client.PostAsync($"/api/uploads/finding/{finding.Id}", form);
        uploaded.EnsureSuccessStatusCode();
        using var json = System.Text.Json.JsonDocument.Parse(await uploaded.Content.ReadAsStringAsync());
        var url = json.RootElement.GetProperty("url").GetString();
        ClearAuthentication();
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync(url!.Split('?')[0])).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync(url.Replace("sig=", "sig=x"))).StatusCode);
    }

    [Fact]
    public async Task FindingEvidenceUpload_RejectsNonReporterAuditee()
    {
        var outsider = new User
        {
            Id = Guid.NewGuid(), Email = "outsider@test.com", FullName = "Outsider",
            PasswordHash = "test", Role = "Auditee", Status = QualiTrack.Constants.UserStatus.Active,
            EmailVerified = true
        };
        var finding = new Finding { Id = Guid.NewGuid(), Title = "Other finding", ReporterId = Factory.TestAdminId };
        DbContext.Users.Add(outsider);
        DbContext.Findings.Add(finding);
        await DbContext.SaveChangesAsync();
        AuthenticateAs(TestAuthHelper.GenerateJwtToken(outsider.Id.ToString(), outsider.Email, outsider.Role));
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "private.pdf");
        Assert.Equal(HttpStatusCode.Forbidden, (await Client.PostAsync($"/api/uploads/finding/{finding.Id}", form)).StatusCode);
    }
    [Theory]
    [InlineData("AuditorInternal", false, HttpStatusCode.OK)]
    [InlineData("Auditee", true, HttpStatusCode.OK)]
    [InlineData("Auditee", false, HttpStatusCode.Forbidden)]
    public async Task FindingEvidenceUpload_StandaloneRolePolicy(
        string role, bool isReporter, HttpStatusCode expected)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = $"{Guid.NewGuid():N}@test.com",
            FullName = "Evidence test user",
            PasswordHash = "test",
            Role = role,
            Status = QualiTrack.Constants.UserStatus.Active,
            EmailVerified = true
        };

        var finding = new Finding
        {
            Id = Guid.NewGuid(),
            Title = "Standalone finding",
            ReporterId = isReporter ? user.Id : Factory.TestAdminId
        };

        DbContext.Users.Add(user);
        DbContext.Findings.Add(finding);
        await DbContext.SaveChangesAsync();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            user.Id.ToString(), user.Email, user.Role));

        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
        file.Headers.ContentType =
            new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "evidence.pdf");

        using var response = await Client.PostAsync(
            $"/api/uploads/finding/{finding.Id}", form);

        Assert.Equal(expected, response.StatusCode);

        Assert.Equal(
            expected == HttpStatusCode.OK,
            await DbContext.EvidenceFiles.AsNoTracking()
                .AnyAsync(e => e.FindingId == finding.Id));
    }

    [Fact]
    public async Task ProfilePhoto_DeclaredJpegWithWrongBytes_IsRejected()
    {
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent("not a JPEG"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "photo.jpg");

        using var response = await Client.PostAsync("/api/profile/photo", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("File tidak sesuai", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FindingUpload_DatabaseFailure_RemovesNewFile()
    {
        var finding = new Finding { Id = Guid.NewGuid(), Title = "Fixture" };
        DbContext.Findings.Add(finding);
        await DbContext.SaveChangesAsync();
        await DbContext.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_test_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'injected evidence failure'; END $$;
            CREATE TRIGGER reject_test_evidence BEFORE INSERT ON "EvidenceFiles"
            FOR EACH ROW EXECUTE FUNCTION reject_test_evidence();
            """);

        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2d, 0x31, 0x2e, 0x34 });
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "proof.pdf");

        await Assert.ThrowsAnyAsync<Exception>(() =>
            Client.PostAsync($"/api/uploads/finding/{finding.Id}", form));
        var env = Factory.Services.GetRequiredService<IWebHostEnvironment>();
        Assert.Empty(Directory.GetFiles(Path.Combine(env.ContentRootPath, "uploads")));
    }

    [Fact]
    public async Task ProfilePhoto_DatabaseFailure_KeepsOldFileAndRemovesNewFile()
    {
        var env = Factory.Services.GetRequiredService<IWebHostEnvironment>();
        var storage = Factory.Services.GetRequiredService<IStorageService>();
        using var bitmap = new SKBitmap(1, 1);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        var imageBytes = encoded.ToArray();
        await using var oldStream = new MemoryStream(imageBytes);
        var oldFile = new FormFile(oldStream, 0, imageBytes.Length, "file", "old.jpg")
        {
            Headers = new HeaderDictionary(), ContentType = "image/jpeg"
        };
        var oldKey = await storage.UploadFileAsync(oldFile);
        var user = await DbContext.Users.FindAsync(Factory.TestAdminId);
        Assert.NotNull(user);
        user.ProfilePhotoUrl = oldKey;
        await DbContext.SaveChangesAsync();
        await DbContext.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_test_profile() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'injected profile failure'; END $$;
            CREATE TRIGGER reject_test_profile BEFORE UPDATE OF "ProfilePhotoUrl" ON "Users"
            FOR EACH ROW EXECUTE FUNCTION reject_test_profile();
            """);

        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(imageBytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "new.jpg");
        await Assert.ThrowsAnyAsync<Exception>(() => Client.PostAsync("/api/profile/photo", form));

        var files = Directory.GetFiles(Path.Combine(env.ContentRootPath, "uploads"));
        Assert.Single(files);
        Assert.EndsWith(Path.GetFileName(oldKey), files[0]);
    }

    private static User CreateSecurityFixtureUser(string role)
    {
        return new User
        {
            Id = Guid.NewGuid(),
            Email = $"{Guid.NewGuid():N}@test.com",
            FullName = "Security fixture",
            PasswordHash = "test",
            Role = role,
            Status = QualiTrack.Constants.UserStatus.Active,
            EmailVerified = true
        };
    }

    private static MultipartFormDataContent CreateSecurityFixtureFile()
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
        file.Headers.ContentType =
            new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "security-fixture.pdf");
        return form;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AuditEvidence_EnforcesAuditorAssignment(
        bool assigned)
    {
        var auditor = CreateSecurityFixtureUser("AuditorInternal");
        var other = CreateSecurityFixtureUser("AuditorInternal");

        var plan = new AuditPlan
        {
            Id = Guid.NewGuid(),
            Title = "Security fixture",
            Year = DateTime.UtcNow.Year
        };

        var schedule = new AuditSchedule
        {
            Id = Guid.NewGuid(),
            AuditPlanId = plan.Id,
            AuditorId = assigned ? auditor.Id : other.Id,
            ScheduledDate = DateTime.UtcNow,
            Department = "Security fixture"
        };

        var checklist = new Checklist
        {
            Id = Guid.NewGuid(),
            Title = "Security fixture"
        };

        var item = new ChecklistItem
        {
            Id = Guid.NewGuid(),
            ChecklistId = checklist.Id,
            Question = "Fixture question"
        };

        var session = new AuditSession
        {
            Id = Guid.NewGuid(),
            ScheduleId = schedule.Id,
            ChecklistId = checklist.Id,
            Status = AuditSessionStatus.InProgress
        };

        var answer = new AuditResponse
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            ChecklistItemId = item.Id,
            Answer = ResponseAnswer.Conform
        };

        var finding = new Finding
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            ReporterId = other.Id,
            Title = "Audit finding fixture"
        };

        DbContext.AddRange(
            auditor, other, plan, schedule,
            checklist, item, session, answer, finding);

        await DbContext.SaveChangesAsync();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            auditor.Id.ToString(), auditor.Email, auditor.Role));

        var expected = assigned
            ? HttpStatusCode.OK
            : HttpStatusCode.Forbidden;

        using var findingForm = CreateSecurityFixtureFile();
        using var findingResult = await Client.PostAsync(
            $"/api/uploads/finding/{finding.Id}", findingForm);

        Assert.Equal(expected, findingResult.StatusCode);

        using var answerForm = CreateSecurityFixtureFile();
        using var answerResult = await Client.PostAsync(
            $"/api/uploads/audit-response/{answer.Id}", answerForm);

        Assert.Equal(expected, answerResult.StatusCode);

        Assert.Equal(assigned ? 2 : 0,
            await DbContext.EvidenceFiles.AsNoTracking()
                .CountAsync(e =>
                    e.FindingId == finding.Id ||
                    e.AuditResponseId == answer.Id));
    }

    [Theory]
    [InlineData("Auditee", true, HttpStatusCode.OK)]
    [InlineData("Auditee", false, HttpStatusCode.Forbidden)]
    [InlineData("AuditorInternal", false, HttpStatusCode.OK)]
    [InlineData("QualityManager", false, HttpStatusCode.OK)]
    [InlineData("Admin", false, HttpStatusCode.OK)]
    public async Task CapaEvidence_EnforcesRoleAndPic(
        string role, bool isPic, HttpStatusCode expected)
    {
        var actor = role == "Admin"
            ? await DbContext.Users.SingleAsync(u =>
                u.Role == "Admin" &&
                u.Status == QualiTrack.Constants.UserStatus.Active)
            : CreateSecurityFixtureUser(role);
        var other = CreateSecurityFixtureUser("Auditee");

        var finding = new Finding
        {
            Id = Guid.NewGuid(),
            Title = "CAPA security fixture"
        };

        var capa = new CAPA
        {
            Id = Guid.NewGuid(),
            FindingId = finding.Id,
            PicId = isPic ? actor.Id : other.Id,
            Deadline = DateOnly.FromDateTime(
                DateTime.UtcNow.AddDays(7))
        };

        var action = new CAPAAction
        {
            Id = Guid.NewGuid(),
            CapaId = capa.Id,
            DoneById = capa.PicId,
            Description = "CAPA action fixture"
        };

        if (role != "Admin")
            DbContext.Users.Add(actor);

        DbContext.AddRange(other, finding, capa, action);
        await DbContext.SaveChangesAsync();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            actor.Id.ToString(), actor.Email, actor.Role));

        using var form = CreateSecurityFixtureFile();
        using var result = await Client.PostAsync(
            $"/api/uploads/capa-action/{action.Id}", form);

        Assert.Equal(expected, result.StatusCode);

        Assert.Equal(expected == HttpStatusCode.OK,
            await DbContext.EvidenceFiles.AsNoTracking()
                .AnyAsync(e => e.CapaActionId == action.Id));
    }

    [Fact]
    public async Task CapaEvidence_NonPicCannotObtainPrivateFile()
    {
        var pic = CreateSecurityFixtureUser("Auditee");
        var outsider = CreateSecurityFixtureUser("Auditee");

        var finding = new Finding
        {
            Id = Guid.NewGuid(),
            Title = "Private CAPA fixture"
        };

        var capa = new CAPA
        {
            Id = Guid.NewGuid(),
            FindingId = finding.Id,
            PicId = pic.Id,
            Deadline = DateOnly.FromDateTime(
                DateTime.UtcNow.AddDays(7))
        };

        var action = new CAPAAction
        {
            Id = Guid.NewGuid(),
            CapaId = capa.Id,
            DoneById = pic.Id
        };

        DbContext.AddRange(pic, outsider, finding, capa, action);
        await DbContext.SaveChangesAsync();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            pic.Id.ToString(), pic.Email, pic.Role));

        using var form = CreateSecurityFixtureFile();
        using var uploaded = await Client.PostAsync(
            $"/api/uploads/capa-action/{action.Id}", form);

        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);

        var evidence = await DbContext.EvidenceFiles.AsNoTracking()
            .SingleAsync(e => e.CapaActionId == action.Id);

        var metadata = $"/api/uploads/file/{evidence.Id}";
        var direct = "/" + evidence.StoragePath;

        Assert.Equal(HttpStatusCode.OK,
            (await Client.GetAsync(metadata)).StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await Client.GetAsync(direct)).StatusCode);

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            outsider.Id.ToString(), outsider.Email, outsider.Role));

        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client.GetAsync(metadata)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client.GetAsync(direct)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client.DeleteAsync(
                $"/api/uploads/{evidence.Id}")).StatusCode);

        ClearAuthentication();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client.GetAsync(direct)).StatusCode);

        Assert.True(await DbContext.EvidenceFiles.AsNoTracking()
            .AnyAsync(e => e.Id == evidence.Id));
    }

}
