using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Constants;
using QualiTrack.Data;
using QualiTrack.Helpers;
using QualiTrack.Models;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/users")]
[Authorize]
public class UserController : ControllerBase
{
    private readonly AppDbContext _db;

    public UserController(AppDbContext db)
    {
        _db = db;
    }

    // GET /api/users?role=QualityManager
    [HttpGet]
    [Authorize(Roles = "Admin,QualityManager")]
    public async Task<IActionResult> GetUsers(
        [FromQuery] string? role,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var query = _db.Users
            .Where(u => u.EmailVerified == true)
            .AsQueryable();

        if (!string.IsNullOrEmpty(role))
        {
            var normalizedRole = UserRoles.NormalizeRole(role);
            query = query.Where(u => u.Role == normalizedRole);
        }

        var result = await query
            .OrderBy(u => u.Id)
            .Select(u => new { u.Id, u.FullName, u.Email, u.Role, u.Status })
            .ToPagedResultAsync(pageNumber, pageSize);

        Response.SetPaginationHeaders(result, pageNumber, pageSize);
        return Ok(new { message = "Daftar user berhasil diambil", total = result.TotalCount, data = result.Data });
    }

    // GET /api/users/auditors
    [HttpGet("auditors")]
    [Authorize(Roles = "Admin,QualityManager")]
    public async Task<IActionResult> GetAuditors(
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var result = await _db.Users
            .Where(u => u.EmailVerified == true
                && u.Status == "Active"
                && u.Role == UserRoles.AuditorInternal)
            .OrderBy(u => u.Id)
            .Select(u => new { u.Id, u.FullName, u.Role })
            .ToPagedResultAsync(pageNumber, pageSize);

        Response.SetPaginationHeaders(result, pageNumber, pageSize);
        return Ok(new { message = "Daftar AuditorInternal berhasil diambil", total = result.TotalCount, data = result.Data });
    }

    // GET /api/users/pic-candidates
    [HttpGet("pic-candidates")]
    [Authorize(Roles = "Admin,QualityManager,AuditorInternal")]
    public async Task<IActionResult> GetPicCandidates(
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 1000000)] int? pageNumber = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int? pageSize = null)
    {
        var pics = await _db.Users
            .Where(u => u.EmailVerified == true && u.Status == UserStatus.Active && u.Role == "Auditee")
            .OrderBy(u => u.FullName)
            .ThenBy(u => u.Id)
            .Select(u => new { u.Id, u.FullName })
            .ToPagedResultAsync(pageNumber, pageSize);

        Response.SetPaginationHeaders(pics, pageNumber, pageSize);
        return Ok(new { data = pics.Data });
    }
}
