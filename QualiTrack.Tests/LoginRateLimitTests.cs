using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace QualiTrack.Tests;

public class LoginRateLimitTests : BaseIntegrationTest
{
    [Fact]
    public async Task OtpRateLimit_DoesNotBlockIndependentAccounts()
    {
        var first = $"first-{Guid.NewGuid():N}@test.com";
        var second = $"second-{Guid.NewGuid():N}@test.com";
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK,
                (await Client.PostAsJsonAsync("/api/auth/forgot-password/request-otp", new { email = first })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await Client.PostAsJsonAsync("/api/auth/forgot-password/request-otp", new { email = first })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await Client.PostAsJsonAsync("/api/auth/forgot-password/request-otp", new { email = second })).StatusCode);
    }
    [Fact]
    public async Task Login_IsBoundedPerAccount_AndRecoversAfterWindow()
    {
        var target = $"unknown-{Guid.NewGuid():N}@test.com";
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await Client.PostAsJsonAsync("/api/auth/login", new { email = target, password = "wrong" })).StatusCode);

        using var limited = await Client.PostAsJsonAsync("/api/auth/login", new { email = target, password = "wrong" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(int.Parse(limited.Headers.GetValues("Retry-After").Single()) >= 1);

        using var other = await Client.PostAsJsonAsync("/api/auth/login", new { email = "admin@test.com", password = "test-password" });
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);

        await Task.Delay(1200);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client.PostAsJsonAsync("/api/auth/login", new { email = target, password = "wrong" })).StatusCode);
    }
}
