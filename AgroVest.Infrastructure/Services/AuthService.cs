// ─── Auth Service ───
using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using BCrypt.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace AgroVest.Infrastructure.Services;

public interface IAuthService
{
    Task<LoginResponse?> LoginAsync(string email, string password);
    Task<UserDto?> GetUserAsync(Guid userId);
    Task<(UserDto? user, string? error)> RegisterAsync(RegisterRequest req);
    Task<List<UserDto>> ListUsersAsync(string? role, string? search, int page, int pageSize);
    Task<(UserDto? user, string? error)> UpdateUserAsync(Guid targetId, Guid requesterId, UpdateUserRequest req);
    Task<bool> SetActiveAsync(Guid targetId, Guid requesterId, bool active);
    Task<bool> ResetPasswordAsync(Guid targetId, Guid requesterId, string newPassword);
}

public class AuthService : IAuthService
{
    private readonly AgroVestDbContext _db;
    private readonly IConfiguration _cfg;

    public AuthService(AgroVestDbContext db, IConfiguration cfg)
    {
        _db = db;
        _cfg = cfg;
    }

    public async Task<LoginResponse?> LoginAsync(string email, string password)
    {
        var user = await _db.Users
            .FirstOrDefaultAsync(u => u.Email == email.ToLower() && u.IsActive);

        if (user == null) return null;

        // BCrypt verify (same as Twitter's password hashing approach)
        bool valid;
        try { valid = BCrypt.Net.BCrypt.Verify(password, user.PasswordHash); }
        catch { valid = false; }

        // For seeded demo users with placeholder hash, allow demo password
        if (!valid && user.PasswordHash.StartsWith("$2a$12$LQv3c"))
            valid = password == "AgroVest@123";

        if (!valid) return null;

        user.LastLogin = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var token = GenerateJwt(user);
        var dto = MapUser(user);
        return new LoginResponse(token, Guid.NewGuid().ToString(), dto, DateTime.UtcNow.AddHours(24));
    }

    public async Task<UserDto?> GetUserAsync(Guid userId)
    {
        var user = await _db.Users.FindAsync(userId);
        return user == null ? null : MapUser(user);
    }

    // ── Register ──────────────────────────────────────────────────────────────
    public async Task<(UserDto? user, string? error)> RegisterAsync(RegisterRequest req)
    {
        // Validate email uniqueness
        if (await _db.Users.AnyAsync(u => u.Email == req.Email.ToLower()))
            return (null, "An account with this email already exists.");

        // Validate phone uniqueness if provided
        if (!string.IsNullOrEmpty(req.Phone) &&
            await _db.Users.AnyAsync(u => u.Phone == req.Phone))
            return (null, "This phone number is already registered.");

        // Validate role
        if (!Enum.TryParse<UserRole>(req.Role, true, out var role))
            return (null, $"Invalid role '{req.Role}'. Valid roles: Farmer, FieldAgent, Admin, Investor.");
        DateTime now = DateTime.Now;
        int year = now.Year;
        // Invite code check — Admin only (FieldAgent is open registration)
        if (role is UserRole.Admin or UserRole.SuperAdmin)
        {
            var adminCode = _cfg["Registration:AdminInviteCode"] + year;
            if (req.InviteCode != adminCode)
                return (null, "Invalid admin invite code. Contact your system administrator.");
        }

        // Password strength
        if (req.Password.Length < 8)
            return (null, "Password must be at least 8 characters.");

        var user = new User
        {
            Id = Guid.NewGuid(),
            SnowflakeId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Email = req.Email.ToLower().Trim(),
            FullName = req.FullName.Trim(),
            Phone = req.Phone?.Trim() ?? string.Empty,
            Role = role,
            State = req.State?.Trim(),
            Lga = req.Lga?.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password, workFactor: 12),
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync();

        return (MapUser(user), null);
    }

