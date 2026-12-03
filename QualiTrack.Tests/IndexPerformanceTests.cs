using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Models;
using Xunit.Abstractions;

namespace QualiTrack.Tests;

[Collection("Performance benchmarks")]
public class IndexPerformanceTests(
    ITestOutputHelper output) : BaseIntegrationTest
{
    [Fact]
    public async Task CandidateIndexes_PreserveApiContract()
    {
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(
            Factory.TestAdminId));

        var now = DateTime.UtcNow;
        var category = await DbContext.FindingCategories
            .FirstAsync();

        for (int batch = 0; batch < 10; batch++)
        {
            for (int i = 0; i < 1000; i++)
            {
                int n = batch * 1000 + i;

                DbContext.Findings.Add(new Finding
                {
                    Id = Guid.NewGuid(),
                    Title = $"Finding {n}",
                    Department = "QA",
                    CategoryId = category.Id,
                    ReporterId = Factory.TestAdminId,
                    FoundAt = now.AddDays(-(n % 365)),
                    Status = (FindingStatus)(n % 3)
                });

                DbContext.SpcAnalyses.Add(new SpcAnalysis
                {
                    Id = Guid.NewGuid(),
                    ParameterName = $"Product {n % 10}",
                    AnalyzedAt = now.AddDays(-(n % 365)),
                    AnalyzedById = Factory.TestAdminId,
                    Status = "Capable",
                    DataPoints = [1.0, 2.0, 3.0],
                    DataCount = 3
                });
            }

            await DbContext.SaveChangesAsync();
            DbContext.ChangeTracker.Clear();
        }

        await DbContext.Database.ExecuteSqlRawAsync(
            """ANALYZE "Findings" """);

        await DbContext.Database.ExecuteSqlRawAsync(
            """ANALYZE "SpcAnalyses" """);

        string[] urls =
        [
            "/api/findings?pageNumber=1&pageSize=20",
            "/api/findings?pageNumber=10&pageSize=20",
            "/api/findings?status=Open&pageNumber=1&pageSize=20",
            "/api/findings/without-capa?pageNumber=1&pageSize=20",
            "/api/spc/history?period=3m&pageNumber=1&pageSize=20",
            "/api/spc/history?period=all&productName=Product%201&pageNumber=1&pageSize=20",
            "/api/findings",
            "/api/spc/history?period=all"
        ];

        var baseline = new Dictionary<
            string, (string Body, string Headers, double Ms)>();

        foreach (var url in urls)
            baseline[url] = await MeasureAsync(url);

        var writeBefore = await MeasureInsertAsync(now);

        await DbContext.Database.ExecuteSqlRawAsync(
            """
            CREATE INDEX benchmark_findings_date
            ON "Findings" ("FoundAt" DESC, "Id" ASC)
            """);

        await DbContext.Database.ExecuteSqlRawAsync(
            """
            CREATE INDEX benchmark_spc_date
            ON "SpcAnalyses" ("AnalyzedAt" DESC, "Id" ASC)
            """);

        await DbContext.Database.ExecuteSqlRawAsync(
            """ANALYZE "Findings" """);

        await DbContext.Database.ExecuteSqlRawAsync(
            """ANALYZE "SpcAnalyses" """);

        foreach (var url in urls)
        {
            var before = baseline[url];
            var after = await MeasureAsync(url);

            Assert.Equal(before.Body, after.Body);
            Assert.Equal(before.Headers, after.Headers);

            output.WriteLine(
                $"INDEX_BENCH {url} " +
                $"beforeMs={before.Ms:F3} " +
                $"afterMs={after.Ms:F3} contract=PASS");
        }

        var writeAfter = await MeasureInsertAsync(now);

        output.WriteLine(
            $"WRITE_BENCH rows=1000 " +
            $"beforeMs={writeBefore:F3} " +
            $"afterMs={writeAfter:F3}");

        Assert.Equal(10000,
            await DbContext.Findings.CountAsync());

        Assert.Equal(10000,
            await DbContext.SpcAnalyses.CountAsync());
    }

    private async Task<(string Body, string Headers, double Ms)>
        MeasureAsync(string url)
    {
        using (var warmup = await Client.GetAsync(url))
            Assert.Equal(HttpStatusCode.OK, warmup.StatusCode);

        var samples = new List<double>();
        string? expectedBody = null;
        string? expectedHeaders = null;

        int iterations = url.Contains("pageNumber=") ? 7 : 3;

        for (int i = 0; i < iterations; i++)
        {
            var timer = Stopwatch.StartNew();

            using var response = await Client.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();

            timer.Stop();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var json = JsonNode.Parse(body)!;

            if (url.StartsWith("/api/spc/history"))
            {
                json.AsObject().Remove("endDate");
                json.AsObject().Remove("startDate");
            }

            var canonical = json.ToJsonString();

            var headers = string.Join("|",
                response.Headers
                    .Where(h => h.Key.StartsWith("X-"))
                    .OrderBy(h => h.Key)
                    .Select(h => h.Key + "=" +
                        string.Join(",", h.Value)));

            expectedBody ??= canonical;
            expectedHeaders ??= headers;

            Assert.Equal(expectedBody, canonical);
            Assert.Equal(expectedHeaders, headers);

            samples.Add(timer.Elapsed.TotalMilliseconds);
        }

        samples.Sort();

        return (
            expectedBody!,
            expectedHeaders!,
            samples[samples.Count / 2]);
    }

    private async Task<double> MeasureInsertAsync(DateTime now)
    {
        await using var transaction =
            await DbContext.Database.BeginTransactionAsync();

        for (int i = 0; i < 500; i++)
        {
            DbContext.Findings.Add(new Finding
            {
                Id = Guid.NewGuid(),
                Title = "Write benchmark",
                FoundAt = now,
                ReporterId = Factory.TestAdminId
            });

            DbContext.SpcAnalyses.Add(new SpcAnalysis
            {
                Id = Guid.NewGuid(),
                ParameterName = "Write benchmark",
                AnalyzedAt = now,
                AnalyzedById = Factory.TestAdminId,
                DataPoints = [1.0, 2.0, 3.0]
            });
        }

        var timer = Stopwatch.StartNew();
        await DbContext.SaveChangesAsync();
        timer.Stop();

        await transaction.RollbackAsync();
        DbContext.ChangeTracker.Clear();

        return timer.Elapsed.TotalMilliseconds;
    }
}
