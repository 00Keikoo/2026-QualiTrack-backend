using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using QualiTrack.DTOs;
using System.Security.Claims;

namespace QualiTrack.Filters;

public sealed class AuthAttemptRateLimitFilter(IConfiguration config) : IAsyncActionFilter
{
    private const int BucketCount = 4096;
    private static readonly Bucket[] LoginBuckets =
        Enumerable.Range(0, BucketCount).Select(_ => new Bucket()).ToArray();

    private static readonly Bucket[] OtpBuckets =
        Enumerable.Range(0, BucketCount).Select(_ => new Bucket()).ToArray();
    private readonly int _loginLimit = Math.Clamp(config.GetValue("AuthRateLimit:LoginAttemptsPerWindow", 10), 1, 100);
    private readonly int _otpLimit = Math.Clamp(config.GetValue("AuthRateLimit:OtpAttemptsPerWindow", 5), 1, 100);
    private readonly TimeSpan _window = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("AuthRateLimit:WindowSeconds", 300), 1, 3600));
    private readonly byte[] _bucketHashKey = Encoding.UTF8.GetBytes(config["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is required"));

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var request = context.ActionArguments.Values.FirstOrDefault();
        var isLogin = request is LoginRequest;
        var identity = request switch
        {
            LoginRequest r => r.Email,
            VerifyEmailRequest r => r.Email,
            ResendOtpRequest r => r.Email,
            RequestOtpRequest r => r.Email,
            VerifyOtpRequest r => r.Email,
            ResetPasswordRequest r => r.Email,
            RequestEmailChangeOtpRequest or VerifyEmailChangeRequest =>
                context.HttpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
            _ => null
        };
        if (identity is null)
        {
            await next();
            return;
        }

        var normalized = (isLogin ? "login:" : "otp:") + identity.Trim().ToUpperInvariant();
        var hash = HMACSHA256.HashData(_bucketHashKey, Encoding.UTF8.GetBytes(normalized));
        var buckets = isLogin ? LoginBuckets : OtpBuckets;
        var bucket = buckets[BitConverter.ToUInt32(hash, 0) % BucketCount];
        var now = DateTimeOffset.UtcNow;
        int retrySeconds = 0;
        lock (bucket)
        {
            if (now >= bucket.ResetAt)
            {
                bucket.ResetAt = now.Add(_window);
                bucket.Count = 0;
            }
            if (bucket.Count >= (isLogin ? _loginLimit : _otpLimit))
                retrySeconds = Math.Max(1, (int)Math.Ceiling((bucket.ResetAt - now).TotalSeconds));
            else
                bucket.Count++;
        }

        if (retrySeconds > 0)
        {
            context.HttpContext.Response.Headers.RetryAfter = retrySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            context.Result = new ObjectResult(new { message = "Terlalu banyak percobaan. Silakan coba lagi nanti." })
            { StatusCode = StatusCodes.Status429TooManyRequests };
            return;
        }

        await next();
    }

    private sealed class Bucket
    {
        public int Count;
        public DateTimeOffset ResetAt;
    }
}