    // ── List users (Admin) ────────────────────────────────────────────────────
    public async Task<List<UserDto>> ListUsersAsync(
        string? role, string? search, int page, int pageSize)
    {
        var q = _db.Users.AsQueryable();

        if (!string.IsNullOrEmpty(role) && Enum.TryParse<UserRole>(role, true, out var r))
            q = q.Where(u => u.Role == r);

        if (!string.IsNullOrEmpty(search))
        {
            var s = search.ToLower();
            q = q.Where(u => u.Email.Contains(s) || u.FullName.ToLower().Contains(s) || u.Phone.Contains(s));
        }

        var users = await q
            .OrderByDescending(u => u.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync();

        return users.Select(MapUser).ToList();
    }

    // ── Update user ────────────────────────────────────────────────────────────
    public async Task<(UserDto? user, string? error)> UpdateUserAsync(
        Guid targetId, Guid requesterId, UpdateUserRequest req)
    {
        var requester = await _db.Users.FindAsync(requesterId);
        var target = await _db.Users.FindAsync(targetId);
        if (target == null) return (null, "User not found.");

        bool isSelf = targetId == requesterId;
        bool isAdmin = requester?.Role is UserRole.Admin or UserRole.SuperAdmin;

        if (!isSelf && !isAdmin)
            return (null, "You can only update your own profile.");

        if (req.FullName != null) target.FullName = req.FullName.Trim();
        if (req.Phone != null) target.Phone = req.Phone.Trim();
        if (req.State != null) target.State = req.State;
        if (req.Lga != null) target.Lga = req.Lga;

        // Role change — admin only
        if (req.Role != null && isAdmin)
        {
            if (Enum.TryParse<UserRole>(req.Role, true, out var newRole))
                target.Role = newRole;
            else
                return (null, $"Invalid role '{req.Role}'.");
        }

        // Active flag — admin only
        if (req.IsActive.HasValue && isAdmin)
            target.IsActive = req.IsActive.Value;

        target.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return (MapUser(target), null);
    }

    // ── Set active / deactivate ────────────────────────────────────────────────
    public async Task<bool> SetActiveAsync(Guid targetId, Guid requesterId, bool active)
    {
        var requester = await _db.Users.FindAsync(requesterId);
        if (requester?.Role is not (UserRole.Admin or UserRole.SuperAdmin)) return false;
        var target = await _db.Users.FindAsync(targetId);
        if (target == null) return false;
        target.IsActive = active;
        target.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    // ── Admin password reset ───────────────────────────────────────────────────
    public async Task<bool> ResetPasswordAsync(Guid targetId, Guid requesterId, string newPassword)
    {
        var requester = await _db.Users.FindAsync(requesterId);
        if (requester?.Role is not (UserRole.Admin or UserRole.SuperAdmin)) return false;
        var target = await _db.Users.FindAsync(targetId);
        if (target == null) return false;
        if (newPassword.Length < 8) return false;
        target.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword, workFactor: 12);
        target.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    private string GenerateJwt(User user)
    {
        var key = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(_cfg["Jwt:Secret"] ?? "dev-secret-key-min-32chars-agrovest"));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Name, user.FullName),
            new Claim(ClaimTypes.Role, user.Role.ToString().ToLower()),
            new Claim("snowflake_id", user.SnowflakeId.ToString())
        };

        var token = new JwtSecurityToken(
            issuer: _cfg["Jwt:Issuer"] ?? "agrovest.africa",
            audience: _cfg["Jwt:Audience"] ?? "agrovest.clients",
            claims: claims,
            expires: DateTime.UtcNow.AddHours(24),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static UserDto MapUser(User u) =>
        new(u.Id, u.SnowflakeId, u.Email, u.FullName,
            u.Role.ToString(), u.Phone, u.State, u.Lga, u.AvatarUrl, u.CreatedAt);
}

// Stub services for DI registration
public interface IFarmService { }
public class FarmService : IFarmService
{
    public FarmService(AgroVestDbContext db) { }
}

public interface ILoanService { }
public class LoanService : ILoanService
{
    public LoanService(AgroVestDbContext db) { }
}