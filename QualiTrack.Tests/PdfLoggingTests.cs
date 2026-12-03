using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using QualiTrack.Services;

namespace QualiTrack.Tests;

public class PdfLoggingTests
{
    [Fact]
    public async Task FailedSignedDownload_LogsStatusWithoutUrlOrToken()
    {
        const string token = "secret-test-signature";
        const string url = "https://example.test/report-image?signature=" + token;
        var logger = new CapturingLogger();
        var service = new PdfReportService(
            new SignedUrlStorage(url), null!,
            new FailingHttpClientFactory(), logger);
        var method = typeof(PdfReportService).GetMethod(
            "GetImageBytesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var result = await (Task<byte[]?>)method.Invoke(service, ["image-key"])!;

        Assert.Null(result);
        Assert.Contains(logger.Messages, message => message.Contains("Forbidden"));
        Assert.DoesNotContain(logger.Messages, message => message.Contains(url) || message.Contains(token));
    }

    private sealed class SignedUrlStorage(string url) : IStorageService
    {
        public Task<string> UploadFileAsync(IFormFile file) => throw new NotSupportedException();
        public Task DeleteFileAsync(string key) => throw new NotSupportedException();
        public string GetPresignedUrl(string key, int expiryHours = 24) => url;
    }

    private sealed class FailingHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new ForbiddenHandler());
    }

    private sealed class ForbiddenHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
    }

    private sealed class CapturingLogger : ILogger<PdfReportService>
    {
        public List<string> Messages { get; } = [];
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
