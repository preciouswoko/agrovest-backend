using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;

namespace AgroVest.Infrastructure.Services;

public interface IOtpService
{
    // OTP flow (registration verification + forgot password)
    Task<(bool sent, string? error)> SendOtpAsync(string email, OtpPurpose purpose);
    Task<(bool valid, string? error)> VerifyOtpAsync(string email, string code, OtpPurpose purpose);

    // Full forgot-password flow
    Task<bool> SendPasswordResetOtpAsync(string email);
    Task<(bool ok, string? error)> ResetPasswordWithOtpAsync(string email, string code, string newPassword);

    // Admin invite flow
    Task<(bool sent, string? error)> SendInviteAsync(Guid adminId, SendInviteRequest req, string baseUrl);
    Task<(UserDto? user, string? error)> AcceptInviteAsync(AcceptInviteRequest req);
}

public class OtpService : IOtpService
{
    private readonly AgroVestDbContext _db;
    private readonly IEmailService _email;
    private readonly IAuthService _auth;
    private readonly IConfiguration _cfg;
    private readonly ILogger<OtpService> _log;

    public OtpService(
        AgroVestDbContext db, IEmailService email,
        IAuthService auth, IConfiguration cfg,
        ILogger<OtpService> log)
    {
        _db = db;
        _email = email;
        _auth = auth;
        _cfg = cfg;
        _log = log;
    }

    // ── Generate + send OTP ────────────────────────────────────────────────
    public async Task<(bool sent, string? error)> SendOtpAsync(string email, OtpPurpose purpose)
    {
        email = email.ToLower().Trim();

        // Rate limit: max 3 OTPs per hour per email+purpose
        var recent = await _db.Set<OtpToken>()
            .CountAsync(o => o.Email == email && o.Purpose == purpose
                             && o.CreatedAt > DateTime.UtcNow.AddHours(-1) && !o.IsUsed);
        if (recent >= 3)
            return (false, "Too many OTP requests. Please wait an hour before trying again.");

        // Invalidate any previous unused OTPs for this purpose
        var old = await _db.Set<OtpToken>()
            .Where(o => o.Email == email && o.Purpose == purpose && !o.IsUsed)
            .ToListAsync();
        old.ForEach(o => o.IsUsed = true);

        // Generate 6-digit numeric OTP
        var code = GenerateNumericOtp(6);
        var otp = new OtpToken
        {
            Id = Guid.NewGuid(),
            Email = email,
            Code = code,
            Purpose = purpose,
            IsUsed = false,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15),
            CreatedAt = DateTime.UtcNow,
        };
        _db.Set<OtpToken>().Add(otp);
        await _db.SaveChangesAsync();

