using AgroVest.API.Hubs;
using AgroVest.API.Middleware;
using AgroVest.Infrastructure.Data;
using AgroVest.Infrastructure.Kafka;
using AgroVest.Infrastructure.Redis;
using AgroVest.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Serilog;
using StackExchange.Redis;
using System.Text;

// ─────────────────────────────────────────────────────────────────────────────
// AgroVest Africa — ASP.NET Core 10 Web API
//
// Production patterns applied from system design studies:
// ─ DoorDash: Redis geo + distributed locks → farm GPS, loan idempotency
// ─ Goldman Sachs: Kafka per-domain topics, idempotency keys → financial safety
// ─ Hotstar: Materialized view caching, circuit breaker → analytics perf
// ─ Flipkart: Atomic Redis DECR → credit pool management
// ─ Twitter: Snowflake IDs, SignalR WebSocket → real-time alerts
// ─────────────────────────────────────────────────────────────────────────────

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteTo.File("logs/agrovest-.log", rollingInterval: RollingInterval.Day)
    .Enrich.FromLogContext()
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

// ─── Database ───
builder.Services.AddDbContext<AgroVestDbContext>(opts =>
    opts.UseNpgsql(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        npgsql => npgsql.UseNetTopologySuite() // PostGIS support
    )
    .UseSnakeCaseNamingConvention()
    .EnableSensitiveDataLogging(builder.Environment.IsDevelopment())
);

// ─── Redis ───
var redisConn = builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379";
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(redisConn));
builder.Services.AddSingleton<ICacheService, RedisCacheService>();

// ─── Kafka ───
builder.Services.AddSingleton<IEventBus, KafkaEventBus>();

// ─── App Services ───
builder.Services.AddHttpClient("anthropic");
builder.Services.AddScoped<INormAgentService, NormAgentService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IFarmService, FarmService>();
builder.Services.AddScoped<ILoanService, LoanService>();

// ── Offline-first Sync Layer ────────────────────────────────────────────────
builder.Services.AddScoped<IConflictResolver, ConflictResolver>();
builder.Services.AddScoped<ISyncService, SyncService>();

// ── Land Survey Module ───────────────────────────────────────────────────────
builder.Services.AddScoped<ISurveyComputationService, SurveyComputationService>();
builder.Services.AddScoped<ISurveyService, SurveyService>();

// ── Email + OTP Module ───────────────────────────────────────────────────────
builder.Services.AddHttpClient();
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddScoped<IOtpService, OtpService>();
builder.Services.AddScoped<ISmsService, SmsService>();

// ── Billing + Approval Module ────────────────────────────────────────────────
builder.Services.AddScoped<IBillingService, BillingService>();
builder.Services.AddScoped<IApprovalService, ApprovalService>();

// ─── JWT Auth ───
var jwtKey = builder.Configuration["Jwt:Secret"] ?? "dev-secret-key-min-32chars-agrovest";
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(opts =>
    {
        opts.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? "agrovest.africa",
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"] ?? "agrovest.clients",
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2)
        };
        // SignalR WebSocket JWT support
        opts.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                var path = ctx.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(token) && path.StartsWithSegments("/hubs"))
                    ctx.Token = token;
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

// ─── CORS ───
var corsOrigins = builder.Configuration.GetSection("CorsOrigins").Get<string[]>()
    ?? ["http://localhost:3000"];
builder.Services.AddCors(opts => opts.AddDefaultPolicy(policy =>
    policy.WithOrigins(corsOrigins)
          .AllowAnyMethod()
          .AllowAnyHeader()
          .AllowCredentials()
));

// ─── Controllers + JSON ───
builder.Services.AddControllers()
    .AddJsonOptions(opts =>
    {
        opts.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    });

// ─── SignalR (Twitter WebSocket pattern) ───
builder.Services.AddSignalR();

// ─── Swagger ───
builder.Services.AddEndpointsApiExplorer();
//builder.Services.AddSwaggerGen(c =>
//{
//    c.SwaggerDoc("v1", new OpenApiInfo
//    {
//        Title = "AgroVest Africa API",
//        Version = "v1",
//        Description = "Agricultural Operating System for Africa — AgriTech + AgriFintech Platform"
//    });
//    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
//    {
//        Type = SecuritySchemeType.Http,
//        Scheme = "bearer",
//        BearerFormat = "JWT"
//    });
//    c.AddSecurityRequirement(new OpenApiSecurityRequirement
//    {
//        [new OpenApiSecurityScheme
//        {
//            Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
//        }] = []
//    });
//});

//// ─── Health Checks ───
//builder.Services.AddHealthChecks()
//    .AddNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")!)
//    .AddRedis(redisConn);
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "AgroVest Africa API",
        Version = "v1",
        Description = "Agricultural Operating System for Africa — AgriTech + AgriFintech Platform"
    });

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });

    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});
// ─── Health Checks ───
builder.Services.AddHealthChecks()
    .AddNpgSql(builder.Configuration.GetConnectionString("DefaultConnection")!)
    .AddRedis(redisConn);
var app = builder.Build();

// ─── Middleware Pipeline ───
app.UseMiddleware<RequestLoggingMiddleware>();
app.UseMiddleware<ExceptionMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "AgroVest API v1"));
}

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<AlertHub>("/hubs/alerts");
app.MapHealthChecks("/health");

// ─── Startup DB migration check ───
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AgroVestDbContext>();
    try
    {
        await db.Database.CanConnectAsync();
        Log.Information("✅ PostgreSQL connected");
    }
    catch (Exception ex)
    {
        Log.Warning("⚠️ DB connection check failed: {Error}", ex.Message);
    }
}

Log.Information("🌾 AgroVest Africa API starting on {Urls}", string.Join(", ", app.Urls));
app.Run();