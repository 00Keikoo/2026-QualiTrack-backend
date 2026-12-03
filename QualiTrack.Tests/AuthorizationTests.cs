using System.Net;
using Xunit;

namespace QualiTrack.Tests;

public class AuthorizationTests : BaseIntegrationTest
{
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
