using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QualiTrack.Data;
using Xunit;
using Xunit.Abstractions;

namespace QualiTrack.Tests;

[Collection("Performance benchmarks")]
public class RuntimePerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void StopwatchTimestamp_ReducesAllocations()
    {
        const int iterations = 100_000;

        static long Baseline()
        {
            var sw = Stopwatch.StartNew();
            sw.Stop();
            return sw.ElapsedMilliseconds;
        }

        static long Optimized()
        {
            var start = Stopwatch.GetTimestamp();
            return (long)Stopwatch.GetElapsedTime(start)
                .TotalMilliseconds;
        }

        static (double Ms, long Bytes) Measure(
            Func<long> action, int count)
        {
            for (int i = 0; i < 1000; i++)
                action();

            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();

            long checksum = 0;

            for (int i = 0; i < count; i++)
                checksum += action();

            var elapsed = Stopwatch.GetElapsedTime(start);
            var allocated =
                GC.GetAllocatedBytesForCurrentThread() - before;

            GC.KeepAlive(checksum);

            return (elapsed.TotalMilliseconds, allocated);
        }

        var baseline = Measure(Baseline, iterations);
        var current = Measure(Optimized, iterations);

        output.WriteLine(
            $"TIMING iterations={iterations} " +
            $"baselineMs={baseline.Ms:F3} " +
            $"baselineBytes={baseline.Bytes} " +
            $"currentMs={current.Ms:F3} " +
            $"currentBytes={current.Bytes}");

        Assert.True(current.Bytes < baseline.Bytes);
    }

    [Fact]
    public void DbContextPool_ResetsTrackedStateBetweenScopes()
    {
        var services = new ServiceCollection();

        services.AddDbContextPool<AppDbContext>(
            o => o.UseNpgsql(
                "Host=127.0.0.1;Port=1;Database=benchmark;" +
                "Username=benchmark;Password=benchmark"),
            poolSize: 1);

        using var provider = services.BuildServiceProvider();

        Guid instanceId;

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            instanceId = db.ContextId.InstanceId;

            db.ChangeTracker.AutoDetectChangesEnabled = false;
            db.ChangeTracker.QueryTrackingBehavior =
                QueryTrackingBehavior.NoTracking;

            db.Attach(new QualiTrack.Models.User());

            Assert.Single(db.ChangeTracker.Entries());
        }

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            Assert.Equal(instanceId, db.ContextId.InstanceId);
            Assert.Empty(db.ChangeTracker.Entries());

            Assert.True(
                db.ChangeTracker.AutoDetectChangesEnabled);

            Assert.Equal(
                QueryTrackingBehavior.TrackAll,
                db.ChangeTracker.QueryTrackingBehavior);

            Assert.Null(db.Database.CurrentTransaction);
        }
    }

    [Fact]
    public void DbContextPool_ConcurrentScopesHaveDistinctContexts()
    {
        var services = new ServiceCollection();

        services.AddDbContextPool<AppDbContext>(
            o => o.UseNpgsql(
                "Host=127.0.0.1;Port=1;Database=benchmark;" +
                "Username=benchmark;Password=benchmark"),
            poolSize: 32);

        using var provider = services.BuildServiceProvider();

        var scopes = Enumerable.Range(0, 40)
            .Select(_ => provider.CreateScope())
            .ToArray();

        try
        {
            var contexts = scopes
                .Select(s => s.ServiceProvider
                    .GetRequiredService<AppDbContext>())
                .ToArray();

            Assert.Equal(
                40,
                contexts.Select(c => c.ContextId.InstanceId)
                    .Distinct().Count());

            for (int i = 0; i < contexts.Length; i++)
            {
                Assert.Same(
                    contexts[i],
                    scopes[i].ServiceProvider
                        .GetRequiredService<AppDbContext>());
            }
        }
        finally
        {
            foreach (var scope in scopes)
                scope.Dispose();
        }
    }

    [Fact]
    public void DbContextPool_MeasuresScopeAllocation()
    {
        const string connection =
            "Host=127.0.0.1;Port=1;Database=benchmark;" +
            "Username=benchmark;Password=benchmark";

        const int iterations = 1000;

        var normalServices = new ServiceCollection();

        normalServices.AddDbContext<AppDbContext>(
            o => o.UseNpgsql(connection));

        var pooledServices = new ServiceCollection();

        pooledServices.AddDbContextPool<AppDbContext>(
            o => o.UseNpgsql(connection), poolSize: 32);

        using var normal = normalServices.BuildServiceProvider();
        using var pooled = pooledServices.BuildServiceProvider();

        static void Exercise(IServiceProvider provider)
        {
            using var scope = provider.CreateScope();

            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            _ = db.Model;
            _ = db.ChangeTracker.Entries().Count();
        }

        static (double Ms, long Bytes) Measure(
            IServiceProvider provider, int count)
        {
            for (int i = 0; i < 100; i++)
                Exercise(provider);

            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();

            for (int i = 0; i < count; i++)
                Exercise(provider);

            var elapsed = Stopwatch.GetElapsedTime(start);

            return (
                elapsed.TotalMilliseconds,
                GC.GetAllocatedBytesForCurrentThread() - before
            );
        }

        for (int round = 1; round <= 5; round++)
        {
            var baseline = Measure(normal, iterations);
            var current = Measure(pooled, iterations);

            output.WriteLine(
                $"CONTEXT round={round} iterations={iterations} " +
                $"baselineMs={baseline.Ms:F3} " +
                $"baselineBytes={baseline.Bytes} " +
                $"pooledMs={current.Ms:F3} " +
                $"pooledBytes={current.Bytes}");
        }
    }
}
