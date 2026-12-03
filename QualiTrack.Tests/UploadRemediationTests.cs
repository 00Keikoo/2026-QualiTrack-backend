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
}
