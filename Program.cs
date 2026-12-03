using QualiTrack.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using QualiTrack.Filters;
using QualiTrack.Services;
using System.Text.Json.Serialization;
using DotNetEnv;
using System.Security.Claims;
using QualiTrack.Constants;
using QualiTrack.Models;

var isTestEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Test";

if (!isTestEnvironment)
{
    Env.Load();
    Env.TraversePath().Load();
}

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

var builder = WebApplication.CreateBuilder(args);

// Override JWT config dari environment variable
if (!isTestEnvironment)
{
    var jwtKey = Environment.GetEnvironmentVariable("JWT_SECRET");
    if (!string.IsNullOrEmpty(jwtKey))
    {
        builder.Configuration["Jwt:Key"] = jwtKey;
    }

    var oauthPw = Environment.GetEnvironmentVariable("OAUTH_PW");
    if (!string.IsNullOrEmpty(oauthPw))
    {
        builder.Configuration["Email:Password"] = oauthPw;
    }

    var postgresDb = Environment.GetEnvironmentVariable("POSTGRES_DB");
    var postgresUser = Environment.GetEnvironmentVariable("POSTGRES_USER");
    var postgresPassword = Environment.GetEnvironmentVariable("POSTGRES_PASSWORD");
    var postgresHost = Environment.GetEnvironmentVariable("POSTGRES_HOST");
    var postgresPort = Environment.GetEnvironmentVariable("POSTGRES_PORT");

    if (!string.IsNullOrEmpty(postgresDb) && !string.IsNullOrEmpty(postgresUser)
    && !string.IsNullOrEmpty(postgresPassword))
    {
        var connectionBuilder = new Npgsql.NpgsqlConnectionStringBuilder(builder.Configuration.GetConnectionString("Supabase"))
        {
            Database = postgresDb,
            Username = postgresUser,
            Password = postgresPassword
        };
        if (!string.IsNullOrWhiteSpace(postgresHost))
            connectionBuilder.Host = postgresHost;
        if (!string.IsNullOrWhiteSpace(postgresPort))
        {
            if (!int.TryParse(postgresPort, out var port) || port is < 1 or > 65535)
                throw new InvalidOperationException("POSTGRES_PORT harus berupa angka antara 1 dan 65535.");
            connectionBuilder.Port = port;
        }
        builder.Configuration["ConnectionStrings:Supabase"] = connectionBuilder.ConnectionString;
    }
}

//DATABASE
var connectionString = builder.Configuration.GetConnectionString("Supabase");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Connection string 'Supabase' is required.");
if (builder.Environment.IsProduction() &&
    string.IsNullOrWhiteSpace(new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Password))
    throw new InvalidOperationException("Production database password is required.");

builder.Services.AddDbContext<AppDbContext>(opt =>
    opt.UseNpgsql(connectionString, npgsqlOptions =>
    {
        npgsqlOptions.CommandTimeout(30);
    })
    .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));

// JWT AUTH
var jwtSigningKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtSigningKey) || jwtSigningKey.StartsWith("${", StringComparison.Ordinal) || Encoding.UTF8.GetByteCount(jwtSigningKey) < 32)
    throw new InvalidOperationException("Jwt:Key must be supplied as a secret of at least 32 bytes.");
if (builder.Environment.IsProduction() &&
    (string.IsNullOrWhiteSpace(builder.Configuration["Email:Password"]) ||
     builder.Configuration["Email:Password"]!.StartsWith("${", StringComparison.Ordinal)))
    throw new InvalidOperationException("Production email password is required.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(opt =>
    {
        opt.TokenValidationParameters = new()
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtSigningKey))
        };
        opt.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var idClaim = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                var roleClaim = context.Principal?.FindFirst(ClaimTypes.Role)?.Value;
                if (!Guid.TryParse(idClaim, out var userId) || string.IsNullOrEmpty(roleClaim))
                {
                    context.Fail("Invalid account claims");
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var user = await db.Users.AsNoTracking()
                    .Where(u => u.Id == userId)
                    .Select(u => new { u.Role, u.Status, u.EmailVerified })
                    .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
                if (user is null || user.Status != UserStatus.Active || !user.EmailVerified ||
                    roleClaim != UserRoles.GetClaimRole(user.Role))
                    context.Fail("Account no longer eligible for this token");
            }
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddMemoryCache();

// Response Compression for faster network transfer
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
});

builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(options =>
{
    options.Level = System.IO.Compression.CompressionLevel.Fastest;
});

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins(
            "http://localhost:5173",
            "https://qualitrack.my.id",
            "https://www.qualitrack.my.id")
              .AllowAnyHeader()
              .AllowAnyMethod()
              .WithExposedHeaders("X-Total-Count", "X-Total-Pages", "X-Current-Page", "X-Page-Size", "Retry-After")
              .AllowCredentials();
    });
});

builder.Services.AddScoped<QualiTrack.Services.IEmailService, QualiTrack.Services.EmailService>();
builder.Services.AddScoped<IQualityScoreService, QualityScoreService>();
builder.Services.AddScoped<IKpiService, KpiService>();
builder.Services.AddScoped<IRecentActivityService, RecentActivityService>();
builder.Services.AddScoped<IAdminActivityService, AdminActivityService>();
builder.Services.AddScoped<ConfigService>();

var isRailway = Environment.GetEnvironmentVariable("RAILWAY_ENVIRONMENT") != null;
var useS3 = isRailway || builder.Configuration["Storage:UseS3"] == "true";
if (useS3)
{
    builder.Services.AddScoped<IStorageService, S3StorageService>();
}
else
{
    builder.Services.AddScoped<IStorageService, LocalStorageService>();
}

builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 10 * 1024 * 1024);

builder.Services.AddScoped<PdfReportService>();
builder.Services.AddScoped<FileValidationService>();
builder.Services.AddScoped<AuthAttemptRateLimitFilter>();

builder.Services.AddHttpClient();

builder.Services.AddControllers()

.AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Add(
        new System.Text.Json.Serialization.JsonStringEnumConverter()
    );
    options.JsonSerializerOptions.ReferenceHandler =
        System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

if (!isTestEnvironment)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    var pending = db.Database.GetPendingMigrations().ToArray();
    Console.WriteLine($"pending migrations count: {pending.Count()}");
    foreach (var m in pending)
        Console.WriteLine($"  - {m}");

    await db.Database.MigrateAsync();
    Console.WriteLine("MigrateAsync done");

    await DbSeeder.SeedAsync(db);
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseWhen(context => !context.Request.Path.StartsWithSegments("/uploads"), branch =>
    branch.UseStaticFiles());
app.UseResponseCompression();
app.UseCors("AllowFrontend");

// Stopwatch middleware
app.Use(async (context, next) =>
{
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    await next();
    stopwatch.Stop();

    var elapsed = stopwatch.ElapsedMilliseconds;
    var path = context.Request.Path;
    var method = context.Request.Method;
    var statusCode = context.Response.StatusCode;

    Console.WriteLine($"[PERF] {method} {path} → {statusCode} | {elapsed}ms");

    // Warning kalau lebih dari 500ms
    if (elapsed > 500)
        Console.WriteLine($"[SLOW] ⚠️ {method} {path} lambat: {elapsed}ms");
});

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();

public partial class Program { }
