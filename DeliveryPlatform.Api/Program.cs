using DeliveryPlatform.Api.Authorization;
using DeliveryPlatform.Api.Middleware;
using DeliveryPlatform.Api.Services;
using DeliveryPlatform.Data.Auditing;
using DeliveryPlatform.Data.Context;
using DeliveryPlatform.Data.Entities;
using DeliveryPlatform.Data.Interceptors;
using DeliveryPlatform.Data.Interfaces;
using DeliveryPlatform.Data.Seed;
using DeliveryPlatform.Service.Interfaces;
using DeliveryPlatform.Service.Options;
using DeliveryPlatform.Service.Services;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Serilog;
using System.Text;
using DeliveryPlatform.Api.Jobs;
using Hangfire;
var builder = WebApplication.CreateBuilder(args);

// Configure Serilog
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .WriteTo.File(
        path: "Logs/log-.txt",
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 30)
    .CreateLogger();

builder.Host.UseSerilog();

// Add controllers
builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var errors = context.ModelState
                .Where(x => x.Value?.Errors.Count > 0)
                .ToDictionary(
                    x => x.Key,
                    x => x.Value!.Errors
                        .Select(e => e.ErrorMessage)
                        .ToArray());

            return new BadRequestObjectResult(new
            {
                StatusCode = StatusCodes.Status400BadRequest,
                Message = "Validation failed.",
                Errors = errors,
                CorrelationId = context.HttpContext.TraceIdentifier
            });
        };
    });

builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Enter your JWT Access Token."
    });

    options.AddSecurityRequirement(document =>
        new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("Bearer", document)] = []
        });
});

// Configure options
builder.Services.Configure<OrderOptions>(
    builder.Configuration.GetSection("Order"));

builder.Services.Configure<JwtOptions>(
    builder.Configuration.GetSection("Jwt"));

builder.Services.Configure<OtpOptions>(
    builder.Configuration.GetSection("Otp"));

builder.Services.Configure<SeedOptions>(
    builder.Configuration.GetSection("Seed"));

var jwtOptions = builder.Configuration
    .GetSection("Jwt")
    .Get<JwtOptions>()!;

var connectionString =
    builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "DefaultConnection is not configured.");

// Configure JWT Authentication
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,

            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,

            ValidateLifetime = true,

            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtOptions.Key)),

            ClockSkew = TimeSpan.Zero,

            NameClaimType = "sub",
            RoleClaimType = "role"
        };

        // Read the JWT cookie only for Hangfire Dashboard.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (context.Request.Path.StartsWithSegments("/hangfire"))
                {
                    context.Token = context.Request.Cookies[
                        "DeliveryPlatform.Hangfire.AccessToken"];
                }

                return Task.CompletedTask;
            }
        };
    });

// Configure Authorization
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

// Configure Hangfire with SQL Server
builder.Services.AddHangfire(configuration =>
{
    configuration
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UseSqlServerStorage(
            connectionString,
            new SqlServerStorageOptions
            {
                PrepareSchemaIfNecessary = true
            });
});

// Start Hangfire Server
builder.Services.AddHangfireServer();

// Register AppSaveChangesInterceptor
builder.Services.AddScoped<AppSaveChangesInterceptor>();

// Register DbContext
builder.Services.AddDbContext<DeliveryPlatformDbContext>(
    (serviceProvider, options) =>
    {
        options.UseSqlServer(connectionString);

        if (builder.Environment.IsDevelopment())
        {
            options.EnableSensitiveDataLogging();

            options.LogTo(
                message => Log.Information("{EFCoreSQL}", message),
                LogLevel.Information);
        }

        options.AddInterceptors(
            serviceProvider.GetRequiredService<AppSaveChangesInterceptor>());
    });

