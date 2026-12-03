using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Data;
using QualiTrack.DTOs;
using QualiTrack.Services;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/profile")]
[Authorize]
public class ProfileController : ControllerBase
{
    private readonly IKpiService _kpiService;
    private readonly IRecentActivityService _activityService;
    private readonly AppDbContext _db;
    private readonly IStorageService _storageService;
    private readonly FileValidationService _fileValidation;
    private readonly ILogger<ProfileController> _logger;

    public ProfileController(
        IKpiService kpiService,
        IRecentActivityService activityService,
        AppDbContext db,
        IStorageService storageService,
        FileValidationService fileValidation,
        ILogger<ProfileController> logger)
    {
        _kpiService = kpiService;
        _activityService = activityService;
        _db = db;
        _storageService = storageService;
        _fileValidation = fileValidation;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> GetProfile()
    {
        var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var user = await _db.Users.FindAsync(userId);
        if (user is null)
            return NotFound(new { message = "User tidak ditemukan" });

        return Ok(new ProfileResponseDto
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email,
            Role = user.Role,
            Status = user.Status,
            ProfilePhotoUrl = user.ProfilePhotoUrl
        });
    }

    [HttpPut]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest req)
    {
        var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var user = await _db.Users.FindAsync(userId);
        if (user is null) return NotFound(new
        {
            message = "User tidak ditemukan"
        });

        user.FullName = req.FullName;
        await _db.SaveChangesAsync();

        return Ok(new
        {
            message = "Profil berhasil diupdate",
            data = new
            {
                user.FullName,
                user.Email
            }
        });
    }

    [HttpGet("kpi")]
    public async Task<IActionResult> GetMyKpi()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var kpi = await _kpiService.GetUserKpiAsync(userId);
        if (kpi is null)
        {
            return BadRequest(new { message = "User tidak ditemukan atau role tidak valid untuk KPI" });
        }
        return Ok(kpi);
    }

    [HttpGet("recent-activity")]
    public async Task<IActionResult> GetMyRecentActivity(
        [FromQuery] int limit = 10,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var paginationRequested = pageNumber.HasValue || pageSize.HasValue;
        var size = paginationRequested ? pageSize ?? 10 : limit;
        var number = pageNumber ?? 1;
        var activity = await _activityService.GetUserRecentActivityAsync(userId, size, paginationRequested ? checked((number - 1) * size) : 0);
        if (paginationRequested)
        {
            var totalCount = await _activityService.CountUserRecentActivityAsync(userId);
            Response.Headers["X-Total-Count"] = totalCount.ToString();
            Response.Headers["X-Total-Pages"] = ((int)Math.Ceiling(totalCount / (double)size)).ToString();
            Response.Headers["X-Current-Page"] = number.ToString();
            Response.Headers["X-Page-Size"] = size.ToString();
        }
        return Ok(activity);
    }

    [HttpPost("photo")]
    public async Task<IActionResult> UploadProfilePhoto(IFormFile file)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "File tidak boleh kosong" });

        // Validasi size (max 5MB untuk profile photo)
        const long maxSizeBytes = 5 * 1024 * 1024;
        if (file.Length > maxSizeBytes)
            return BadRequest(new { message = $"Ukuran file maksimal {maxSizeBytes / (1024 * 1024)}MB"});

        // Validasi ContentType
        var allowedTypes = new[] { "image/jpeg", "image/png", "image/jpg" };
        if (!allowedTypes.Contains(file.ContentType))
            return BadRequest(new { message = "File harus berupa gambar (jpg/png/jpeg)"});

        // Validasi ekstensi file
        var allowedExtensions = new[] { ".jpg", ".jpeg", ".png"};
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (string.IsNullOrEmpty(extension) || !allowedExtensions.Contains(extension))
            return BadRequest(new { message = "Ekstensi file tidak valid"});

        var (isValid, validationError) = _fileValidation.Validate(file);
        if (!isValid)
            return BadRequest(new { message = validationError });

        var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var user = await _db.Users.FindAsync(userId);
        if (user is null)
            return NotFound(new { message = "User tidak ditemukan" });

        var oldPhotoUrl = user.ProfilePhotoUrl;
        var photoUrl = await _storageService.UploadFileAsync(file);
        int changed;
        try
        {
            changed = await _db.Users.Where(u => u.Id == userId && u.ProfilePhotoUrl == oldPhotoUrl)
                .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.ProfilePhotoUrl, photoUrl));
        }
        catch
        {
            await DeleteNewPhotoSafely(photoUrl);
            throw;
        }
        if (changed == 0)
        {
            await DeleteNewPhotoSafely(photoUrl);
            return Conflict(new { message = "Foto profil berubah. Silakan coba lagi." });
        }

        if (!string.IsNullOrEmpty(oldPhotoUrl))
            await DeleteIfUnreferenced(oldPhotoUrl);

        return Ok(new { message = "Foto Profil berhasil di upload", url = photoUrl });
    }

    [HttpDelete("photo")]
    public async Task<IActionResult> RemoveProfilePhoto()
    {
        var userId = Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var user = await _db.Users.FindAsync(userId);
        if (user is null)
            return NotFound(new { message = "User tidak ditemukan" });

        if (string.IsNullOrEmpty(user.ProfilePhotoUrl))
            return BadRequest(new { message = "Tidak ada foto profil yang bisa dihapus" });

        var oldPhotoUrl = user.ProfilePhotoUrl;
        var changed = await _db.Users.Where(u => u.Id == userId && u.ProfilePhotoUrl == oldPhotoUrl)
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.ProfilePhotoUrl, (string?)null));
        if (changed == 0)
            return Conflict(new { message = "Foto profil berubah. Silakan coba lagi." });
        await DeleteIfUnreferenced(oldPhotoUrl);

        return Ok(new { message = "Foto profil berhasil dihapus" });
    }

    private async Task DeleteNewPhotoSafely(string key)
    {
        try { await _storageService.DeleteFileAsync(key); }
        catch (Exception ex) { _logger.LogWarning(ex, "Profile photo upload compensation failed"); }
    }

    private async Task DeleteIfUnreferenced(string key)
    {
        var referenced = await _db.Users.AsNoTracking().AnyAsync(u => u.ProfilePhotoUrl == key) ||
            await _db.Departments.AsNoTracking().AnyAsync(d => d.LogoUrl == key) ||
            await _db.EvidenceFiles.AsNoTracking().AnyAsync(e => e.StoragePath == key);
        if (referenced) return;
        try { await _storageService.DeleteFileAsync(key); }
        catch (Exception ex) { _logger.LogWarning(ex, "Committed profile photo update left an orphan file"); }
    }
}
