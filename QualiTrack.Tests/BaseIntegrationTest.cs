using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using QualiTrack.Data;
using Xunit;

namespace QualiTrack.Tests;

public abstract class BaseIntegrationTest : IAsyncLifetime
{
    private TestWebApplicationFactory? _factory;
    private HttpClient? _client;
    private IServiceScope? _scope;
    private AppDbContext? _dbContext;

    protected TestWebApplicationFactory Factory => _factory!;
    protected HttpClient Client => _client!;
    protected AppDbContext DbContext => _dbContext!;

    public async Task InitializeAsync()
    {
        _factory = new TestWebApplicationFactory();
        await _factory.InitializeAsync();
        _client = _factory.CreateClient();
        _scope = _factory.Services.CreateScope();
        _dbContext = _scope.ServiceProvider.GetRequiredService<AppDbContext>();
    }

    protected void AuthenticateAs(string token)
    {
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    protected void ClearAuthentication()
    {
        Client.DefaultRequestHeaders.Authorization = null;
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        _scope?.Dispose();
        if (_factory != null)
        {
            await _factory.DisposeAsync();
        }
    }
}