// Register Services
builder.Services.AddScoped<IStoreService, StoreService>();
builder.Services.AddScoped<IProductService, ProductService>();
builder.Services.AddScoped<ICustomerService, CustomerService>();
builder.Services.AddScoped<IAddressService, AddressService>();
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped<DeclineAbandonedOrdersJob>();
builder.Services.AddScoped<IReportService, ReportService>();
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddSingleton<IClockService, ClockService>();
builder.Services.AddScoped<IJwtTokenService, JwtTokenService>();
builder.Services.AddScoped<ISmsSender, LogSmsSender>();
builder.Services.AddScoped<IOtpSmsJobQueue, OtpSmsJobQueue>();
builder.Services.AddScoped<IAuditScope, AuditScope>();
builder.Services.AddScoped<IOtpService, OtpService>();
builder.Services.AddScoped<IResourceAuthorizationService, ResourceAuthorizationService>();
builder.Services.AddScoped<IRefreshTokenService, RefreshTokenService>();
builder.Services.AddScoped<IAuditHistoryService, AuditHistoryService>();
builder.Services.AddScoped<NightlySalesReportJob>();
builder.Services.AddScoped<INotificationEngine, LogNotificationEngine>();
builder.Services.AddScoped<DailyReportNotificationJob>();
builder.Services.AddScoped<NightlySalesReportOrchestratorJob>();
builder.Services.AddHostedService<StatusHeartbeatService>();
builder.Services.AddScoped<OtpTextJob>();
// Register DataSeeder
builder.Services.AddScoped<IDataSeeder, DataSeeder>();
builder.Services.AddScoped<RefreshTokenCleanupJob>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var recurringJobManager = scope.ServiceProvider
        .GetRequiredService<IRecurringJobManager>();

    recurringJobManager.AddOrUpdate<RefreshTokenCleanupJob>(
        "refresh-token-cleanup",
        job => job.ExecuteAsync(),
        "0 3 * * *",
        new RecurringJobOptions
        {
            TimeZone = TimeZoneInfo.Utc
        });


}// تسجيل مهمة تشغيل التقرير اليومي وربطها بالإشعارات
using (var scope = app.Services.CreateScope())
{
    var recurringJobManager = scope.ServiceProvider
        .GetRequiredService<IRecurringJobManager>();

    recurringJobManager.AddOrUpdate<NightlySalesReportOrchestratorJob>(
        "nightly-sales-report",
        job => job.Execute(),
        "0 2 * * *",
        new RecurringJobOptions
        {
            TimeZone = TimeZoneInfo.Utc
        });
}
// إنشاء Scope للوصول إلى خدمات Hangfire المسجلة
using (var scope = app.Services.CreateScope())
{
    // الحصول على مدير المهام المتكررة من Dependency Injection
    var recurringJobManager = scope.ServiceProvider
        .GetRequiredService<IRecurringJobManager>();

    // تسجيل مهمة رفض الطلبات المعلقة كل 5 دقائق
    recurringJobManager.AddOrUpdate<DeclineAbandonedOrdersJob>(
        "decline-abandoned-orders",
        job => job.ExecuteAsync(),
        "*/5 * * * *");
}
// Run the seeder only when started with: dotnet run -- --reseed
if (args.Contains("--reseed"))
{
    using var scope = app.Services.CreateScope();

    var seeder = scope.ServiceProvider
        .GetRequiredService<IDataSeeder>();

    var orderOptions = scope.ServiceProvider
        .GetRequiredService<IOptions<OrderOptions>>()
        .Value;

    await seeder.ReseedAsync(orderOptions.DeliveryFee);
    return;
}

// Configure HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseSerilogRequestLogging();

app.UseMiddleware<GlobalExceptionMiddleware>();

app.UseAuthentication();
app.UseAuthorization();

// Hangfire Dashboard - Admin only
app.UseHangfireDashboard(
    "/hangfire",
    new DashboardOptions
    {
        Authorization = new[]
        {
            new AdminDashboardAuthorizationFilter()
        }
    });

app.MapControllers();

app.Run();
