using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using AgroVest.Infrastructure.Kafka;
using AgroVest.Infrastructure.Redis;
using AgroVest.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace AgroVest.API.Controllers;

// ─────────────────────────────────────────────
// AUTH CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _auth;
    private readonly IOtpService _otp;
    private readonly ISmsService _sms;
    private readonly AgroVestDbContext _db;

    public AuthController(IAuthService auth, IOtpService otp, ISmsService sms, AgroVestDbContext db)
    {
        _auth = auth;
        _otp = otp;
        _sms = sms;
        _db = db;
    }
    [HttpPost("login")]
    public async Task<ActionResult<ApiResponse<LoginResponse>>> Login([FromBody] LoginRequest req)
    {
        var result = await _auth.LoginAsync(req.Email, req.Password);
        if (result == null) return Unauthorized(ApiResponse<LoginResponse>.Fail("Invalid credentials"));
        return Ok(ApiResponse<LoginResponse>.Ok(result));
    }

    [HttpGet("me"), Authorize]
    public async Task<ActionResult<ApiResponse<UserDto>>> Me()
    {
        var userId = GetUserId();
        var user = await _auth.GetUserAsync(userId);
        if (user == null) return NotFound();
        return Ok(ApiResponse<UserDto>.Ok(user));
    }

    // ── POST /api/auth/register ───────────────────────────────────────────────
    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register([FromBody] RegisterRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.FullName) || string.IsNullOrWhiteSpace(req.Email) ||
            string.IsNullOrWhiteSpace(req.Password) || string.IsNullOrWhiteSpace(req.Role))
            return BadRequest( ApiResponse<object>.Fail("FullName, Email, Password and Role are required."));

        var (user, error) = await _auth.RegisterAsync(req);
        if (error != null)
            return BadRequest( ApiResponse<object>.Fail(error));

        return Ok( ApiResponse<UserDto>.Ok(user!, "Account created successfully. You can now log in."));
    }

    // ── GET /api/auth/users (Admin only) ─────────────────────────────────────
    [HttpGet("users")]
    [Authorize(Roles = "superadmin,admin")]
    public async Task<IActionResult> ListUsers(
        [FromQuery] string? role,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        var users = await _auth.ListUsersAsync(role, search, page, pageSize);
        return Ok( ApiResponse<List<UserDto>>.Ok(users, $"{users.Count} users" ));
    }

    // ── PATCH /api/auth/users/{id} ────────────────────────────────────────────
    [HttpPatch("users/{id:guid}")]
    [Authorize]
    public async Task<IActionResult> UpdateUser(Guid id, [FromBody] UpdateUserRequest req)
    {
        var (user, error) = await _auth.UpdateUserAsync(id, GetUserId(), req);
        if (error != null)
            return BadRequest( ApiResponse<object>.Fail( error));
        return Ok( ApiResponse<UserDto>.Ok(user!, "User updated."));

    }

    // ── PATCH /api/auth/profile (self update) ─────────────────────────────────
    [HttpPatch("profile")]
    [Authorize]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateUserRequest req)
    {
        var (user, error) = await _auth.UpdateUserAsync(GetUserId(), GetUserId(), req);
        if (error != null)
            return BadRequest( ApiResponse<object>.Fail( error));
        return Ok( ApiResponse<UserDto>.Ok(user!, "Profile updated."));
    }

    // ── PATCH /api/auth/users/{id}/active ─────────────────────────────────────
    [HttpPatch("users/{id:guid}/active")]
    [Authorize(Roles = "superadmin,admin")]
    public async Task<IActionResult> SetActive(Guid id, [FromBody] bool active)
    {
        var ok = await _auth.SetActiveAsync(id, GetUserId(), active);
        return ok
            ? Ok( ApiResponse<object>.Ok(new { }, active ? "User activated." : "User deactivated."))
            : Forbid();
    }

    // ── POST /api/auth/users/{id}/reset-password (admin) ─────────────────────
    [HttpPost("users/{id:guid}/reset-password")]
    [Authorize(Roles = "superadmin,admin")]
    public async Task<IActionResult> AdminResetPassword(Guid id, [FromBody] string newPassword)
    {
        var ok = await _auth.ResetPasswordAsync(id, GetUserId(), newPassword);
        return ok
            ? Ok( ApiResponse<object>.Fail("Password reset successfully."))
            : BadRequest( ApiResponse<object>.Ok(null!, "Failed. Password must be 8+ characters."));
    }

    // ── POST /api/auth/send-otp ───────────────────────────────────────────────
    [HttpPost("send-otp")]
    [AllowAnonymous]
    public async Task<IActionResult> SendOtp([FromBody] SendOtpRequest req)
    {
        if (!Enum.TryParse<OtpPurpose>(req.Purpose, true, out var purpose))
            return BadRequest( ApiResponse<object>.Fail( "Invalid purpose."));
        var (sent, error) = await _otp.SendOtpAsync(req.Email, purpose);
        return sent
            ? Ok( ApiResponse<object>.Ok(new { }, $"OTP sent to {req.Email}"))
            : BadRequest( ApiResponse<object>.Fail( error ?? "Failed"));
    }

    // ── POST /api/auth/verify-otp ─────────────────────────────────────────────
    [HttpPost("verify-otp")]
    [AllowAnonymous]
    public async Task<IActionResult> VerifyOtp([FromBody] VerifyOtpRequest req)
    {
        if (!Enum.TryParse<OtpPurpose>(req.Purpose, true, out var purpose))
            return BadRequest( ApiResponse<object>.Fail( "Invalid purpose."));

        var (valid, error) = await _otp.VerifyOtpAsync(req.Email, req.Code, purpose);
        if (!valid) return BadRequest( ApiResponse<object>.Fail( error ?? "Invalid OTP"));

        // Mark user as email-verified
        if (purpose == OtpPurpose.EmailVerification)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == req.Email.ToLower());
            if (user != null) { user.IsActive = true; user.UpdatedAt = DateTime.UtcNow; await _db.SaveChangesAsync(); }
        }
        return Ok( ApiResponse<object>.Ok(new { verified = true }, "OTP verified."));
    }

    // ── POST /api/auth/forgot-password ────────────────────────────────────────
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest req)
    {
        await _otp.SendPasswordResetOtpAsync(req.Email);
        return Ok( ApiResponse<object>.Ok(new { },
            "If an account exists for this email, a reset code has been sent."));
    }

    // ── POST /api/auth/reset-password (with OTP) ──────────────────────────────
    [HttpPost("reset-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ResetPasswordWithOtp([FromBody] ResetPasswordWithOtpRequest req)
    {
        var (ok, error) = await _otp.ResetPasswordWithOtpAsync(req.Email, req.Code, req.NewPassword);
        return ok
            ? Ok( ApiResponse<object>.Ok(new { }, "Password reset. You can now log in."))
            : BadRequest( ApiResponse<object>.Fail( error ?? "Failed"));
    }

    // ── POST /api/auth/send-invite (Admin) ────────────────────────────────────
    [HttpPost("send-invite")]
    [Authorize(Roles = "superadmin,admin")]
    public async Task<IActionResult> SendInvite([FromBody] SendInviteRequest req)
    {
        var baseUrl = $"{Request.Scheme}://{Request.Host}";
        var (sent, error) = await _otp.SendInviteAsync(GetUserId(), req, baseUrl);
        return sent
            ? Ok( ApiResponse<object>.Ok(new { email = req.ToEmail, role = req.Role },
                $"Invitation sent to {req.ToEmail}"))
            : BadRequest( ApiResponse<object>.Fail(error ?? "Failed"));
    }

    // ── POST /api/auth/accept-invite ──────────────────────────────────────────
    [HttpPost("accept-invite")]
    [AllowAnonymous]
    public async Task<IActionResult> AcceptInvite([FromBody] AcceptInviteRequest req)
    {
        var (user, error) = await _otp.AcceptInviteAsync(req);
        return user != null
            ? Ok( ApiResponse<UserDto>.Ok(user, "Account created. You can now log in."))
            : BadRequest( ApiResponse<object>.Fail( error ?? "Failed"));
    }

    // ── GET /api/auth/invite-info?token=... ───────────────────────────────────
    [HttpGet("invite-info")]
    [AllowAnonymous]
    public async Task<IActionResult> InviteInfo([FromQuery] string token)
    {
        var otp = await _db.Set<OtpToken>()
            .Include(o => o.InvitedByUser)
            .FirstOrDefaultAsync(o => o.InviteCode == token && !o.IsUsed);

        if (otp == null || otp.ExpiresAt < DateTime.UtcNow)
            return BadRequest( ApiResponse<object>.Fail( "Invalid or expired invitation."));

        return Ok( ApiResponse<object>.Ok(new
        {
            email = otp.Email,
            role = otp.Role ?? "Farmer",
            inviterName = otp.InvitedByUser?.FullName ?? "AgroVest Admin",
            expiresAt = otp.ExpiresAt,
        }, "Invite info"));
    }

    // ── POST /api/auth/send-sms-otp ───────────────────────────────────────────
    [HttpPost("send-sms-otp")]
    [AllowAnonymous]
    public async Task<IActionResult> SendSmsOtp([FromBody] SendSmsOtpRequest req)
    {
        if (!Enum.TryParse<OtpPurpose>(req.Purpose, true, out var purpose))
            return BadRequest(ApiResponse<object>.Fail("Invalid purpose."));

        var normalised = SmsService.NormalisePhone(req.Phone);
        if (string.IsNullOrEmpty(normalised))
            return BadRequest(ApiResponse<object>.Fail("Invalid phone number format."));

        var (sent, error) = await _sms.SendOtpAsync(normalised, purpose);
        return sent
            ? Ok( ApiResponse<object>.Ok(new { phone = normalised }, $"SMS code sent to {normalised}"))
            : BadRequest(ApiResponse<object>.Fail(error ?? "Failed to send SMS"));
    }

    // ── POST /api/auth/verify-sms-otp ─────────────────────────────────────────
    [HttpPost("verify-sms-otp")]
    [AllowAnonymous]
    public async Task<IActionResult> VerifySmsOtp([FromBody] VerifySmsOtpRequest req)
    {
        if (!Enum.TryParse<OtpPurpose>(req.Purpose, true, out var purpose))
            return BadRequest( ApiResponse<object>.Fail( "Invalid purpose."));

        var normalised = SmsService.NormalisePhone(req.Phone);
        var (valid, error) = await _sms.VerifyOtpAsync(normalised, req.Code, purpose);

        if (!valid)
            return BadRequest( ApiResponse<object>.Fail(error ?? "Invalid SMS code"));

        return Ok( ApiResponse<object>.Ok(new { verified = true }, "Phone verified."));
    }

    private Guid GetUserId() =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}

// ─────────────────────────────────────────────
// FARMS CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/farms")]
[Authorize]
public class FarmsController : ControllerBase
{
    private readonly AgroVestDbContext _db;
    private readonly ICacheService _cache;
    private readonly IEventBus _events;

    public FarmsController(AgroVestDbContext db, ICacheService cache, IEventBus events)
    {
        _db = db;
        _cache = cache;
        _events = events;
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<FarmPerformanceDto>>>> GetFarms(
        [FromQuery] string? state, [FromQuery] string? lga, [FromQuery] string? status,
        [FromQuery] string? search, [FromQuery] string sortBy = "name",
        [FromQuery] bool desc = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var cacheKey = $"farms:list:{state}:{lga}:{status}:{search}:{sortBy}:{desc}:{page}:{pageSize}";
        var cached = await _cache.GetAsync<PagedResult<FarmPerformanceDto>>(cacheKey);
        if (cached != null) return Ok(ApiResponse<PagedResult<FarmPerformanceDto>>.Ok(cached));

        // Query from materialized view — Hotstar perf pattern
        var q = _db.FarmPerformanceViews.AsQueryable();

        if (!string.IsNullOrEmpty(state)) q = q.Where(f => f.State == state);
        if (!string.IsNullOrEmpty(lga)) q = q.Where(f => f.Lga == lga);
        if (!string.IsNullOrEmpty(status)) q = q.Where(f => f.FarmStatus == status.ToLower());
        if (!string.IsNullOrEmpty(search))
            q = q.Where(f => EF.Functions.ILike(f.FarmName, $"%{search}%") ||
                              EF.Functions.ILike(f.FarmerName, $"%{search}%"));

        q = (sortBy.ToLower(), desc) switch
        {
            ("revenue", true) => q.OrderByDescending(f => f.TotalRevenue),
            ("revenue", false) => q.OrderBy(f => f.TotalRevenue),
            ("ndvi", true) => q.OrderByDescending(f => f.NdviScore),
            ("ndvi", false) => q.OrderBy(f => f.NdviScore),
            ("size", true) => q.OrderByDescending(f => f.SizeHectares),
            ("size", false) => q.OrderBy(f => f.SizeHectares),
            ("profit", true) => q.OrderByDescending(f => f.NetProfit),
            ("profit", false) => q.OrderBy(f => f.NetProfit),
            (_, true) => q.OrderByDescending(f => f.FarmName),
            _ => q.OrderBy(f => f.FarmName)
        };

        var total = await q.CountAsync();
        var items = await q.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(f => new FarmPerformanceDto(
                f.FarmId, f.FarmName, f.FarmerName, f.State, f.Lga,
                f.SizeHectares, f.NdviScore, f.FarmStatus,
                f.TotalSeasons, f.AvgYieldKg, f.TotalRevenue,
                f.TotalCosts, f.NetProfit, f.AvgMarginPct, f.CompletedSeasons))
            .ToListAsync();

        var result = PagedResult<FarmPerformanceDto>.Create(items, total, page, pageSize);
        await _cache.SetAsync(cacheKey, result, TimeSpan.FromMinutes(5));
        return Ok(ApiResponse<PagedResult<FarmPerformanceDto>>.Ok(result));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<FarmDto>>> GetFarm(Guid id)
    {
        var farm = await _db.Farms
            .Include(f => f.Farmer)
            .Include(f => f.Cluster)
            .Include(f => f.CropSeasons.OrderByDescending(cs => cs.PlantedDate).Take(5))
            .FirstOrDefaultAsync(f => f.Id == id);

        if (farm == null) return NotFound(ApiResponse<FarmDto>.Fail("Farm not found"));

        return Ok(ApiResponse<FarmDto>.Ok(MapFarm(farm)));
    }

    [HttpGet("{id:guid}/weather")]
    public async Task<ActionResult<ApiResponse<List<WeatherDto>>>> GetWeather(
        Guid id, [FromQuery] int days = 7)
    {
        var from = DateTime.UtcNow.AddDays(-days);
        var readings = await _db.WeatherReadings
            .Where(w => w.FarmId == id && w.RecordedAt >= from)
            .OrderByDescending(w => w.RecordedAt)
            .Select(w => new WeatherDto(w.FarmId, w.RecordedAt, w.TemperatureC,
                w.HumidityPct, w.RainfallMm, w.WindSpeedKph, w.UvIndex, w.Source))
            .ToListAsync();
        return Ok(ApiResponse<List<WeatherDto>>.Ok(readings));
    }

    [HttpPost, Authorize(Roles = "farmer,admin")]
    public async Task<ActionResult<ApiResponse<FarmDto>>> CreateFarm([FromBody] CreateFarmRequest req)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var farm = new Farm
        {
            FarmerId = userId,
            ClusterId = req.ClusterId,
            Name = req.Name,
            SizeHectares = req.SizeHectares,
            Latitude = req.Latitude,
            Longitude = req.Longitude,
            State = req.State,
            Lga = req.Lga,
            SoilType = req.SoilType
        };

        _db.Farms.Add(farm);
        await _db.SaveChangesAsync();

        // Cache farm GPS for geo-queries (DoorDash pattern)
        if (req.Latitude.HasValue && req.Longitude.HasValue)
            await _cache.GeoAddFarmAsync(farm.Id, req.Longitude.Value, req.Latitude.Value);

        await _cache.InvalidatePatternAsync("farms:list:*");

        var created = await _db.Farms.Include(f => f.Farmer).FirstAsync(f => f.Id == farm.Id);
        return CreatedAtAction(nameof(GetFarm), new { id = farm.Id },
            ApiResponse<FarmDto>.Ok(MapFarm(created)));
    }

    private static FarmDto MapFarm(Farm f) => new(
        f.Id, f.FarmerId, f.Farmer?.FullName ?? "",
        f.Name, f.SizeHectares, f.Status.ToString(),
        f.Latitude, f.Longitude,
        f.State, f.Lga, f.SoilType, f.NdviScore, f.LastSatellite,
        f.Cluster?.Name, f.CreatedAt,
        f.CropSeasons.Select(cs => new CropSeasonDto(
            cs.Id, cs.FarmId, cs.CropType, cs.Variety, cs.Stage.ToString(),
            cs.PlantedDate, cs.ExpectedHarvest, cs.PlantedArea,
            cs.ExpectedYieldKg, cs.ActualYieldKg, cs.InputCost, cs.Revenue, cs.ProfitMargin
        )).ToList()
    );
}

// ─────────────────────────────────────────────
// LOANS CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/loans")]
[Authorize]
public class LoansController : ControllerBase
{
    private readonly AgroVestDbContext _db;
    private readonly ICacheService _cache;
    private readonly IEventBus _events;

    public LoansController(AgroVestDbContext db, ICacheService cache, IEventBus events)
    {
        _db = db;
        _cache = cache;
        _events = events;
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<LoanDto>>>> GetLoans(
        [FromQuery] string? status, [FromQuery] Guid? farmerId,
        [FromQuery] decimal? minAmount, [FromQuery] decimal? maxAmount,
        [FromQuery] string sortBy = "created", [FromQuery] bool desc = true,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var q = _db.Loans
            .Include(l => l.Farmer)
            .Include(l => l.Cluster)
            .AsQueryable();

        if (!string.IsNullOrEmpty(status)) q = q.Where(l => l.Status.ToString().ToLower() == status.ToLower());
        if (farmerId.HasValue) q = q.Where(l => l.FarmerId == farmerId);
        if (minAmount.HasValue) q = q.Where(l => l.Amount >= minAmount);
        if (maxAmount.HasValue) q = q.Where(l => l.Amount <= maxAmount);

        q = (sortBy.ToLower(), desc) switch
        {
            ("amount", true) => q.OrderByDescending(l => l.Amount),
            ("amount", false) => q.OrderBy(l => l.Amount),
            ("score", true) => q.OrderByDescending(l => l.CombinedScore),
            ("score", false) => q.OrderBy(l => l.CombinedScore),
            (_, true) => q.OrderByDescending(l => l.CreatedAt),
            _ => q.OrderBy(l => l.CreatedAt)
        };

        var total = await q.CountAsync();
        var items = await q.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new LoanDto(
                l.Id, l.FarmerId, l.Farmer.FullName,
                l.Cluster != null ? l.Cluster.Name : null,
                l.Amount, l.InterestRate, l.Status.ToString(),
                l.MlCreditScore, l.SocialScore, l.CombinedScore,
                l.DisbursedAt, l.DueDate, l.CreatedAt))
            .ToListAsync();

        return Ok(ApiResponse<PagedResult<LoanDto>>.Ok(
            PagedResult<LoanDto>.Create(items, total, page, pageSize)));
    }

    [HttpPost]
    public async Task<ActionResult<ApiResponse<LoanDto>>> ApplyForLoan([FromBody] CreateLoanRequest req)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

        // Goldman Sachs idempotency check — prevents double application
        var lockToken = Guid.NewGuid().ToString();
        var lockAcquired = await _cache.AcquireLockAsync($"loan:apply:{req.IdempotencyKey}", lockToken, TimeSpan.FromSeconds(30));
        if (!lockAcquired)
            return Conflict(ApiResponse<LoanDto>.Fail("Duplicate request detected. Loan application already in progress."));

        try
        {
            if (await _db.Loans.AnyAsync(l => l.IdempotencyKey == req.IdempotencyKey))
                return Conflict(ApiResponse<LoanDto>.Fail("Loan application already submitted with this key."));

            // Simple ML score simulation (in prod: call Python ML service)
            var farmerLoans = await _db.Loans.Where(l => l.FarmerId == userId).ToListAsync();
            var mlScore = farmerLoans.Count switch
            {
                0 => 50m, // new farmer baseline
                _ => farmerLoans.Where(l => l.Status == LoanStatus.Completed).Count() * 10m +
                     Math.Min(50m, farmerLoans.Count * 5m)
            };
            mlScore = Math.Min(100m, mlScore);

            // Social score from cooperative membership
            var member = await _db.CooperativeMembers
                .Include(m => m.Cluster)
                .FirstOrDefaultAsync(m => m.UserId == userId && m.ClusterId == req.ClusterId);
            var socialScore = member?.IsGuarantor == true ? 85m : (member != null ? 70m : 40m);

            var loan = new Loan
            {
                FarmerId = userId,
                ClusterId = req.ClusterId,
                CropSeasonId = req.CropSeasonId,
                Amount = req.Amount,
                MlCreditScore = mlScore,
                SocialScore = socialScore,
                IdempotencyKey = req.IdempotencyKey,
                Status = LoanStatus.Pending
            };

            _db.Loans.Add(loan);
            await _db.SaveChangesAsync();

            // Publish Kafka event (Goldman Sachs per-domain queue)
            await _events.PublishAsync(KafkaTopics.Loans, userId.ToString(),
                new LoanEvent(loan.Id, userId, req.Amount, "pending", DateTime.UtcNow));

            return CreatedAtAction(nameof(GetLoan), new { id = loan.Id },
                ApiResponse<LoanDto>.Ok(new LoanDto(
                    loan.Id, loan.FarmerId, "", null,
                    loan.Amount, loan.InterestRate, loan.Status.ToString(),
                    loan.MlCreditScore, loan.SocialScore, null,
                    null, null, loan.CreatedAt)));
        }
        finally
        {
            await _cache.ReleaseLockAsync($"loan:apply:{req.IdempotencyKey}", lockToken);
        }
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<LoanDto>>> GetLoan(Guid id)
    {
        var loan = await _db.Loans
            .Include(l => l.Farmer)
            .Include(l => l.Cluster)
            .FirstOrDefaultAsync(l => l.Id == id);

        if (loan == null) return NotFound();

        return Ok(ApiResponse<LoanDto>.Ok(new LoanDto(
            loan.Id, loan.FarmerId, loan.Farmer.FullName,
            loan.Cluster?.Name, loan.Amount, loan.InterestRate,
            loan.Status.ToString(), loan.MlCreditScore, loan.SocialScore,
            loan.CombinedScore, loan.DisbursedAt, loan.DueDate, loan.CreatedAt)));
    }

    [HttpPatch("{id:guid}/approve"), Authorize(Roles = "admin,agent")]
    public async Task<ActionResult<ApiResponse<LoanDto>>> ApproveLoan(Guid id, [FromBody] ApproveLoanRequest req)
    {
        var loan = await _db.Loans.Include(l => l.Farmer).FirstOrDefaultAsync(l => l.Id == id);
        if (loan == null) return NotFound();
        if (loan.Status != LoanStatus.Pending)
            return BadRequest(ApiResponse<LoanDto>.Fail($"Loan is already {loan.Status}"));

        loan.Status = LoanStatus.Approved;
        loan.MlCreditScore = req.MlCreditScore;
        loan.SocialScore = req.SocialScore;
        await _db.SaveChangesAsync();

        await _events.PublishAsync(KafkaTopics.Loans, loan.FarmerId.ToString(),
            new LoanEvent(loan.Id, loan.FarmerId, loan.Amount, "approved", DateTime.UtcNow));

        return Ok(ApiResponse<LoanDto>.Ok(new LoanDto(
            loan.Id, loan.FarmerId, loan.Farmer.FullName, null,
            loan.Amount, loan.InterestRate, loan.Status.ToString(),
            loan.MlCreditScore, loan.SocialScore, loan.CombinedScore,
            loan.DisbursedAt, loan.DueDate, loan.CreatedAt)));
    }
}

// ─────────────────────────────────────────────
// TRANSACTIONS CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/transactions")]
[Authorize]
public class TransactionsController : ControllerBase
{
    private readonly AgroVestDbContext _db;

    public TransactionsController(AgroVestDbContext db) => _db = db;

    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<TransactionDto>>>> GetTransactions(
        [FromQuery] string? type, [FromQuery] Guid? userId,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] bool desc = true, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var q = _db.Transactions
            .Include(t => t.User)
            .AsQueryable();

        if (!string.IsNullOrEmpty(type)) q = q.Where(t => t.Type.ToString().ToLower() == type.ToLower());
        if (userId.HasValue) q = q.Where(t => t.UserId == userId);
        if (from.HasValue) q = q.Where(t => t.CreatedAt >= from.Value);
        if (to.HasValue) q = q.Where(t => t.CreatedAt <= to.Value);

        q = desc ? q.OrderByDescending(t => t.CreatedAt) : q.OrderBy(t => t.CreatedAt);

        var total = await q.CountAsync();
        var items = await q.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(t => new TransactionDto(
                t.Id, t.SnowflakeId, t.User != null ? t.User.FullName : null,
                t.Type.ToString(), t.Amount, t.Currency,
                t.Description, t.Status, t.CreatedAt))
            .ToListAsync();

        return Ok(ApiResponse<PagedResult<TransactionDto>>.Ok(
            PagedResult<TransactionDto>.Create(items, total, page, pageSize)));
    }
}

// ─────────────────────────────────────────────
// MARKETPLACE CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/marketplace")]
[Authorize]
public class MarketplaceController : ControllerBase
{
    private readonly AgroVestDbContext _db;
    private readonly ICacheService _cache;
    private readonly IEventBus _events;

    public MarketplaceController(AgroVestDbContext db, ICacheService cache, IEventBus events)
    {
        _db = db; _cache = cache; _events = events;
    }

    [HttpGet("inventory")]
    public async Task<ActionResult<ApiResponse<PagedResult<InventoryDto>>>> GetInventory(
        [FromQuery] string? category, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var q = _db.InputsInventory.AsQueryable();
        if (!string.IsNullOrEmpty(category)) q = q.Where(i => i.Category == category.ToLower());
        if (!string.IsNullOrEmpty(search)) q = q.Where(i => EF.Functions.ILike(i.Name, $"%{search}%"));
        q = q.OrderBy(i => i.Category).ThenBy(i => i.Name);

        var total = await q.CountAsync();
        var items = await q.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new InventoryDto(i.Id, i.Name, i.Category, i.Unit,
                i.UnitPrice, i.StockQuantity, i.ReorderLevel, i.Supplier, i.ImageUrl))
            .ToListAsync();

        return Ok(ApiResponse<PagedResult<InventoryDto>>.Ok(
            PagedResult<InventoryDto>.Create(items, total, page, pageSize)));
    }

    [HttpPost("orders")]
    public async Task<ActionResult<ApiResponse<OrderDto>>> PlaceOrder([FromBody] CreateOrderRequest req)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

        // Flipkart idempotency: prevent duplicate orders
        if (await _db.Orders.AnyAsync(o => o.IdempotencyKey == req.IdempotencyKey))
            return Conflict(ApiResponse<OrderDto>.Fail("Order already placed."));

        decimal total = 0;
        var items = new List<OrderItem>();

        foreach (var item in req.Items)
        {
            var inv = await _db.InputsInventory.FindAsync(item.InventoryId);
            if (inv == null) return BadRequest($"Item {item.InventoryId} not found");
            if (inv.StockQuantity < item.Quantity)
                return BadRequest($"Insufficient stock for {inv.Name}");
            total += inv.UnitPrice * item.Quantity;
            items.Add(new OrderItem
            {
                InventoryId = item.InventoryId,
                Quantity = item.Quantity,
                UnitPrice = inv.UnitPrice
            });
        }

        var order = new Order
        {
            FarmerId = userId,
            FarmId = req.FarmId,
            TotalAmount = total,
            DeliveryAddress = req.DeliveryAddress,
            IdempotencyKey = req.IdempotencyKey,
            Items = items
        };

        _db.Orders.Add(order);
        await _db.SaveChangesAsync();

        await _events.PublishAsync(KafkaTopics.Orders, userId.ToString(),
            new OrderEvent(order.Id, userId, total, "pending", DateTime.UtcNow));

        return CreatedAtAction(nameof(GetOrder), new { id = order.Id },
            ApiResponse<OrderDto>.Ok(new OrderDto(
                order.Id, userId, "", null, "Pending",
                total, req.DeliveryAddress, order.CreatedAt, [])));
    }

    [HttpGet("orders/{id:guid}")]
    public async Task<ActionResult<ApiResponse<OrderDto>>> GetOrder(Guid id)
    {
        var order = await _db.Orders
            .Include(o => o.Farmer)
            .Include(o => o.Farm)
            .Include(o => o.Items).ThenInclude(i => i.Inventory)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order == null) return NotFound();

        return Ok(ApiResponse<OrderDto>.Ok(new OrderDto(
            order.Id, order.FarmerId, order.Farmer.FullName,
            order.Farm?.Name, order.Status.ToString(),
            order.TotalAmount, order.DeliveryAddress, order.CreatedAt,
            order.Items.Select(i => new OrderItemDto(
                i.InventoryId, i.Inventory.Name, i.Quantity, i.UnitPrice, i.TotalPrice
            )).ToList())));
    }
}

