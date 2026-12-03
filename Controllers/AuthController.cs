using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using QualiTrack.Data;
using QualiTrack.DTOs;
using QualiTrack.Models;
using QualiTrack.Services;
using QualiTrack.Filters;
using QualiTrack.Constants;

namespace QualiTrack.Controllers;

[ApiController]
[Route("api/auth")]
[ValidateModelAttribute]
public class AuthController(AppDbContext db, IConfiguration config, IEmailService emailService) : ControllerBase
{

    private const int OtpExpiryMinutes = 5;
    private const int ResetTokenExpiryMinutes = 10;
    private const int OtpLength = 4;
    private const int OtpMin = 1000;
    private const int OtpMax = 9999;
    private const int MaxOtpAttempts = 5;
    private const int OtpLockoutMinutes = 15;
    private const string InvalidOtpMessage = "Kode OTP tidak valid atau sudah kadaluarsa.";
    private const string OtpLockedMessage = "Terlalu banyak percobaan. Silahkan coba lagi nanti.";
    private static string HashToken(string token) =>  
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private async Task GenerateAndSendOtpAsync(User user, string email)
    {
        var otp = GenerateSecureOtp();
        user.OtpCode = BCrypt.Net.BCrypt.HashPassword(otp);
        user.OtpExpiry = DateTime.UtcNow.AddMinutes(OtpExpiryMinutes);
        user.OtpAttempts = 0;
        await db.SaveChangesAsync();
        await emailService.SendOtpAsync(email, otp);
    }

    private async Task GenerateAndSendRegistrationOtpAsync(User user, string email)
    {
        var otp = GenerateSecureOtp();
        user.OtpCode = BCrypt.Net.BCrypt.HashPassword(otp);
        user.OtpExpiry = DateTime.UtcNow.AddMinutes(OtpExpiryMinutes);
        user.OtpAttempts = 0;
        await db.SaveChangesAsync();
        await emailService.SendRegistrationOtpAsync(email, otp);
    }

    private async Task<IActionResult?> ValidateOtpAsync(User user, string otp)
    {
        // Lockout
        if (user.OtpLockoutEnd.HasValue && DateTime.UtcNow < user.OtpLockoutEnd.Value)
        {
            return BadRequest(new { message = OtpLockedMessage });
        }

        if (user.OtpCode is null || user.OtpExpiry is null)
        {
            return BadRequest(new { message = InvalidOtpMessage });
        }

        //Kadaluarsa
        if (DateTime.UtcNow > user.OtpExpiry)
        {
            ClearOtp(user);
            await db.SaveChangesAsync();
            return BadRequest(new { message = InvalidOtpMessage });
        }

        if (!BCrypt.Net.BCrypt.Verify(otp, user.OtpCode))
        {
            user.OtpAttempts++;

            if (user.OtpAttempts >= MaxOtpAttempts)
            {
                ClearOtp(user);
                user.OtpLockoutEnd = DateTime.UtcNow.AddMinutes(OtpLockoutMinutes);
                await db.SaveChangesAsync();
                return BadRequest(new { message = OtpLockedMessage });
            }

            await db.SaveChangesAsync();
            return BadRequest(new { message = InvalidOtpMessage });
        }

        return null; //OTP Valid
    }

    private static void ClearOtp(User user)
    {
        user.OtpCode = null;
        user.OtpExpiry = null;
        user.OtpAttempts = 0;
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterRequest req)
    {
        if (!UserRoles.IsValidRole(req.Role))
            return BadRequest(new { message = "Role tidak valid. Pilih: QualityManager, AuditorInternal, Auditee, Admin" });

        if (req.Role == "Admin")
            return BadRequest(new { message = "Role admin tidak dapat didaftarkan secara mandiri. Hubungi administrator sistem. " });

        req = req with { Role = UserRoles.NormalizeRole(req.Role) };

        if (req.Password.Length < 6)
            return BadRequest(new { message = "Password minimal 6 karakter" });

        var existingUser = await db.Users.FirstOrDefaultAsync(u => u.Email == req.Email);
        if (existingUser != null)
        {
            if (existingUser.EmailVerified)
                return BadRequest(new { message = "Email sudah terdaftar" });

            // Daftar ulang sebelum verifikasi: pakai data terbaru dari form (termasuk role)
            existingUser.FullName = req.FullName;
            existingUser.Role = req.Role;
            existingUser.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password);

            await GenerateAndSendRegistrationOtpAsync(existingUser, existingUser.Email);

            return Ok(new
            {
                message = "Email sudah terdaftar tapi belum diverifikasi. Kode OTP baru telah dikirim ke email kamu.",
                email = existingUser.Email
            });
        }

        var user = new User
        {
            Id = Guid.NewGuid(),
            FullName = req.FullName,
            Email = req.Email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            Role = req.Role,
            Status = UserStatus.Pending,
            EmailVerified = false,
            OtpCode = null,
            OtpExpiry = null,
            CreatedAt = DateTime.UtcNow
        };

