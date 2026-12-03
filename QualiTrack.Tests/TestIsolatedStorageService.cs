using Microsoft.AspNetCore.Http;
using QualiTrack.Services;

namespace QualiTrack.Tests;

public class TestIsolatedStorageService : IStorageService
{
    private readonly string _testDirectory;

    public TestIsolatedStorageService(string contentRootPath)
    {
        _testDirectory = Path.Combine(contentRootPath, "uploads");
        Directory.CreateDirectory(_testDirectory);
    }

    public async Task<string> UploadFileAsync(IFormFile file)
    {
        var fileName = $"{Guid.NewGuid()}_{Path.GetFileName(file.FileName)}";
        var filePath = Path.Combine(_testDirectory, fileName);

        using var stream = File.Create(filePath);
        await file.CopyToAsync(stream);

        return $"uploads/{fileName}";
    }

    public Task DeleteFileAsync(string key)
    {
        var fileName = Path.GetFileName(key);
        var filePath = Path.Combine(_testDirectory, fileName);

        if (File.Exists(filePath))
            File.Delete(filePath);

        return Task.CompletedTask;
    }

    public string GetPresignedUrl(string key, int expiryHours = 24)
    {
        return $"/{key}";
    }

    public string GetTestDirectory() => _testDirectory;
}
