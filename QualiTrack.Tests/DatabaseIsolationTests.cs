using QualiTrack.Models;
using Xunit;

namespace QualiTrack.Tests;

public class DatabaseIsolationTests : BaseIntegrationTest
{
    [Fact]
    public async Task Database_IsIsolated_EachTestGetsCleanState()
    {
        var department = new Department
        {
            Id = Guid.NewGuid(),
            Name = "Test Department",
            Code = "TEST001",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        DbContext.Departments.Add(department);
        await DbContext.SaveChangesAsync();

        var count = DbContext.Departments.Count();
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Database_SecondTest_AlsoGetsCleanState()
    {
        var count = DbContext.Departments.Count();
        Assert.Equal(0, count);
    }
}
