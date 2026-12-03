using System.Diagnostics;
using Docnet.Core;
using Docnet.Core.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using QualiTrack.Constants;
using QualiTrack.Models;
using QualiTrack.Services;
using QuestPDF.Infrastructure;
using SkiaSharp;
using Xunit.Abstractions;

namespace QualiTrack.Tests;

[Collection("Performance benchmarks")]
public class PdfAndStoragePerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Pdf_RepresentativeReport_MeasuresGenerationAndPageCount()
    {
        var root = NewRoot();
        try
        {
            QuestPDF.Settings.License = LicenseType.Community;
            var env = new BenchmarkEnvironment(root);
            var storage = new LocalStorageService(env);
            using var image = new SKBitmap(32, 32);
            image.Erase(SKColors.Blue);
            using var encoded = SKImage.FromBitmap(image).Encode(SKEncodedImageFormat.Png, 100);
            var imageBytes = encoded.ToArray();
            await File.WriteAllBytesAsync(Path.Combine(root, "uploads", "evidence.png"), imageBytes);
            var service = new PdfReportService(storage, env, null!, NullLogger<PdfReportService>.Instance);
            var session = ReportFixture();

            for (var i = 0; i < 2; i++) await service.GenerateAuditReport(session);
            var samples = new List<double>();
            byte[] pdf = [];
            for (var i = 0; i < 7; i++)
            {
                var timer = Stopwatch.StartNew();
                pdf = await service.GenerateAuditReport(session);
                timer.Stop();
                samples.Add(timer.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            using var docReader = DocLib.Instance.GetDocReader(pdf, new PageDimensions(1080, 1920));
            Assert.True(docReader.GetPageCount() >= 2);
            Assert.True(pdf.Length > imageBytes.Length);
            output.WriteLine($"PDF responses={session.Responses.Count} findings={session.Findings.Count} pages={docReader.GetPageCount()} bytes={pdf.Length} medianMs={samples[3]:F2} samples=7");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(1024 * 1024)]
    [InlineData(8 * 1024 * 1024)]
    public async Task LocalStorage_DeterministicFile_MeasuresAndPreservesBytes(int size)
    {
        var root = NewRoot();
        try
        {
            var storage = new LocalStorageService(new BenchmarkEnvironment(root));
            var bytes = new byte[size];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i * 31 + 7);
            var samples = new List<double>();
            for (var i = 0; i < 10; i++)
            {
                using var stream = new MemoryStream(bytes);
                var file = new FormFile(stream, 0, size, "file", "fixture.png");
                var timer = Stopwatch.StartNew();
                var key = await storage.UploadFileAsync(file);
                timer.Stop();
                if (i >= 3) samples.Add(timer.Elapsed.TotalMilliseconds);
                Assert.StartsWith("uploads/", key);
                Assert.Equal($"/{key}", storage.GetPresignedUrl(key));
                var path = Path.Combine(root, "uploads", Path.GetFileName(key));
                Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
                await storage.DeleteFileAsync(key);
                Assert.False(File.Exists(path));
            }
            samples.Sort();
            output.WriteLine($"Storage bytes={size} medianUploadMs={samples[3]:F2} samples=7");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static AuditSession ReportFixture()
    {
        var plan = new AuditPlan { Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Standard = "ISO 9001", Title = "Fixture" };
        var schedule = new AuditSchedule { AuditPlan = plan, Department = "Quality", AuditorName = "Auditor", ScheduledDate = new DateTime(2026, 6, 1) };
        var session = new AuditSession { Schedule = schedule, Status = AuditSessionStatus.Completed, Summary = new AuditSummary { Content = "Completed audit summary" } };
        for (var i = 0; i < 35; i++)
        {
            session.Responses.Add(new AuditResponse
            {
                Answer = i % 2 == 0 ? ResponseAnswer.Conform : ResponseAnswer.NotConform,
                ChecklistItem = new ChecklistItem { Question = $"Checklist item {i}: evidence and process reviewed" },
                Evidences = i == 0 ? [new EvidenceFile { StoragePath = "uploads/evidence.png" }] : []
            });
        }
        session.Findings.Add(new Finding
        {
            Title = "Nonconformity", Description = "Finding description", Category = new FindingCategory { Name = DefaultCategories.Major },
            Capa = new CAPA { RootCause = "Cause", CorrectiveAction = "Action" },
            Evidences = [new EvidenceFile { StoragePath = "uploads/evidence.png" }]
        });
        return session;
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"qualitrack_benchmark_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private sealed class BenchmarkEnvironment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "QualiTrack.Tests";
        public string EnvironmentName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