// ─────────────────────────────────────────────
// ALERTS CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/alerts")]
[Authorize]
public class AlertsController : ControllerBase
{
    private readonly AgroVestDbContext _db;
    private readonly ICacheService _cache;

    public AlertsController(AgroVestDbContext db, ICacheService cache) { _db = db; _cache = cache; }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<AlertDto>>>> GetAlerts(
        [FromQuery] bool unreadOnly = false)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var q = _db.Alerts
            .Include(a => a.Farm)
            .Where(a => a.FarmerId == userId);

        if (unreadOnly) q = q.Where(a => !a.IsRead);

        var alerts = await q.OrderByDescending(a => a.CreatedAt)
            .Take(50)
            .Select(a => new AlertDto(a.Id, a.Farm != null ? a.Farm.Name : null,
                a.Severity.ToString(), a.Title, a.Message, a.IsRead, a.CreatedAt))
            .ToListAsync();

        return Ok(ApiResponse<List<AlertDto>>.Ok(alerts));
    }

    [HttpPatch("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var alert = await _db.Alerts.FirstOrDefaultAsync(a => a.Id == id && a.FarmerId == userId);
        if (alert == null) return NotFound();

        alert.IsRead = true;
        await _db.SaveChangesAsync();
        await _cache.ResetAlertCountAsync(userId);
        return NoContent();
    }
}

