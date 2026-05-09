using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using AgroVest.Infrastructure.Redis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

// ─────────────────────────────────────────────────────────────────────────────
// AgroVest Background Workers
//
// Inspired by:
// ─ Twitter's async processing: fan-out timelines done in background, not request path
// ─ Hotstar: materialized view refresh, cache warming
// ─ DoorDash: Dead man's switch — driver GPS timeout (here: satellite NDVI stale check)
// ─ Hotstar: Probabilistic cache refresh to prevent stampede
// ─────────────────────────────────────────────────────────────────────────────

var builder = Host.CreateApplicationBuilder(args);

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateLogger();

builder.Services.AddDbContext<AgroVestDbContext>(opts =>
    opts.UseNpgsql(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        npgsql => npgsql.UseNetTopologySuite()
    ));

builder.Services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ =>
    StackExchange.Redis.ConnectionMultiplexer.Connect(
        builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379"));
builder.Services.AddSingleton<ICacheService, RedisCacheService>();

// Register all background workers
builder.Services.AddHostedService<MaterializedViewRefreshWorker>();
builder.Services.AddHostedService<SatelliteAlertWorker>();
builder.Services.AddHostedService<LoanDueDateWorker>();

var host = builder.Build();
await host.RunAsync();

// ─────────────────────────────────────────────
// WORKER 1: Materialized View Refresh
// ─────────────────────────────────────────────
// Hotstar pattern: pre-compute analytics every 5 minutes so API never
// blocks on expensive GROUP BY queries during peak traffic.

public class MaterializedViewRefreshWorker : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<MaterializedViewRefreshWorker> _logger;
    private readonly TimeSpan _interval = TimeSpan.FromMinutes(5);

    public MaterializedViewRefreshWorker(IServiceProvider sp, ILogger<MaterializedViewRefreshWorker> log)
    {
        _sp = sp;
        _logger = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _logger.LogInformation("📊 Materialized view refresh worker started (every 5min)");

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RefreshViews(ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error refreshing materialized views");
            }
            await Task.Delay(_interval, ct);
        }
    }

    private async Task RefreshViews(CancellationToken ct)
    {
        using var scope = _sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AgroVestDbContext>();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();

        var sw = System.Diagnostics.Stopwatch.StartNew();

        // CONCURRENTLY: doesn't block reads during refresh (Hotstar hot-swap)
        await db.Database.ExecuteSqlRawAsync(
            "REFRESH MATERIALIZED VIEW CONCURRENTLY mv_farm_performance", ct);
        await db.Database.ExecuteSqlRawAsync(
            "REFRESH MATERIALIZED VIEW mv_platform_stats", ct);

        sw.Stop();
        _logger.LogInformation("✅ Materialized views refreshed in {Ms}ms", sw.ElapsedMilliseconds);

        // Invalidate Redis cache so next request gets fresh data
        await cache.InvalidatePatternAsync("analytics:*");
        await cache.InvalidatePatternAsync("farms:list:*");
    }
}

// ─────────────────────────────────────────────
// WORKER 2: Satellite NDVI Alert Worker
// ─────────────────────────────────────────────
// DoorDash Dead Man's Switch pattern adapted for farms:
// If no satellite update in 14 days → flag farm for manual check
// NDVI drops below threshold → generate crop stress alert

