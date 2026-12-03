using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QualiTrack.Constants;
using QualiTrack.Models;
using Xunit.Abstractions;

namespace QualiTrack.Tests;

[CollectionDefinition("Performance benchmarks", DisableParallelization = true)]
public class PerformanceBenchmarkCollection
{
}

[Collection("Performance benchmarks")]
public class MonthlyReportPerformanceTests(ITestOutputHelper output) : BaseIntegrationTest
{
    [Fact]
    public async Task MonthlyReport_StableResultsAndMeasuredQueries()
    {
        var plan = new AuditPlan { Id = Id(1), Title = "Performance plan", Year = 2026, Standard = "ISO" };
        var checklist = new Checklist { Id = Id(2), Title = "Performance checklist", Standard = "ISO" };
        var item = new ChecklistItem { Id = Id(3), Checklist = checklist, Question = "Conform?" };
        var category = await DbContext.FindingCategories.FirstAsync(c => c.Name == DefaultCategories.Major);
        var status = new CapaStatus { Id = Id(4), Name = "Performance Open", IsActive = true };
        DbContext.Users.AddRange(
            new User { Id = Id(5), FullName = "Auditor", Email = "auditor-perf@test.com", PasswordHash = "unused", Role = "AuditorInternal", EmailVerified = true },
            new User { Id = Id(6), FullName = "Auditee", Email = "auditee-perf@test.com", PasswordHash = "unused", Role = "Auditee", EmailVerified = true });

        for (var i = 0; i < 40; i++)
        {
            var schedule = new AuditSchedule
            {
                Id = Id(100 + i), AuditPlan = plan, Department = "QA",
                ScheduledDate = new DateTime(2026, 6, 1).AddDays(i % 28), AuditorName = "Auditor"
            };
            DbContext.AuditSchedules.Add(schedule);
            if (i >= 30) continue;

            var session = new AuditSession
            {
                Id = Id(200 + i), Schedule = schedule, Checklist = checklist,
                Status = i % 2 == 0 ? AuditSessionStatus.Completed : AuditSessionStatus.InProgress,
                Responses = [new AuditResponse { Id = Id(300 + i), ChecklistItem = item, Answer = i % 2 == 0 ? ResponseAnswer.Conform : ResponseAnswer.NotConform }]
            };
            var finding = new Finding
            {
                Id = Id(400 + i), Session = session, Category = category,
                Title = "Performance finding", Department = "QA"
            };
            DbContext.CAPAs.Add(new CAPA
            {
                Id = Id(500 + i), Finding = finding, Status = status,
                PicId = Factory.TestAdminId, Deadline = new DateOnly(2020, 1, 1)
            });
        }
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var listener = new CommandListener();
        const string url = "/api/dashboard/monthly-report?month=6&year=2026";
        for (var i = 0; i < 5; i++)
        {
            using var warmup = await Client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, warmup.StatusCode);
        }

        var samples = new List<(double LatencyMs, int SqlCount, double SqlMs, int Bytes)>();
        string? stableHash = null;
        for (var i = 0; i < 20; i++)
        {
            using var capture = listener.Capture();
            var timer = Stopwatch.StartNew();
            using var response = await Client.GetAsync(url);
            var body = await response.Content.ReadAsByteArrayAsync();
            timer.Stop();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(body);
            var summary = json.RootElement.GetProperty("summary");
            Assert.Equal(40, summary.GetProperty("totalSchedules").GetInt32());
            Assert.Equal(15, summary.GetProperty("completedAudit").GetInt32());
            Assert.Equal(30, summary.GetProperty("totalCapa").GetInt32());
            Assert.Equal(30, summary.GetProperty("capaOpen").GetInt32());
            Assert.Equal(30, summary.GetProperty("capaOverdue").GetInt32());
            Assert.Equal(40, json.RootElement.GetProperty("schedules").GetArrayLength());
            var canonical = json.RootElement.GetRawText();
            var generated = json.RootElement.GetProperty("generatedAt").GetRawText();
            var formatted = json.RootElement.GetProperty("generatedAtFormatted").GetRawText();
            canonical = canonical.Replace(generated, "null").Replace(formatted, "null");
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
            stableHash ??= hash;
            Assert.Equal(stableHash, hash);
            samples.Add((timer.Elapsed.TotalMilliseconds, capture.Count, capture.DatabaseMs, body.Length));
        }

        Assert.All(samples, sample => Assert.Equal(4, sample.SqlCount));

        static double Percentile(double[] values, double p) => values[(int)Math.Ceiling(p * values.Length) - 1];
        var latencies = samples.Select(s => s.LatencyMs).Order().ToArray();
        var database = samples.Select(s => s.SqlMs).Order().ToArray();
        output.WriteLine($"BENCH monthly-report n=20 warmup=5 rows=40 sessions=30: sqlCount={samples.Min(s => s.SqlCount)}..{samples.Max(s => s.SqlCount)} sqlMedianMs={Percentile(database, .5):F2} latencyMedianMs={Percentile(latencies, .5):F2} latencyP95Ms={Percentile(latencies, .95):F2} bytes={samples.Min(s => s.Bytes)}..{samples.Max(s => s.Bytes)} hash={stableHash}");