// ─────────────────────────────────────────────
// ANALYTICS CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/analytics")]
[Authorize]
public class AnalyticsController : ControllerBase
{
    private readonly AgroVestDbContext _db;
    private readonly ICacheService _cache;

    public AnalyticsController(AgroVestDbContext db, ICacheService cache) { _db = db; _cache = cache; }

    [HttpGet("platform-stats")]
    public async Task<ActionResult<ApiResponse<PlatformStatsDto>>> GetPlatformStats()
    {
        const string key = "analytics:platform-stats";
        var cached = await _cache.GetAsync<PlatformStatsDto>(key);
        if (cached != null) return Ok(ApiResponse<PlatformStatsDto>.Ok(cached));

        // Read from materialized view (Hotstar: never query base tables for analytics)
        var stats = await _db.PlatformStats.FirstOrDefaultAsync();
        if (stats == null) return NotFound();

        var dto = new PlatformStatsDto(
            stats.TotalFarmers, stats.ActiveFarms, stats.TotalLoansNgn,
            stats.TotalYieldKg, stats.DefaultedLoans, stats.AvgCreditScore, stats.RefreshedAt);

        await _cache.SetAsync(key, dto, TimeSpan.FromMinutes(5));
        return Ok(ApiResponse<PlatformStatsDto>.Ok(dto));
    }

