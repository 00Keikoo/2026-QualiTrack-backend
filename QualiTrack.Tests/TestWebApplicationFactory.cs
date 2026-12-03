using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;
using QualiTrack.Data;
using QualiTrack.Services;
using QualiTrack.Constants;
using QualiTrack.Models;

namespace QualiTrack.Tests;

public class TestWebApplicationFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _testDatabaseName;
    private readonly string _testContentRoot;
    private readonly string _effectiveConnectionString;
    private readonly Guid _testAdminId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly Guid _testQualityManagerId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private bool _initialized;

    public Guid TestAdminId => _testAdminId;
    public Guid TestQualityManagerId => _testQualityManagerId;

    public TestWebApplicationFactory()
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        _testDatabaseName = $"qualitrack_test_{Guid.NewGuid():N}";
        _testContentRoot = Path.Combine(Path.GetTempPath(), $"qualitrack_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testContentRoot);
        _effectiveConnectionString = BuildTestConnectionString();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var requiredEnv = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        if (requiredEnv != "Test")
        {
            throw new InvalidOperationException(
                "ASPNETCORE_ENVIRONMENT must be set to 'Test' before starting the test host.");
        }

        builder.UseContentRoot(_testContentRoot);
        builder.UseEnvironment("Test");

        builder.UseSetting("ConnectionStrings:Supabase", _effectiveConnectionString);
        builder.UseSetting("Jwt:Key", "test-secret-key-minimum-32-characters-long-for-testing");
        builder.UseSetting("Jwt:Issuer", "QualiTrack");
        builder.UseSetting("Jwt:Audience", "QualiTrack");
        builder.UseSetting("Email:From", "test@example.com");
        builder.UseSetting("Email:Password", "test-password");
        builder.UseSetting("Email:Host", "smtp.example.com");
        builder.UseSetting("Email:Port", "587");
        builder.UseSetting("Storage:UseS3", "false");
        builder.UseSetting("AuthRateLimit:LoginAttemptsPerWindow", "3");
        builder.UseSetting("AuthRateLimit:WindowSeconds", "1");

        builder.ConfigureServices(services =>
        {
            var keyDirectory = Directory.CreateDirectory(
                Path.Combine(_testContentRoot, "data-protection-keys"));

            services.AddDataProtection()
                .PersistKeysToFileSystem(keyDirectory)
                .UseEphemeralDataProtectionProvider();

            var storageDescriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(IStorageService));
            if (storageDescriptor != null)
                services.Remove(storageDescriptor);

            services.AddScoped<IStorageService, LocalStorageService>();

            var emailDescriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(IEmailService));
            if (emailDescriptor != null)
                services.Remove(emailDescriptor);

            services.AddScoped<IEmailService, TestEmailService>();
        });
    }

    public async Task InitializeAsync()
    {
        await VerifyAndInitializeDatabaseAsync();

    }

    private string BuildTestConnectionString()
    {
        var host = Environment.GetEnvironmentVariable("TEST_POSTGRES_HOST");
        var port = Environment.GetEnvironmentVariable("TEST_POSTGRES_PORT");
        var user = Environment.GetEnvironmentVariable("TEST_POSTGRES_USER");
        var password = Environment.GetEnvironmentVariable("TEST_POSTGRES_PASSWORD");
        var controlMarker = Environment.GetEnvironmentVariable("TEST_POSTGRES_MARKER");

        if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(port) ||
            string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException(
                "Test database isolation guard: TEST_POSTGRES_HOST, TEST_POSTGRES_PORT, TEST_POSTGRES_USER, " +
                "TEST_POSTGRES_PASSWORD are required. Tests must use a dedicated isolated PostgreSQL instance.");
        }

        if (string.IsNullOrEmpty(controlMarker))
        {
            throw new InvalidOperationException(
                "Test database isolation guard: TEST_POSTGRES_MARKER is required to verify test database identity.");
        }

        if (!int.TryParse(port, out var portNum) || portNum <= 0)
        {
            throw new InvalidOperationException(
                $"TEST_POSTGRES_PORT must be a valid positive integer, got: {port}");
        }

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = portNum,
            Database = _testDatabaseName,
            Username = user,
            Password = password,
            Timeout = 30,
            Pooling = false
        };

        return builder.ConnectionString;
    }

    private async Task VerifyAndInitializeDatabaseAsync()
    {
        var controlBuilder = new NpgsqlConnectionStringBuilder(_effectiveConnectionString)
        {
            Database = "postgres",
            Pooling = false
        };

        await using var controlConn = new NpgsqlConnection(controlBuilder.ConnectionString);
        await controlConn.OpenAsync();

        var verifySql = @"
            SELECT
                current_setting('app.test_marker', true) as marker,
                current_user as user,
                current_database() as database";

        await using var verifyCmd = new NpgsqlCommand(verifySql, controlConn);
        await using var reader = await verifyCmd.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
        {
            throw new InvalidOperationException("Database identity verification query returned no results.");
        }

        var actualMarker = reader.GetString(0);
        var actualUser = reader.GetString(1);
        var actualDatabase = reader.GetString(2);
        var expectedMarker = Environment.GetEnvironmentVariable("TEST_POSTGRES_MARKER");
        var expectedUser = new NpgsqlConnectionStringBuilder(_effectiveConnectionString).Username;

        if (string.IsNullOrEmpty(actualMarker) || actualMarker != expectedMarker)
        {
            throw new InvalidOperationException(
                $"Database marker verification failed. Expected '{expectedMarker}', got '{actualMarker}'. " +
                "Cannot proceed with test initialization.");
        }

        if (actualUser != expectedUser)
        {
            throw new InvalidOperationException(
                $"Database user verification failed. Expected '{expectedUser}', got '{actualUser}'. " +
                "Cannot proceed with test initialization.");
        }

        if (actualDatabase != "postgres")
        {
            throw new InvalidOperationException(
                $"Control connection must use 'postgres' database, got '{actualDatabase}'.");
        }

        await reader.CloseAsync();

        var createDbSql = $"CREATE DATABASE \"{_testDatabaseName}\"";
        await using var createCmd = new NpgsqlCommand(createDbSql, controlConn);
        await createCmd.ExecuteNonQueryAsync();
        _initialized = true;

        await controlConn.CloseAsync();

        await using (var scope = Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var actualConn = db.Database.GetDbConnection();
            var actualConnStr = actualConn.ConnectionString;
            var actualDbName = new NpgsqlConnectionStringBuilder(actualConnStr).Database;

            if (actualDbName != _testDatabaseName)
            {
                throw new InvalidOperationException(
                    $"DbContext connection verification failed. Expected database '{_testDatabaseName}', " +
                    $"got '{actualDbName}'.");
            }

            await db.Database.MigrateAsync();
            await SeedTestUsersAsync(db);
        }
    }

    private async Task SeedTestUsersAsync(AppDbContext db)
    {
        if (!await db.Users.AnyAsync(u => u.Id == _testAdminId))
        {
            db.Users.Add(new User
            {
                Id = _testAdminId,
                FullName = "Test Admin",
                Email = "admin@test.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("test-password"),
                Role = "Admin",
                Status = UserStatus.Active,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });
        }

        if (!await db.Users.AnyAsync(u => u.Id == _testQualityManagerId))
        {
            db.Users.Add(new User
            {
                Id = _testQualityManagerId,
                FullName = "Test Quality Manager",
                Email = "qm@test.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("test-password"),
                Role = "QualityManager",
                Status = UserStatus.Active,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
    }

    public new async Task DisposeAsync()
    {
        Exception? dbCleanupException = null;
        Exception? dirCleanupException = null;

        try
        {
            await base.DisposeAsync();
        }
        catch (Exception ex)
        {
            dbCleanupException = ex;
        }


        if (_initialized)
        {
            try
            {
                var controlBuilder = new NpgsqlConnectionStringBuilder(_effectiveConnectionString)
                {
                    Database = "postgres",
                    Pooling = false
                };

                await using var controlConn = new NpgsqlConnection(controlBuilder.ConnectionString);
                await controlConn.OpenAsync();

                var verifySql = @"
                    SELECT
                        current_setting('app.test_marker', true) as marker,
                        current_user as user";

                await using var verifyCmd = new NpgsqlCommand(verifySql, controlConn);
                await using var reader = await verifyCmd.ExecuteReaderAsync();

                if (!await reader.ReadAsync())
                {
                    throw new InvalidOperationException(
                        "Cleanup verification failed: could not verify database identity.");
                }

                var actualMarker = reader.GetString(0);
                var actualUser = reader.GetString(1);
                var expectedMarker = Environment.GetEnvironmentVariable("TEST_POSTGRES_MARKER");
                var expectedUser = new NpgsqlConnectionStringBuilder(_effectiveConnectionString).Username;

                await reader.CloseAsync();

                if (actualMarker != expectedMarker || actualUser != expectedUser)
                {
                    throw new InvalidOperationException(
                        $"Cleanup verification failed. Marker: expected '{expectedMarker}', got '{actualMarker}'. " +
                        $"User: expected '{expectedUser}', got '{actualUser}'. Refusing to delete database.");
                }

                var terminateSql = $@"
                    SELECT pg_terminate_backend(pid)
                    FROM pg_stat_activity
                    WHERE datname = '{_testDatabaseName}' AND pid <> pg_backend_pid()";

                await using var terminateCmd = new NpgsqlCommand(terminateSql, controlConn);
                await terminateCmd.ExecuteNonQueryAsync();

                var dropSql = $"DROP DATABASE IF EXISTS \"{_testDatabaseName}\"";
                await using var dropCmd = new NpgsqlCommand(dropSql, controlConn);
                await dropCmd.ExecuteNonQueryAsync();

                Console.WriteLine($"Deleted test database: {_testDatabaseName}");
            }
            catch (Exception ex)
            {
                dbCleanupException = ex;
                Console.WriteLine($"ERROR during database cleanup: {ex.Message}");
            }
        }

        try
        {
            if (Directory.Exists(_testContentRoot))
            {
                Directory.Delete(_testContentRoot, true);
                Console.WriteLine($"Deleted test content directory: {_testContentRoot}");
            }
        }
        catch (Exception ex)
        {
            dirCleanupException = ex;
            Console.WriteLine($"ERROR during directory cleanup: {ex.Message}");
        }



        if (dbCleanupException != null || dirCleanupException != null)
        {
            var message = "Test cleanup failed: ";
            if (dbCleanupException != null) message += $"Database: {dbCleanupException.Message}. ";
            if (dirCleanupException != null) message += $"Directory: {dirCleanupException.Message}.";
            throw new InvalidOperationException(message);
        }
    }

    Task IAsyncLifetime.DisposeAsync() => DisposeAsync();
}
