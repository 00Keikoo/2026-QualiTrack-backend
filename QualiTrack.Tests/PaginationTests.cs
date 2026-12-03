using System.Net;
using System.Text.Json;
using QualiTrack.Models;
using Xunit;

namespace QualiTrack.Tests;

public class PaginationTests : BaseIntegrationTest
{
    [Fact]
    public async Task Departments_WithoutPaginationParams_ReturnsAllItems()
    {
        await SeedDepartments(3);

        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.False(response.Headers.Contains("X-Total-Count"));
        Assert.False(response.Headers.Contains("X-Total-Pages"));
        Assert.False(response.Headers.Contains("X-Current-Page"));
        Assert.False(response.Headers.Contains("X-Page-Size"));

        var content = await response.Content.ReadAsStringAsync();
        var departments = JsonSerializer.Deserialize<JsonElement>(content);

        Assert.True(departments.ValueKind == JsonValueKind.Array);
        Assert.Equal(3, departments.GetArrayLength());
    }

    [Fact]
    public async Task Departments_WithPaginationParams_ReturnsPaginatedItems()
    {
        await SeedDepartments(5);

        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments?pageNumber=1&pageSize=2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.True(response.Headers.Contains("X-Total-Count"));
        Assert.Equal("5", response.Headers.GetValues("X-Total-Count").First());

        Assert.True(response.Headers.Contains("X-Total-Pages"));
        Assert.Equal("3", response.Headers.GetValues("X-Total-Pages").First());

        Assert.True(response.Headers.Contains("X-Current-Page"));
        Assert.Equal("1", response.Headers.GetValues("X-Current-Page").First());

        Assert.True(response.Headers.Contains("X-Page-Size"));
        Assert.Equal("2", response.Headers.GetValues("X-Page-Size").First());

        var content = await response.Content.ReadAsStringAsync();
        var departments = JsonSerializer.Deserialize<JsonElement>(content);

        Assert.True(departments.ValueKind == JsonValueKind.Array);
        Assert.Equal(2, departments.GetArrayLength());
    }

    [Fact]
    public async Task Departments_SecondPage_ReturnsCorrectItems()
    {
        await SeedDepartments(5);

        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments?pageNumber=2&pageSize=2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2", response.Headers.GetValues("X-Current-Page").First());
        Assert.Equal("3", response.Headers.GetValues("X-Total-Pages").First());

        var content = await response.Content.ReadAsStringAsync();
        var departments = JsonSerializer.Deserialize<JsonElement>(content);
        Assert.Equal(2, departments.GetArrayLength());
    }

    [Fact]
    public async Task Departments_OutOfRangePage_ReturnsEmptyArray()
    {
        await SeedDepartments(5);

        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments?pageNumber=10&pageSize=2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("5", response.Headers.GetValues("X-Total-Count").First());
        Assert.Equal("3", response.Headers.GetValues("X-Total-Pages").First());

        var content = await response.Content.ReadAsStringAsync();
        var departments = JsonSerializer.Deserialize<JsonElement>(content);
        Assert.Equal(0, departments.GetArrayLength());
    }

    [Fact]
    public async Task Departments_DefaultParams_UsesDefaultPagination()
    {
        await SeedDepartments(5);

        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments?pageNumber=1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Page-Size"));

        var content = await response.Content.ReadAsStringAsync();
        var departments = JsonSerializer.Deserialize<JsonElement>(content);
        Assert.Equal(5, departments.GetArrayLength());
    }

    [Fact]
    public async Task Departments_AboveMaxPageSize_ReturnsBadRequest()
    {
        await SeedDepartments(5);

        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments?pageNumber=1&pageSize=1000");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Departments_WithInvalidPageNumber_ReturnsBadRequest()
    {
        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments?pageNumber=0&pageSize=10");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Departments_WithInvalidPageSize_ReturnsBadRequest()
    {
        var token = TestAuthHelper.GenerateAdminToken(Factory.TestAdminId);
        AuthenticateAs(token);

        var response = await Client.GetAsync("/api/departments?pageNumber=1&pageSize=0");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task SeedDepartments(int count)
    {
        for (int i = 1; i <= count; i++)
        {
            DbContext.Departments.Add(new Department
            {
                Id = Guid.NewGuid(),
                Name = $"Department {i}",
                Code = $"DEPT{i:D3}",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        }
        await DbContext.SaveChangesAsync();
    }
}