    [HttpGet("loans/portfolio")]
    public async Task<ActionResult<ApiResponse<object>>> GetLoanPortfolio()
    {
        var byStatus = await _db.Loans
            .GroupBy(l => l.Status)
            .Select(g => new { Status = g.Key.ToString(), Count = g.Count(), Total = g.Sum(l => l.Amount) })
            .ToListAsync();

        var byMonth = await _db.Loans
            .Where(l => l.CreatedAt >= DateTime.UtcNow.AddMonths(-12))
            .GroupBy(l => new { l.CreatedAt.Year, l.CreatedAt.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count(), Amount = g.Sum(l => l.Amount) })
            .OrderBy(g => g.Year).ThenBy(g => g.Month)
            .ToListAsync();

        return Ok(ApiResponse<object>.Ok(new { byStatus, byMonth }));
    }

    [HttpGet("farms/by-state")]
    public async Task<ActionResult<ApiResponse<object>>> GetFarmsByState()
    {
        var data = await _db.Farms
            .GroupBy(f => f.State)
            .Select(g => new { State = g.Key, Count = g.Count(), TotalHa = g.Sum(f => f.SizeHectares) })
            .OrderByDescending(g => g.Count)
            .ToListAsync();
        return Ok(ApiResponse<object>.Ok(data));
    }
}

