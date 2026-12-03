using QualiTrack.Models;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using QualiTrack.Services;
using Xunit;

namespace QualiTrack.Tests;

public class StorageIsolationTests : BaseIntegrationTest
{
    [Fact]
    public async Task Storage_UploadAndDelete_WorksCorrectly()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
        var env = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();

        Assert.NotNull(storage);
        Assert.IsType<LocalStorageService>(storage);

        var testContent = "Test file content";
        var bytes = System.Text.Encoding.UTF8.GetBytes(testContent);
        await using var stream = new MemoryStream(bytes);
        var formFile = new FormFile(stream, 0, bytes.Length, "file", "test.txt")
        {
            Headers = new HeaderDictionary(),
            ContentType = "text/plain"
        };

        var key = await storage.UploadFileAsync(formFile);
        Assert.NotNull(key);
        Assert.Contains("uploads/", key);

        var uploadsDir = Path.Combine(env.ContentRootPath, "uploads");
        var fileName = Path.GetFileName(key);
        var filePath = Path.Combine(uploadsDir, fileName);

        Assert.True(File.Exists(filePath));
        Assert.StartsWith(env.ContentRootPath, filePath);

        var readContent = await File.ReadAllTextAsync(filePath);
        Assert.Equal(testContent, readContent);

        var url = storage.GetPresignedUrl(key);
        Assert.StartsWith($"/{key}?expires=", url);
        Assert.True(((LocalStorageService)storage).IsValidAccessUrl(key,
            Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri("http://localhost" + url).Query)["expires"],
            Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri("http://localhost" + url).Query)["sig"]));

        await storage.DeleteFileAsync(key);
        Assert.False(File.Exists(filePath));
    }

    [Fact]
    public async Task Storage_SecondTest_GetsIsolatedDirectory()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
        var env = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();

        Assert.NotNull(storage);
        Assert.IsType<LocalStorageService>(storage);

        var uploadsDir = Path.Combine(env.ContentRootPath, "uploads");
        Assert.True(Directory.Exists(uploadsDir));
        Assert.Empty(Directory.GetFiles(uploadsDir));
    }

    [Fact]
    public async Task HistoricalNestedFile_SignedReadAndDelete()
    {
        using var scope = Factory.Services.CreateScope();
        var storage = (LocalStorageService)
            scope.ServiceProvider.GetRequiredService<IStorageService>();
        var env = scope.ServiceProvider
            .GetRequiredService<IWebHostEnvironment>();

        const string key = "uploads/18/historical image.pdf";
        var path = Path.Combine(env.ContentRootPath, key);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = "%PDF-1.4 historical fixture"u8.ToArray();
        await File.WriteAllBytesAsync(path, bytes);

        Assert.True(storage.TryResolvePath(key, out var resolved));
        Assert.Equal(path, resolved);

        var url = storage.GetPresignedUrl(key);

        Assert.StartsWith(
            "/uploads/18/historical%20image.pdf?expires=", url);

        ClearAuthentication();

        using var response = await Client.GetAsync(url);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());

        Assert.Equal(
            System.Net.HttpStatusCode.Unauthorized,
            (await Client.GetAsync(url.Split('?')[0])).StatusCode);

        await storage.DeleteFileAsync(key);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("uploads/../secret.txt")]
    [InlineData("uploads/18/../../secret.txt")]
    [InlineData("uploads/./file.pdf")]
    [InlineData("uploads//file.pdf")]
    [InlineData("uploads/18/")]
    [InlineData("uploads/18\\file.pdf")]
    [InlineData("/uploads/file.pdf")]
    [InlineData("uploads/C:/secret.txt")]
    public void Storage_RejectsInvalidPaths(string key)
    {
        using var scope = Factory.Services.CreateScope();
        var storage = (LocalStorageService)
            scope.ServiceProvider.GetRequiredService<IStorageService>();

        Assert.False(storage.TryResolvePath(key, out _));
        Assert.Throws<ArgumentException>(
            () => storage.GetPresignedUrl(key));
    }

    [Fact]
    public void Storage_RejectsSymbolicLinks()
    {
        using var scope = Factory.Services.CreateScope();
        var storage = (LocalStorageService)
            scope.ServiceProvider.GetRequiredService<IStorageService>();
        var env = scope.ServiceProvider
            .GetRequiredService<IWebHostEnvironment>();

        var root = Path.Combine(env.ContentRootPath, "uploads");
        var outside = Path.Combine(env.ContentRootPath, "outside");

        Directory.CreateDirectory(outside);

        var secret = Path.Combine(outside, "secret.txt");
        File.WriteAllText(secret, "isolated test fixture");

        var directoryLink = Path.Combine(root, "linked-directory");
        var fileLink = Path.Combine(root, "linked-file.txt");

        try
        {
            Directory.CreateSymbolicLink(directoryLink, outside);
            File.CreateSymbolicLink(fileLink, secret);

            Assert.False(storage.TryResolvePath(
                "uploads/linked-directory/secret.txt", out _));

            Assert.False(storage.TryResolvePath(
                "uploads/linked-file.txt", out _));
        }
        finally
        {
            if (File.Exists(fileLink))
                File.Delete(fileLink);

            if (Directory.Exists(directoryLink))
                Directory.Delete(directoryLink);
        }

        Assert.True(File.Exists(secret));
    }

    [Fact]
    public void SignedUrl_RejectsExpiredTamperedAndDifferentKey()
    {
        using var scope = Factory.Services.CreateScope();
        var storage = (LocalStorageService)
            scope.ServiceProvider.GetRequiredService<IStorageService>();

        const string key = "uploads/18/evidence.pdf";

        var url = storage.GetPresignedUrl(key);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers
            .ParseQuery(new Uri("http://localhost" + url).Query);

        var expires = query["expires"].ToString();
        var signature = query["sig"].ToString();

        Assert.True(storage.IsValidAccessUrl(
            key, expires, signature));

        Assert.False(storage.IsValidAccessUrl(
            key, expires, "invalid-signature"));

        Assert.False(storage.IsValidAccessUrl(
            "uploads/18/other.pdf", expires, signature));

        Assert.False(storage.IsValidAccessUrl(
            key, expires, null));

        Assert.False(storage.IsValidAccessUrl(
            key, "invalid-expiry", signature));

        var expired = DateTimeOffset.UtcNow
            .AddMinutes(-1).ToUnixTimeSeconds();

        var config = scope.ServiceProvider.GetRequiredService<
            Microsoft.Extensions.Configuration.IConfiguration>();

        var expiredSignature =
            Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
                System.Security.Cryptography.HMACSHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(config["Jwt:Key"]!),
                    System.Text.Encoding.UTF8.GetBytes($"{key}\n{expired}")));

        Assert.False(storage.IsValidAccessUrl(
            key, expired.ToString(), expiredSignature));
    }


    private async Task AuthenticateStorageAdmin()
    {
        var admin = await DbContext.Users.SingleAsync(u =>
            u.Role == "Admin" &&
            u.Status == QualiTrack.Constants.UserStatus.Active);

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            admin.Id.ToString(), admin.Email, admin.Role));
    }

    [Fact]
    public async Task DepartmentLogo_PublicAssetRemainsAccessible()
    {
        using var scope = Factory.Services.CreateScope();
        var env = scope.ServiceProvider
            .GetRequiredService<IWebHostEnvironment>();

        const string key = "uploads/department/public logo.png";
        var path = Path.Combine(env.ContentRootPath, key);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var bytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=");

        await File.WriteAllBytesAsync(path, bytes);

        var department = new Department
        {
            Id = Guid.NewGuid(),
            Name = "Public logo fixture",
            Code = "LOGO-PUBLIC",
            LogoUrl = key
        };

        DbContext.Departments.Add(department);
        await DbContext.SaveChangesAsync();

        await AuthenticateStorageAdmin();

        using var response = await Client.GetAsync(
            $"/api/departments/{department.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var url = json.RootElement
            .GetProperty("logoUrl").GetString();

        Assert.Equal(
            "/uploads/department/public%20logo.png", url);

        ClearAuthentication();

        using var logo = await Client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        Assert.Equal(bytes,
            await logo.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task DepartmentLogo_SharedEvidenceDoesNotIssueSignature()
    {
        await AuthenticateStorageAdmin();

        var finding = new Finding
        {
            Id = Guid.NewGuid(),
            Title = "Shared evidence fixture"
        };

        DbContext.Findings.Add(finding);
        await DbContext.SaveChangesAsync();

        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(
            "%PDF-1.4 shared fixture"u8.ToArray());

        file.Headers.ContentType =
            new MediaTypeHeaderValue("application/pdf");

        form.Add(file, "file", "shared-fixture.pdf");

        using var upload = await Client.PostAsync(
            $"/api/uploads/finding/{finding.Id}", form);

        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);

        var evidence = await DbContext.EvidenceFiles
            .AsNoTracking()
            .SingleAsync(e => e.FindingId == finding.Id);

        var department = new Department
        {
            Id = Guid.NewGuid(),
            Name = "Shared logo fixture",
            Code = "LOGO-SHARED",
            LogoUrl = evidence.StoragePath
        };

        DbContext.Departments.Add(department);
        await DbContext.SaveChangesAsync();

        using var response = await Client.GetAsync(
            $"/api/departments/{department.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var url = json.RootElement
            .GetProperty("logoUrl").GetString();

        Assert.NotNull(url);
        Assert.DoesNotContain("sig=", url);
        Assert.DoesNotContain("expires=", url);

        ClearAuthentication();

        using var direct = await Client.GetAsync(url);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            direct.StatusCode);
    }

    private async Task<byte[]?> ReadPdfEvidence(string key)
    {
        using var scope = Factory.Services.CreateScope();

        var services = scope.ServiceProvider;

        var service = new PdfReportService(
            services.GetRequiredService<IStorageService>(),
            services.GetRequiredService<IWebHostEnvironment>(),
            services.GetRequiredService<IHttpClientFactory>(),
            services.GetRequiredService<ILogger<PdfReportService>>());

        var method = typeof(PdfReportService).GetMethod(
            "GetImageBytesAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        return await (Task<byte[]?>)
            method.Invoke(service, new object[] { key })!;
    }

    [Fact]
    public async Task PdfEvidence_ReadsCorrectNestedFile()
    {
        using var scope = Factory.Services.CreateScope();
        var env = scope.ServiceProvider
            .GetRequiredService<IWebHostEnvironment>();

        const string key = "uploads/18/historical.png";

        var nested = Path.Combine(env.ContentRootPath, key);
        var flat = Path.Combine(
            env.ContentRootPath, "uploads/historical.png");

        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);

        var expected = "nested evidence"u8.ToArray();

        await File.WriteAllBytesAsync(nested, expected);
        await File.WriteAllBytesAsync(
            flat, "wrong flat file"u8.ToArray());

        Assert.Equal(expected, await ReadPdfEvidence(key));
    }

    [Fact]
    public async Task PdfEvidence_RejectsTraversal()
    {
        using var scope = Factory.Services.CreateScope();
        var env = scope.ServiceProvider
            .GetRequiredService<IWebHostEnvironment>();

        Directory.CreateDirectory(
            Path.Combine(env.ContentRootPath, "uploads"));

        await File.WriteAllTextAsync(
            Path.Combine(env.ContentRootPath, "secret.txt"),
            "isolated secret fixture");

        await File.WriteAllTextAsync(
            Path.Combine(env.ContentRootPath, "uploads/secret.txt"),
            "flat fallback must not be used");

        Assert.Null(await ReadPdfEvidence(
            "uploads/../secret.txt"));
    }

    [Fact]
    public async Task PdfEvidence_RejectsSymbolicLink()
    {
        using var scope = Factory.Services.CreateScope();
        var env = scope.ServiceProvider
            .GetRequiredService<IWebHostEnvironment>();

        Directory.CreateDirectory(
            Path.Combine(env.ContentRootPath, "uploads"));

        var outside = Path.Combine(
            env.ContentRootPath, "outside-secret.txt");

        var link = Path.Combine(
            env.ContentRootPath, "uploads/linked-secret.txt");

        await File.WriteAllTextAsync(
            outside, "isolated secret fixture");

        try
        {
            File.CreateSymbolicLink(link, outside);

            Assert.Null(await ReadPdfEvidence(
                "uploads/linked-secret.txt"));
        }
        finally
        {
            File.Delete(link);
        }

        Assert.True(File.Exists(outside));
    }

}
