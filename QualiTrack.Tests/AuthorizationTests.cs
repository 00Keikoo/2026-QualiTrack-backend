using System.Net;
using Xunit;
using QualiTrack.Constants;

namespace QualiTrack.Tests;

public class AuthorizationTests : BaseIntegrationTest
{
    [Fact]
    public async Task StaleAdminToken_CannotKeepAdminAccessAfterRoleChange()
    {
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        var user = await DbContext.Users.FindAsync(Factory.TestAdminId);
        Assert.NotNull(user);
        user.Role = "Auditee";
        await DbContext.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/departments")).StatusCode);
    }

    [Fact]
    public async Task DisabledUserToken_IsRejectedAtAuthenticationBoundary()
    {
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        var user = await DbContext.Users.FindAsync(Factory.TestAdminId);
        Assert.NotNull(user);
        user.Status = UserStatus.Inactive;
        await DbContext.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/departments")).StatusCode);
    }

    [Fact]
    public async Task DeletedUserToken_IsRejectedAtAuthenticationBoundary()
    {
        AuthenticateAs(TestAuthHelper.GenerateQualityManagerToken(Factory.TestQualityManagerId));
        var user = await DbContext.Users.FindAsync(Factory.TestQualityManagerId);
        Assert.NotNull(user);
        DbContext.Users.Remove(user);
        await DbContext.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/departments")).StatusCode);
    }
    [Fact]
    public async Task ProtectedEndpoint_ReturnsUnauthorized_WhenNoToken()
    {
        ClearAuthentication();

        var response = await Client.GetAsync("/api/departments");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedEndpoint_ReturnsOk_WithValidAdminToken()
    {
        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments");

        Assert.True(
            response.StatusCode == HttpStatusCode.OK ||
            response.StatusCode == HttpStatusCode.NoContent,
            $"Expected OK or NoContent, got {response.StatusCode}"
        );
    }

    [Fact]
    public async Task ProtectedEndpoint_ReturnsOk_WithValidQualityManagerToken()
    {
        var token = TestAuthHelper.GenerateQualityManagerToken(Factory.TestQualityManagerId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments");

        Assert.True(
            response.StatusCode == HttpStatusCode.OK ||
            response.StatusCode == HttpStatusCode.NoContent,
            $"Expected OK or NoContent, got {response.StatusCode}"
        );
    }
}