        // Look up user name for the email
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);
        var name = user?.FullName ?? email.Split('@')[0];

        try
        {
            await _email.SendOtpAsync(email, name, code, purpose.ToString());
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to send OTP email to {Email}", email);
            // Don't return error — OTP is saved, user can retry
        }

        return (true, null);
    }

    // ── Verify OTP ─────────────────────────────────────────────────────────
    public async Task<(bool valid, string? error)> VerifyOtpAsync(
        string email, string code, OtpPurpose purpose)
    {
        email = email.ToLower().Trim();

        var otp = await _db.Set<OtpToken>()
            .Where(o => o.Email == email && o.Purpose == purpose && !o.IsUsed)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync();

        if (otp == null)
            return (false, "No OTP found for this email. Please request a new one.");

        if (otp.ExpiresAt < DateTime.UtcNow)
        {
            otp.IsUsed = true;
            await _db.SaveChangesAsync();
            return (false, "OTP has expired. Please request a new one.");
        }

        if (otp.Code != code.Trim())
            return (false, "Invalid OTP code. Please check and try again.");

        // Mark as used
        otp.IsUsed = true;
        await _db.SaveChangesAsync();
        return (true, null);
    }

    // ── Forgot password: send reset OTP ───────────────────────────────────
    public async Task<bool> SendPasswordResetOtpAsync(string email)
    {
        email = email.ToLower().Trim();
        // Don't reveal if email exists (security)
        var exists = await _db.Users.AnyAsync(u => u.Email == email && u.IsActive);
        if (!exists) return true; // silent success

        var (sent, _) = await SendOtpAsync(email, OtpPurpose.PasswordReset);
        return sent;
    }

    // ── Reset password using OTP ───────────────────────────────────────────
    public async Task<(bool ok, string? error)> ResetPasswordWithOtpAsync(
        string email, string code, string newPassword)
    {
        if (newPassword.Length < 8)
            return (false, "Password must be at least 8 characters.");

        var (valid, err) = await VerifyOtpAsync(email, code, OtpPurpose.PasswordReset);
        if (!valid) return (false, err);

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email.ToLower());
        if (user == null) return (false, "Account not found.");

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword, workFactor: 12);
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return (true, null);
    }

    // ── Admin sends invite ─────────────────────────────────────────────────
    public async Task<(bool sent, string? error)> SendInviteAsync(
        Guid adminId, SendInviteRequest req, string baseUrl)
    {
        var admin = await _db.Users.FindAsync(adminId);
        if (admin?.Role is not (UserRole.Admin or UserRole.SuperAdmin))
            return (false, "Only admins can send invitations.");

        var email = req.ToEmail.ToLower().Trim();

        // Check email not already registered
        if (await _db.Users.AnyAsync(u => u.Email == email))
            return (false, $"A user with email '{email}' is already registered.");

        // Invalidate old unused invites to same email
        var oldInvites = await _db.Set<OtpToken>()
            .Where(o => o.Email == email && o.Purpose == OtpPurpose.AdminInvite && !o.IsUsed)
            .ToListAsync();
        oldInvites.ForEach(o => o.IsUsed = true);

        // Generate secure invite token (not numeric — it's a link token)
        var inviteToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');

        var otp = new OtpToken
        {
            Id = Guid.NewGuid(),
            Email = email,
            Code = inviteToken[..8], // short code for reference
            InviteCode = inviteToken,
            Purpose = OtpPurpose.AdminInvite,
            Role = req.Role,
            InvitedBy = adminId,
            IsUsed = false,
            ExpiresAt = DateTime.UtcNow.AddHours(48),
            CreatedAt = DateTime.UtcNow,
        };
        _db.Set<OtpToken>().Add(otp);
        await _db.SaveChangesAsync();

        var inviteUrl = $"{baseUrl}/register?invite={inviteToken}";
        try
        {
            await _email.SendInviteAsync(
                email, req.Role, inviteUrl,
                admin.FullName, req.PersonalMessage);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to send invite email to {Email}", email);
        }

        return (true, null);
    }

    // ── Accept invite (creates account) ───────────────────────────────────
    public async Task<(UserDto? user, string? error)> AcceptInviteAsync(AcceptInviteRequest req)
    {
        var otp = await _db.Set<OtpToken>()
            .Include(o => o.InvitedByUser)
            .FirstOrDefaultAsync(o => o.InviteCode == req.InviteToken
                                   && o.Purpose == OtpPurpose.AdminInvite
                                   && !o.IsUsed);

        if (otp == null)
            return (null, "Invalid or already-used invitation link.");

        if (otp.ExpiresAt < DateTime.UtcNow)
        {
            otp.IsUsed = true;
            await _db.SaveChangesAsync();
            return (null, "This invitation has expired. Ask your admin to send a new one.");
        }

        if (await _db.Users.AnyAsync(u => u.Email == otp.Email))
            return (null, "An account with this email already exists. Please log in.");

        // Create account — bypass invite code check since we have a valid token
        var regReq = new RegisterRequest(
            req.FullName, otp.Email, req.Password,
            req.Phone ?? string.Empty,
            otp.Role ?? "Farmer",
            req.State, req.Lga,
            InviteCode: "BYPASS_INVITE_TOKEN"); // skip code validation

        // Directly create the user with the role from the invite
        var user = new User
        {
            Id = Guid.NewGuid(),
            SnowflakeId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Email = otp.Email,
            FullName = req.FullName.Trim(),
            Phone = req.Phone?.Trim() ?? string.Empty,
            Role = Enum.TryParse<UserRole>(otp.Role, true, out var r) ? r : UserRole.Farmer,
            State = req.State?.Trim(),
            Lga = req.Lga?.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password, workFactor: 12),
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        _db.Users.Add(user);

        otp.IsUsed = true;
        await _db.SaveChangesAsync();

        // Send welcome email
        try { await _email.SendWelcomeAsync(user.Email, user.FullName, user.Role.ToString()); }
        catch { /* non-critical */ }

        var dto = new UserDto(user.Id, user.SnowflakeId, user.Email, user.FullName,
            user.Role.ToString(), user.Phone, user.State, user.Lga, null, user.CreatedAt);
        return (dto, null);
    }

    // ── Helpers ───────────────────────────────────────────────────────────
    private  string GenerateNumericOtp(int digits)
    {
        var environment = _cfg["Environment"]?.ToLower();

        if (environment == "test")
            return "111111";
        var max = (int)Math.Pow(10, digits);
        var code = RandomNumberGenerator.GetInt32(0, max);
        return code.ToString($"D{digits}");
    }
}