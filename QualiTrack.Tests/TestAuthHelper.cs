using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace QualiTrack.Tests;

public static class TestAuthHelper
{
    private const string TestJwtKey = "test-secret-key-minimum-32-characters-long-for-testing";
    private const string TestIssuer = "QualiTrack";
    private const string TestAudience = "QualiTrack";

    public static string GenerateJwtToken(string userId, string email, string role, string? departmentId = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Email, email),
            new(ClaimTypes.Role, role)
        };

        if (!string.IsNullOrEmpty(departmentId))
        {
            claims.Add(new Claim("DepartmentId", departmentId));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: TestIssuer,
            audience: TestAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: credentials
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static string GenerateAdminToken(Guid? userId = null)
    {
        return GenerateJwtToken(
            userId: (userId ?? Guid.Parse("11111111-1111-1111-1111-111111111111")).ToString(),
            email: "admin@test.com",
            role: "Admin"
        );
    }

    public static string GenerateQualityManagerToken(Guid? userId = null, string? departmentId = null)
    {
        return GenerateJwtToken(
            userId: (userId ?? Guid.Parse("22222222-2222-2222-2222-222222222222")).ToString(),
            email: "qm@test.com",
            role: "QualityManager",
            departmentId: departmentId
        );
    }

    public static string GenerateAuditorToken(string? departmentId = null)
    {
        return GenerateJwtToken(
            userId: Guid.NewGuid().ToString(),
            email: "auditor@test.com",
            role: "AuditorInternal",
            departmentId: departmentId
        );
    }

    public static string GenerateAuditeeToken(string? departmentId = null)
    {
        return GenerateJwtToken(
            userId: Guid.NewGuid().ToString(),
            email: "auditee@test.com",
            role: "Auditee",
            departmentId: departmentId
        );
    }
}
