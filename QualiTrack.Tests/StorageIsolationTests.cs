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
        Assert.Equal($"/{key}", url);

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
}
