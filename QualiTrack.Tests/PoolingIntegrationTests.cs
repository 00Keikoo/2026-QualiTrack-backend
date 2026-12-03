using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QualiTrack.Data;
using Xunit;

namespace QualiTrack.Tests;

[Collection("Performance benchmarks")]
public class PoolingIntegrationTests : BaseIntegrationTest
{
    [Fact]
    public async Task Pooling_CommitAndRollbackPreserveIsolation()
    {
        var userId = Factory.TestQualityManagerId;

        string originalName;

        await using (var scope =
            Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            originalName = await db.Users
                .Where(u => u.Id == userId)
                .Select(u => u.FullName)
                .SingleAsync();
        }

        var committedName = "Pooling committed fixture";
        Guid instanceId;

        await using (var scope =
            Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            instanceId = db.ContextId.InstanceId;

            await using var transaction =
                await db.Database.BeginTransactionAsync();

            var user = await db.Users.SingleAsync(
                u => u.Id == userId);

            user.FullName = committedName;

            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        await using (var scope =
            Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            Assert.Equal(instanceId, db.ContextId.InstanceId);
            Assert.Empty(db.ChangeTracker.Entries());
            Assert.Null(db.Database.CurrentTransaction);

            await using var transaction =
                await db.Database.BeginTransactionAsync();

            var user = await db.Users.SingleAsync(
                u => u.Id == userId);

            Assert.Equal(committedName, user.FullName);

            user.FullName = "Pooling rollback fixture";

            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        await using (var scope =
            Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            Assert.Equal(instanceId, db.ContextId.InstanceId);
            Assert.Empty(db.ChangeTracker.Entries());
            Assert.Null(db.Database.CurrentTransaction);

            var user = await db.Users.SingleAsync(
                u => u.Id == userId);

            Assert.Equal(committedName, user.FullName);

            user.FullName = originalName;

            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Pooling_DiscardedChangesDoNotLeak()
    {
        var userId = Factory.TestQualityManagerId;

        string originalName;
        Guid instanceId;

        await using (var scope =
            Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            instanceId = db.ContextId.InstanceId;

            var user = await db.Users.SingleAsync(
                u => u.Id == userId);

            originalName = user.FullName;

            user.FullName = "Unsaved pooling fixture";

            Assert.True(db.ChangeTracker.HasChanges());
        }

        await using (var scope =
            Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            Assert.Equal(instanceId, db.ContextId.InstanceId);
            Assert.Empty(db.ChangeTracker.Entries());
            Assert.False(db.ChangeTracker.HasChanges());

            var user = await db.Users.SingleAsync(
                u => u.Id == userId);

            Assert.Equal(originalName, user.FullName);
        }
    }

    [Fact]
    public async Task Pooling_ConcurrentRequestsPreserveAuthorization()
    {
        var adminToken = TestAuthHelper.GenerateAdminToken(
            Factory.TestAdminId);

        var qmToken =
            TestAuthHelper.GenerateQualityManagerToken(
                Factory.TestQualityManagerId);

        using var client = Factory.CreateClient();

        async Task Check(
            string? token,
            HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                "/api/admin/users?pageNumber=1&pageSize=10");

            if (token != null)
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue(
                        "Bearer", token);
            }

            using var response =
                await client.SendAsync(request);

            Assert.Equal(expected, response.StatusCode);

            if (expected == HttpStatusCode.OK)
            {
                Assert.True(
                    response.Headers.Contains(
                        "X-Total-Count"));

                Assert.Equal(
                    "1",
                    response.Headers.GetValues(
                        "X-Current-Page").Single());

                Assert.Equal(
                    "10",
                    response.Headers.GetValues(
                        "X-Page-Size").Single());
            }
        }

        for (int round = 0; round < 3; round++)
        {
            var requests = Enumerable.Range(0, 12)
                .SelectMany(_ => new[]
                {
                    Check(adminToken, HttpStatusCode.OK),
                    Check(qmToken, HttpStatusCode.Forbidden),
                    Check(null, HttpStatusCode.Unauthorized)
                });

            await Task.WhenAll(requests);
        }
    }
}