// ─────────────────────────────────────────────
// NORM AI AGENT CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/norm")]
[Authorize]
public class NormController : ControllerBase
{
    private readonly INormAgentService _norm;

    public NormController(INormAgentService norm) => _norm = norm;

    [HttpPost("chat")]
    public async Task<ActionResult<ApiResponse<NormChatResponse>>> Chat([FromBody] NormChatRequest req, CancellationToken ct)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var response = await _norm.ChatAsync(userId, req, ct);
        return Ok(ApiResponse<NormChatResponse>.Ok(response));
    }

    [HttpGet("conversations/{id:guid}")]
    public async Task<ActionResult<ApiResponse<List<NormMessageDto>>>> GetConversation(Guid id, CancellationToken ct)
    {
        var messages = await _norm.GetConversationAsync(id, ct);
        return Ok(ApiResponse<List<NormMessageDto>>.Ok(messages));
    }
}

// ─────────────────────────────────────────────
// COOPERATIVES CONTROLLER
// ─────────────────────────────────────────────

[ApiController]
[Route("api/cooperatives")]
[Authorize]
public class CooperativesController : ControllerBase
{
    private readonly AgroVestDbContext _db;
    public CooperativesController(AgroVestDbContext db) => _db = db;

    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<object>>>> GetClusters()
    {
        var clusters = await _db.CooperativeClusters
            .Include(c => c.Members)
            .Include(c => c.Agent)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.State,
                c.Lga,
                AgentName = c.Agent != null ? c.Agent.FullName : null,
                MemberCount = c.Members.Count,
                c.CreditPool,
                c.MaxMembers,
                c.CreatedAt
            })
            .ToListAsync();
        return Ok(ApiResponse<List<object>>.Ok(clusters.Cast<object>().ToList()));

        // return Ok(ApiResponse<List<object>>.Ok(clusters!));
    }
}