        db.Users.Add(user);
        await db.SaveChangesAsync();

        await GenerateAndSendRegistrationOtpAsync(user, user.Email);

        return Ok(new
        {
            message = "Registrasi berhasil! Cek email kamu untuk kode verifikasi.",
            email = user.Email
        });
    }

    [ServiceFilter(typeof(AuthAttemptRateLimitFilter))]
    [HttpPost("verify-email")]
    public async Task<IActionResult> VerifyEmail([FromBody] VerifyEmailRequest req)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == req.Email);
        if (user is null || user.EmailVerified)
            return BadRequest(new { message = InvalidOtpMessage });

        var error = await ValidateOtpAsync(user, req.Otp);
        if (error is not null) return error;

        user.EmailVerified = true;
        user.Status = UserStatus.Active;
        ClearOtp(user);
        user.OtpLockoutEnd = null; 
        await db.SaveChangesAsync();

        return Ok(new { message = "Email berhasil diverifikasi! Silakan login." });
    }

    [ServiceFilter(typeof(AuthAttemptRateLimitFilter))]
    [HttpPost("resend-otp")]
    public async Task<IActionResult> ResendOtp([FromBody] ResendOtpRequest req)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == req.Email);

        if (user is not null && !user.EmailVerified)
            await GenerateAndSendOtpAsync(user, user.Email);

        return Ok(new { message = "Kode OTP baru telah dikirim ke email kamu" });

    }

    [HttpPost("login")]
    [ServiceFilter(typeof(AuthAttemptRateLimitFilter))]
    public async Task<IActionResult> Login(LoginRequest req)
    {
        var user = await db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == req.Email);

        if (user is null || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return Unauthorized(new { message = "Email atau password salah" });

        if (!user.EmailVerified)
            return Unauthorized(new { message = "Email belum diverifikasi. Cek inbox email kamu." });

        if (user.Status != UserStatus.Active)
            return Unauthorized(new { message = "Akun tidak aktif. Hubungi administrator"});

        var token = GenerateJwt(user);
        return Ok(new AuthResponse(token, UserRoles.GetClaimRole(user.Role), user.FullName));
    }

    [HttpGet("whoami")]
    [Authorize]
    public IActionResult WhoAmI()
    {
        return Ok(new
        {
            isAuthenticated = User.Identity != null && User.Identity.IsAuthenticated,
            name = User.Identity != null ? User.Identity.Name : null,
            claims = User.Claims.Select(c => new { c.Type, c.Value })
        });
    }

    [HttpPost("logout")]
    public IActionResult Logout()
    {
        return Ok(new { message = "Logout berhasil" });
    }

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest req)
    {
        var userId = Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var user = await db.Users.FindAsync(userId);
        if (user is null) return NotFound(new { message = "User tidak ditemukan" });

        // Sesuai kesepakatan tim, password lama tidak diminta pada flow ini.
        // Konfirmasi password tetap divalidasi di server agar tidak hanya bergantung pada UI.
        if (req.NewPassword != req.ConfirmPassword)
            return BadRequest(new { message = "Password baru dan konfirmasi password tidak sama" });

        var passwordError = ValidatePasswordStrength(req.NewPassword);
        if (passwordError is not null)
            return BadRequest(new { message = passwordError });

        if (BCrypt.Net.BCrypt.Verify(req.NewPassword, user.PasswordHash))
            return BadRequest(new { message = "Password baru tidak boleh sama dengan password lama" });

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        await db.SaveChangesAsync();

        return Ok(new { message = "Password berhasil diubah" });
    }

    [ServiceFilter(typeof(AuthAttemptRateLimitFilter))]
    [HttpPost("forgot-password/request-otp")]
    public async Task<IActionResult> RequestOtp([FromBody] RequestOtpRequest req)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == req.Email);

        if (user is not null)
            await GenerateAndSendOtpAsync(user, user.Email);

        return Ok(new { message = "Kode OTP telah dikirim ke email kamu" });
    }

    [ServiceFilter(typeof(AuthAttemptRateLimitFilter))]
    [HttpPost("forgot-password/verify-otp")]
    public async Task<IActionResult> VerifyOtp([FromBody] VerifyOtpRequest req)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == req.Email);
        if (user is null)
            return BadRequest(new { message = InvalidOtpMessage });

        var error = await ValidateOtpAsync(user, req.Otp);
        if (error is not null) return error;

        var resetToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        user.ResetToken = HashToken(resetToken);
        user.OtpCode = null;
        user.OtpExpiry = DateTime.UtcNow.AddMinutes(ResetTokenExpiryMinutes);
        user.OtpAttempts = 0;
        user.OtpLockoutEnd = null;
        await db.SaveChangesAsync();

        return Ok(new { message = "OTP valid", resetToken });
    }

    [HttpPost("forgot-password/reset")]
    [ServiceFilter(typeof(AuthAttemptRateLimitFilter))]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest req)
    {
        const string invalidResetMessage = "Reset token tidak valid atau sudah kadaluarsa.";

        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == req.Email);
        if (user is null || user.ResetToken is null || user.OtpExpiry is null)
            return BadRequest(new { message = invalidResetMessage });

        if (DateTime.UtcNow > user.OtpExpiry)
            return BadRequest(new { message = invalidResetMessage });

        // Bandingkan token dengat waktu konstan
        var tokenMatches = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(user.ResetToken),
            Encoding.UTF8.GetBytes(HashToken(req.ResetToken ?? "")));

        if (!tokenMatches)
            return BadRequest(new { message = invalidResetMessage });

        if (req.NewPassword.Length < 6)
            return BadRequest(new { message = "Password minimal 6 karakterr" });

        if (req.NewPassword != req.ConfirmPassword)
            return BadRequest(new { message = "Password dan konfirmasi password tidak sama." });

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        user.ResetToken = null;
        ClearOtp(user);
        user.OtpLockoutEnd = null;
        await db.SaveChangesAsync();

        return Ok(new { message = "Password berhasil direset, silakan login" });
    }

    [ServiceFilter(typeof(AuthAttemptRateLimitFilter))]
    [HttpPost("request-email-change-otp")]
    [Authorize]
    public async Task<IActionResult> RequestEmailChangeOtp([FromBody] RequestEmailChangeOtpRequest req)
    {
        var userId = Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var user = await db.Users.FindAsync(userId);
        if (user is null) return NotFound(new { message = "User tidak ditemukan" });

        var emailTaken = await db.Users.AnyAsync(u => u.Email == req.NewEmail && u.Id != userId);
        if (emailTaken) return BadRequest(new { message = "Email sudah digunakan oleh akun lain" });

        user.PendingEmail = req.NewEmail;
        await GenerateAndSendOtpAsync(user, req.NewEmail);

        return Ok(new { message = $"OTP telah dikirim ke {req.NewEmail}. Berlaku 5 menit." });
    }

    [ServiceFilter(typeof(AuthAttemptRateLimitFilter))]
    [HttpPost("verify-email-change")]
    [Authorize]
    public async Task<IActionResult> VerifyEmailChange([FromBody] VerifyEmailChangeRequest req)
    {
        var userId = Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var user = await db.Users.FindAsync(userId);
        if (user is null) return NotFound(new { message = "User tidak ditemukan" });

        if (string.IsNullOrEmpty(user.PendingEmail))
            return BadRequest(new { message = "Tidak ada permintaan ganti email yang aktif" });

        var error = await ValidateOtpAsync(user, req.Otp);
        if (error is not null) return error;

        // Cek ulang: email bisa saja sudah dipakai orang lain sejak OTP diminta
        var emailTaken = await db.Users.AnyAsync(u => u.Email == user.PendingEmail && u.Id != userId);
        if (emailTaken)
        {
            user.PendingEmail = null;
            ClearOtp(user);
            await db.SaveChangesAsync();
            return BadRequest(new { message = "Email sudah digunakan oleh akun lain" });
        }

        user.Email = user.PendingEmail;
        user.PendingEmail = null;
        ClearOtp(user);
        user.OtpLockoutEnd = null;
        await db.SaveChangesAsync();

        return Ok(new { message = "Email berhasil diperbarui", newEmail = user.Email });
    }

    private string GenerateJwt(User user)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]!));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, UserRoles.GetClaimRole(user.Role)),
            new Claim(ClaimTypes.Name, user.FullName)
        };

        var token = new JwtSecurityToken(
            issuer: config["Jwt:Issuer"],
            audience: config["Jwt:Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddDays(7),
            signingCredentials: creds
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string GenerateSecureOtp()
    {
        using var rng = System.Security.Cryptography.RandomNumberGenerator.Create();
        var bytes = new byte[OtpLength];
        rng.GetBytes(bytes);
        var value = BitConverter.ToUInt32(bytes, 0);
        return ((value % (OtpMax - OtpMin + 1)) + OtpMin).ToString();
    }

    /// <summary>
    /// Validasi kekuatan password. Aturannya sengaja dibuat identik dengan checklist
    /// di frontend (change_password_modal.tsx) supaya tidak ada jalur yang lebih longgar:
    /// minimal 8 karakter, kombinasi huruf besar & kecil, angka, dan karakter spesial.
    /// Mengembalikan null jika valid, atau pesan error pertama yang dilanggar.
    /// </summary>
    private static string? ValidatePasswordStrength(string password)
    {
        if (string.IsNullOrWhiteSpace(password))
            return "Password baru wajib diisi";

        if (password.Length < 8)
            return "Password minimal 8 karakter";

        if (!password.Any(char.IsLower) || !password.Any(char.IsUpper))
            return "Password harus mengandung huruf besar dan huruf kecil";

        if (!password.Any(char.IsDigit))
            return "Password harus mengandung angka";

        if (password.All(char.IsLetterOrDigit))
            return "Password harus mengandung karakter spesial";

        return null;
    }
}