        foreach (var (role, userId, email) in new[]
        {
            ("QualityManager", Factory.TestQualityManagerId, "qm@test.com"),
            ("AuditorInternal", Id(5), "auditor-perf@test.com"),
            ("Auditee", Id(6), "auditee-perf@test.com")
        })
        {
            AuthenticateAs(TestAuthHelper.GenerateJwtToken(userId.ToString(), email, role, Id(999).ToString()));
            using var response = await Client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var canonical = json.RootElement.GetRawText()
                .Replace(json.RootElement.GetProperty("generatedAt").GetRawText(), "null")
                .Replace(json.RootElement.GetProperty("generatedAtFormatted").GetRawText(), "null");
            Assert.Equal(stableHash, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        }

        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using (var response = await Client.GetAsync("/api/dashboard/monthly-report?month=7&year=2026"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(0, json.RootElement.GetProperty("summary").GetProperty("totalCapa").GetInt32());
            Assert.Equal(0, json.RootElement.GetProperty("summary").GetProperty("capaOpen").GetInt32());
            Assert.Equal(0, json.RootElement.GetProperty("summary").GetProperty("capaOverdue").GetInt32());
        }
        Assert.Equal(30, await DbContext.CAPAs.CountAsync());

        var terminalStatus = new CapaStatus { Id = Id(7), Name = "Performance Closed", OrderIndex = 99, IsActive = true, IsTerminal = true };
        DbContext.CAPAs.AddRange(
            new CAPA
            {
                Id = Id(600), Finding = new Finding { Id = Id(601), SessionId = Id(200), CategoryId = category.Id, Title = "Terminal finding" },
                Status = terminalStatus, PicId = Factory.TestAdminId, Deadline = new DateOnly(2020, 1, 1)
            },
            new CAPA
            {
                Id = Id(602), Finding = new Finding { Id = Id(603), SessionId = Id(200), CategoryId = category.Id, Title = "No status finding" },
                PicId = Factory.TestAdminId, Deadline = new DateOnly(2020, 1, 1)
            });
        await DbContext.SaveChangesAsync();
        using (var response = await Client.GetAsync(url))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var summary = json.RootElement.GetProperty("summary");
            Assert.Equal(32, summary.GetProperty("totalCapa").GetInt32());
            Assert.Equal(30, summary.GetProperty("capaOpen").GetInt32());
            Assert.Equal(30, summary.GetProperty("capaOverdue").GetInt32());
        }
        Assert.Equal(32, await DbContext.CAPAs.CountAsync());

        await ExplainAsync("SELECT count(*) FROM \"CAPAs\" c JOIN \"Findings\" f ON f.\"Id\" = c.\"FindingId\" JOIN \"CapaStatuses\" s ON s.\"Id\" = c.\"StatusId\" WHERE f.\"SessionId\" IS NOT NULL AND NOT s.\"IsTerminal\"");
        await ExplainAsync("SELECT \"Id\" FROM \"AuditSchedules\" WHERE \"ScheduledDate\" >= TIMESTAMP '2026-06-01' AND \"ScheduledDate\" < TIMESTAMP '2026-07-01'");
        await PrintIndexesAsync();
    }

    private async Task ExplainAsync(string sql)
    {
        var connection = DbContext.Database.GetDbConnection();
        await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "EXPLAIN (ANALYZE, BUFFERS) " + sql;
            await using var reader = await command.ExecuteReaderAsync();
            output.WriteLine("PLAN " + sql);
            while (await reader.ReadAsync()) output.WriteLine(reader.GetString(0));
        }
        finally { await connection.CloseAsync(); }
    }

    private async Task PrintIndexesAsync()
    {
        var connection = DbContext.Database.GetDbConnection();
        await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT tablename, indexname, indexdef FROM pg_indexes WHERE schemaname = 'public' AND tablename IN ('CAPAs', 'Findings', 'AuditSchedules') ORDER BY tablename, indexname";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) output.WriteLine($"INDEX {reader.GetString(0)} {reader.GetString(1)} {reader.GetString(2)}");
        }
        finally { await connection.CloseAsync(); }
    }

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");

    private sealed class CommandListener : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static CommandCapture? _current;
        private readonly IDisposable _allListeners;
        private IDisposable? _commands;

        public CommandListener() => _allListeners = DiagnosticListener.AllListeners.Subscribe(this);

        public CommandCapture Capture()
        {
            var capture = new CommandCapture(() => Volatile.Write(ref _current, null));
            Volatile.Write(ref _current, capture);
            return capture;
        }

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
                _commands = listener.Subscribe(this, name => name == "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted");
        }

        public void OnNext(KeyValuePair<string, object?> item)
        {
            if (item.Value is CommandExecutedEventData data && Volatile.Read(ref _current) is { } capture)
                capture.Add(data.Duration);
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose() { _commands?.Dispose(); _allListeners.Dispose(); }
    }

    private sealed class CommandCapture(Action onDispose) : IDisposable
    {
        public int Count { get; private set; }
        public double DatabaseMs { get; private set; }
        public void Add(TimeSpan duration) { Count++; DatabaseMs += duration.TotalMilliseconds; }
        public void Dispose() => onDispose();
    }
}