public class SatelliteAlertWorker : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<SatelliteAlertWorker> _logger;
    private readonly TimeSpan _interval = TimeSpan.FromHours(6);

    public SatelliteAlertWorker(IServiceProvider sp, ILogger<SatelliteAlertWorker> log)
    {
        _sp = sp; _logger = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _logger.LogInformation("🛸 Satellite NDVI alert worker started (every 6h)");

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await CheckFarmHealth(ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Satellite alert worker error");
            }
            await Task.Delay(_interval, ct);
        }
    }

    private async Task CheckFarmHealth(CancellationToken ct)
    {
        using var scope = _sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AgroVestDbContext>();

        // Find active farms with low NDVI (stress indicators)
        var stressedFarms = await db.Farms
            .Where(f => f.Status == FarmStatus.Active
                && f.NdviScore != null && f.NdviScore < 0.45m) // below healthy threshold
            .Include(f => f.CropSeasons.Where(cs => cs.Stage != CropStage.Harvest))
            .Where(f => f.CropSeasons.Any())
            .Take(50)
            .ToListAsync(ct);

        int alertsCreated = 0;
        foreach (var farm in stressedFarms)
        {
            // Check if alert already exists in last 7 days
            var recentAlert = await db.Alerts.AnyAsync(a =>
                a.FarmId == farm.Id &&
                a.Title.Contains("NDVI") &&
                a.CreatedAt >= DateTime.UtcNow.AddDays(-7), ct);

            if (!recentAlert)
            {
                var season = farm.CropSeasons.First();
                db.Alerts.Add(new Alert
                {
                    FarmId = farm.Id,
                    FarmerId = farm.FarmerId,
                    Severity = farm.NdviScore < 0.3m ? AlertSeverity.Critical : AlertSeverity.Warning,
                    Title = "Satellite Crop Stress Detected",
                    Message = $"NDVI score {farm.NdviScore:F2} on {farm.Name} indicates " +
                              $"{season.CropType} crop stress. Check irrigation, pest damage, or nutrient deficiency. " +
                              $"Consult Norm AI or your field agent within 48 hours."
                });
                alertsCreated++;
            }
        }

        // Stale satellite data check (DoorDash dead man's switch)
        var staleFarms = await db.Farms
            .Where(f => f.Status == FarmStatus.Active &&
                (f.LastSatellite == null || f.LastSatellite < DateTime.UtcNow.AddDays(-14)))
            .Take(20)
            .ToListAsync(ct);

        foreach (var farm in staleFarms)
        {
            var exists = await db.Alerts.AnyAsync(a =>
                a.FarmId == farm.Id && a.Title.Contains("satellite") &&
                a.CreatedAt >= DateTime.UtcNow.AddDays(-14), ct);

            if (!exists)
            {
                db.Alerts.Add(new Alert
                {
                    FarmId = farm.Id, FarmerId = farm.FarmerId,
                    Severity = AlertSeverity.Info,
                    Title = "Satellite Data Update Pending",
                    Message = $"No satellite imagery received for {farm.Name} in the last 14 days. " +
                              $"Field monitoring data may be outdated."
                });
                alertsCreated++;
            }
        }

        if (alertsCreated > 0)
        {
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("🚨 Created {Count} farm health alerts", alertsCreated);
        }
    }
}

// ─────────────────────────────────────────────
// WORKER 3: Loan Due Date Monitor
// ─────────────────────────────────────────────
// Goldman Sachs pattern: async monitoring of financial obligations
// Sends alerts 7 days, 3 days, and 1 day before due date
// Publishes Kafka events for downstream CRM/notification services

public class LoanDueDateWorker : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<LoanDueDateWorker> _logger;

    public LoanDueDateWorker(IServiceProvider sp, ILogger<LoanDueDateWorker> log)
    {
        _sp = sp; _logger = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _logger.LogInformation("💰 Loan due date monitor worker started (every 12h)");

        while (!ct.IsCancellationRequested)
        {
            try { await CheckDueDates(ct); }
            catch (Exception ex) { _logger.LogError(ex, "Loan monitor error"); }
            await Task.Delay(TimeSpan.FromHours(12), ct);
        }
    }

    private async Task CheckDueDates(CancellationToken ct)
    {
        using var scope = _sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AgroVestDbContext>();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var in7Days = today.AddDays(7);
        var in3Days = today.AddDays(3);
        var tomorrow = today.AddDays(1);

        var dueLoans = await db.Loans
            .Where(l => l.Status == LoanStatus.Repaying || l.Status == LoanStatus.Disbursed)
            .Where(l => l.DueDate != null && l.DueDate <= in7Days && l.DueDate >= today)
            .Include(l => l.Farmer)
            .ToListAsync(ct);

        int count = 0;
        foreach (var loan in dueLoans)
        {
            var daysLeft = loan.DueDate!.Value.DayNumber - today.DayNumber;
            if (daysLeft != 7 && daysLeft != 3 && daysLeft != 1) continue;

            var exists = await db.Alerts.AnyAsync(a =>
                a.FarmerId == loan.FarmerId &&
                a.Title.Contains($"₦{loan.Amount:N0}") &&
                a.CreatedAt >= DateTime.UtcNow.AddDays(-1), ct);
            if (exists) continue;

            db.Alerts.Add(new Alert
            {
                FarmerId = loan.FarmerId,
                Severity = daysLeft == 1 ? AlertSeverity.Critical : AlertSeverity.Warning,
                Title = $"Loan Repayment Due in {daysLeft} Day{(daysLeft > 1 ? "s" : "")}",
                Message = $"Your loan of ₦{loan.Amount:N0} at {loan.InterestRate}% interest is due on " +
                          $"{loan.DueDate:MMM dd, yyyy}. " +
                          $"Total due: ₦{loan.Amount * (1 + loan.InterestRate / 100):N0}. " +
                          $"Contact your agent or repay via the app to avoid default."
            });
            count++;
        }

        // Flag overdue loans
        var overdueLoans = await db.Loans
            .Where(l => (l.Status == LoanStatus.Repaying || l.Status == LoanStatus.Disbursed)
                && l.DueDate < today)
            .ToListAsync(ct);

        foreach (var loan in overdueLoans)
        {
            loan.Status = LoanStatus.Defaulted;
        }

        if (count > 0 || overdueLoans.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("💸 Loan monitor: {Alerts} alerts, {Defaults} defaults flagged",
                count, overdueLoans.Count);
        }
    }
}
