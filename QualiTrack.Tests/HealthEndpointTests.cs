using System.Net;
using System.Text.Json;
using System.IO.Compression;
using Xunit;

namespace QualiTrack.Tests;

public class HealthEndpointTests : BaseIntegrationTest
{
    [Fact]
    public async Task Health_ReturnsOk_WithoutAuthentication()
    {
        var response = await Client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var content = await response.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(content);

        Assert.True(json.RootElement.TryGetProperty("status", out var status));
        Assert.Equal("ok", status.GetString());
    }

    [Fact]
    public async Task Health_GzipEncoding_PreservesJson()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        using var response = await Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
        await using var encoded = await response.Content.ReadAsStreamAsync();
        await using var decoded = new GZipStream(encoded, CompressionMode.Decompress);
        using var json = await JsonDocument.ParseAsync(decoded);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
    }
}
