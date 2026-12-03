using Microsoft.AspNetCore.Http;
using QualiTrack.Services;

namespace QualiTrack.Tests;

public class TestStorageService : IStorageService
{
    private readonly string _basePath;

    public TestStorageService(string basePath)
    {
        _basePath = basePath;
        Directory.CreateDirectory(_basePath);
    }

    public async Task<string> UploadFileAsync(IFormFile file)
    {
        var fileName = $"{Guid.NewGuid()}_{Path.GetFileName(file.FileName)}";
        var filePath = Path.Combine(_basePath, fileName);

        using var stream = File.Create(filePath);
        await file.CopyToAsync(stream);

        return $"test-uploads/{fileName}";
    }

    public Task DeleteFileAsync(string key)
    {
        var fileName = Path.GetFileName(key);
        var filePath = Path.Combine(_basePath, fileName);

        if (File.Exists(filePath))
            File.Delete(filePath);

        return Task.CompletedTask;
    }

    public string GetPresignedUrl(string key, int expiryHours = 24)
    {
        return $"/test-storage/{key}";
    }
}
