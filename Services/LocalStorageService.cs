using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace QualiTrack.Services;

public class LocalStorageService : IStorageService
{
    private readonly string _uploadPath;
    private readonly byte[] _urlSigningKey;
    
    public LocalStorageService(IWebHostEnvironment env, IConfiguration config)
    {
        _uploadPath = Path.Combine(env.ContentRootPath, "uploads");
        _urlSigningKey = Encoding.UTF8.GetBytes(config["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is required"));
        Directory.CreateDirectory(_uploadPath);
    }

    public async Task<string> UploadFileAsync(IFormFile file)
    {
        var fileName = $"{Guid.NewGuid()}_{Path.GetFileName(file.FileName.Replace('\\', '/'))}";
        var filePath = Path.Combine(_uploadPath, fileName);

        using var stream = new FileStream(filePath, FileMode.Create);
        await file.CopyToAsync(stream);

        return $"uploads/{fileName}";
    }

    public string GetPresignedUrl(string key, int expiryHours = 24)
    {
        if (!TryResolvePath(key, out _))
            throw new ArgumentException("Invalid storage key", nameof(key));
        if (expiryHours is < 1 or > 168)
            throw new ArgumentOutOfRangeException(nameof(expiryHours));
        var expires = DateTimeOffset.UtcNow.AddHours(expiryHours).ToUnixTimeSeconds();
        var signature = WebEncoders.Base64UrlEncode(HMACSHA256.HashData(_urlSigningKey, Encoding.UTF8.GetBytes($"{key}\n{expires}")));
        var encodedKey = string.Join("/", key.Split('/').Select(Uri.EscapeDataString));
        return $"/{encodedKey}?expires={expires}&sig={signature}";
    }

    public bool IsValidAccessUrl(string key, string? expiresText, string? signature)
    {
        if (!TryResolvePath(key, out _) || !long.TryParse(expiresText, out var expires) ||
            string.IsNullOrEmpty(signature) || expires < DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            expires > DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds())
            return false;
        var expected = HMACSHA256.HashData(_urlSigningKey, Encoding.UTF8.GetBytes($"{key}\n{expires}"));
        try { return CryptographicOperations.FixedTimeEquals(expected, WebEncoders.Base64UrlDecode(signature)); }
        catch (FormatException) { return false; }
    }

    public bool TryResolvePath(string key, out string path)
    {
        path = string.Empty;

        if (string.IsNullOrEmpty(key) ||
            !key.StartsWith("uploads/", StringComparison.Ordinal) ||
            key.Length <= 8)
            return false;

        var segments = key[8..].Split('/');

        if (segments.Any(segment =>
            string.IsNullOrEmpty(segment) ||
            segment is "." or ".." ||
            segment.Contains('\\') ||
            segment.Contains('\0') ||
            segment.Contains(':') ||
            segment.Any(char.IsControl)))
            return false;

        try
        {
            var root = Path.GetFullPath(_uploadPath);
            var prefix = Path.TrimEndingDirectorySeparator(root)
                + Path.DirectorySeparatorChar;

            if (new DirectoryInfo(root).LinkTarget != null)
                return false;

            var candidate = root;

            foreach (var segment in segments)
            {
                candidate = Path.Combine(candidate, segment);

                if (new FileInfo(candidate).LinkTarget != null ||
                    new DirectoryInfo(candidate).LinkTarget != null)
                    return false;
            }

            candidate = Path.GetFullPath(candidate);

            if (!candidate.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            path = candidate;
            return true;
        }
        catch (Exception ex) when (
            ex is ArgumentException or IOException or
            UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public async Task DeleteFileAsync(string key)
    {
        if (!TryResolvePath(key, out var filePath))
            throw new ArgumentException("Invalid storage key", nameof(key));

        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
    }
}
