using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

namespace AgroVest.Infrastructure.Services;

/// <summary>
/// SMS Service — sends OTP codes via SMS.
///
/// Supports two providers (configured in appsettings.json):
///   • Termii   — Nigerian provider, best for MTN/Airtel/Glo/9mobile coverage
///               https://termii.com — cheapest for Nigerian numbers
///   • Twilio   — International, good fallback
///               https://twilio.com
///
/// Provider is selected by "Sms:Provider" config value: "Termii" or "Twilio"
/// Falls back to console log if neither is configured (dev mode).
/// </summary>
public interface ISmsService
{
    Task<(bool sent, string? error)> SendOtpAsync(string phone, OtpPurpose purpose);
    Task<(bool valid, string? error)> VerifyOtpAsync(string phone, string code, OtpPurpose purpose);
    Task<bool> SendRawAsync(string phone, string message);
}

public class SmsService : ISmsService
{
    private readonly IConfiguration _cfg;
    private readonly IHttpClientFactory _http;
    private readonly AgroVestDbContext _db;
    private readonly ILogger<SmsService> _log;

    public SmsService(
        IConfiguration cfg, IHttpClientFactory http,
        AgroVestDbContext db, ILogger<SmsService> log)
    {
        _cfg = cfg;
        _http = http;
        _db = db;
        _log = log;
    }

    // ── Send OTP via SMS ───────────────────────────────────────────────────────
    public async Task<(bool sent, string? error)> SendOtpAsync(string phone, OtpPurpose purpose)
    {
        phone = NormalisePhone(phone);
        if (string.IsNullOrEmpty(phone))
            return (false, "Invalid phone number format.");

        // Rate limit: 3 SMS OTPs per hour per phone+purpose
        var recent = await _db.Set<OtpToken>()
            .CountAsync(o => o.Email == phone && o.Purpose == purpose
                          && o.CreatedAt > DateTime.UtcNow.AddHours(-1) && !o.IsUsed);
        if (recent >= 3)
            return (false, "Too many SMS requests. Please wait an hour before trying again.");

        // Invalidate previous unused OTPs
        var old = await _db.Set<OtpToken>()
            .Where(o => o.Email == phone && o.Purpose == purpose && !o.IsUsed)
            .ToListAsync();
        old.ForEach(o => o.IsUsed = true);

        // Generate 6-digit OTP
        var code = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        _db.Set<OtpToken>().Add(new OtpToken
        {
            Id = Guid.NewGuid(),
            Email = phone,  // reusing Email field for phone storage
            Code = code,
            Purpose = purpose,
            IsUsed = false,
            ExpiresAt = DateTime.UtcNow.AddMinutes(10),  // 10 min for SMS
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();

        var purposeLabel = purpose switch
        {
            OtpPurpose.EmailVerification => "registration",
            OtpPurpose.PasswordReset => "password reset",
            OtpPurpose.LoginMFA => "login verification",
            _ => "verification",
        };

        var message = $"Your AgroVest {purposeLabel} code is: {code}. Valid for 10 minutes. Do not share this code.";

        var sent = await SendRawAsync(phone, message);
        return (sent, sent ? null : "SMS delivery failed. Please try email verification instead.");
    }

    // ── Verify SMS OTP ────────────────────────────────────────────────────────
    public async Task<(bool valid, string? error)> VerifyOtpAsync(
        string phone, string code, OtpPurpose purpose)
    {
        phone = NormalisePhone(phone);

        var otp = await _db.Set<OtpToken>()
            .Where(o => o.Email == phone && o.Purpose == purpose && !o.IsUsed)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync();

        if (otp == null)
            return (false, "No SMS code found. Please request a new one.");

        if (otp.ExpiresAt < DateTime.UtcNow)
        {
            otp.IsUsed = true;
            await _db.SaveChangesAsync();
            return (false, "Code has expired. Please request a new one.");
        }

        if (otp.Code != code.Trim())
            return (false, "Invalid code. Please check your SMS and try again.");

        otp.IsUsed = true;
        await _db.SaveChangesAsync();
        return (true, null);
    }

    // ── Send raw SMS ──────────────────────────────────────────────────────────
    public async Task<bool> SendRawAsync(string phone, string message)
    {
        var provider = _cfg["Sms:Provider"]?.ToLower() ?? "";
        var environment = _cfg["Environment"]?.ToLower();

        if (environment == "test")
        {
            return true;

        }
        return provider switch
        {
            "termii" => await SendViaTermiiAsync(phone, message),
            "twilio" => await SendViaTwilioAsync(phone, message),
            _ => LogFallback(phone, message),
        };
    }

    // ── Termii (Nigerian provider — best local coverage) ─────────────────────
    private async Task<bool> SendViaTermiiAsync(string phone, string message)
    {
        var apiKey = _cfg["Sms:Termii:ApiKey"] ?? "";
        var senderId = _cfg["Sms:Termii:SenderId"] ?? "AgroVest";
        var channel = _cfg["Sms:Termii:Channel"] ?? "generic";  // or "dnd"

        if (string.IsNullOrEmpty(apiKey))
        {
            _log.LogWarning("[SMS:Termii] ApiKey not configured. Would send to {Phone}: {Message}", phone, message);
            return true; // dev mode
        }

        try
        {
            using var client = _http.CreateClient();
            var payload = new
            {
                to = phone,
                from = senderId,
                sms = message,
                type = "plain",
                api_key = apiKey,
                channel = channel,
            };
            var response = await client.PostAsJsonAsync("https://api.ng.termii.com/api/sms/send", payload);
            var body = await response.Content.ReadAsStringAsync();
            _log.LogInformation("[SMS:Termii] Response for {Phone}: {Body}", phone, body);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[SMS:Termii] Failed to send to {Phone}", phone);
            return false;
        }
    }

    // ── Twilio (international fallback) ──────────────────────────────────────
    private async Task<bool> SendViaTwilioAsync(string phone, string message)
    {
        var accountSid = _cfg["Sms:Twilio:AccountSid"] ?? "";
        var authToken = _cfg["Sms:Twilio:AuthToken"] ?? "";
        var fromNumber = _cfg["Sms:Twilio:FromNumber"] ?? "";

        if (string.IsNullOrEmpty(accountSid))
        {
            _log.LogWarning("[SMS:Twilio] Not configured. Would send to {Phone}: {Message}", phone, message);
            return true; // dev mode
        }

        try
        {
            using var client = _http.CreateClient();
            var credentials = Convert.ToBase64String(
                System.Text.Encoding.ASCII.GetBytes($"{accountSid}:{authToken}"));
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", credentials);

            var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["To"] = phone,
                ["From"] = fromNumber,
                ["Body"] = message,
            });

            var url = $"https://api.twilio.com/2010-04-01/Accounts/{accountSid}/Messages.json";
            var response = await client.PostAsync(url, content);
            var body = await response.Content.ReadAsStringAsync();
            _log.LogInformation("[SMS:Twilio] Response for {Phone}: {Body}", phone, body);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[SMS:Twilio] Failed to send to {Phone}", phone);
            return false;
        }
    }

    // ── Dev fallback ──────────────────────────────────────────────────────────
    private bool LogFallback(string phone, string message)
    {
        _log.LogWarning(
            "[SMS] No provider configured.\n→ To: {Phone}\n→ Message: {Message}\n" +
            "Set 'Sms:Provider' to 'Termii' or 'Twilio' in appsettings.json.",
            phone, message);
        return true; // treat as sent in dev mode
    }

    // ── Phone normaliser ──────────────────────────────────────────────────────
    /// <summary>
    /// Normalise Nigerian phone numbers to international format.
    /// 08012345678 → +2348012345678
    /// +2348012345678 → +2348012345678 (unchanged)
    /// 2348012345678 → +2348012345678
    /// </summary>
    public static string NormalisePhone(string phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return string.Empty;

        // Strip spaces, dashes, parentheses
        phone = new string(phone.Where(c => char.IsDigit(c) || c == '+').ToArray());

        if (phone.StartsWith("+"))
            return phone; // already international

        if (phone.StartsWith("234") && phone.Length >= 13)
            return "+" + phone; // Nigerian without +

        if (phone.StartsWith("0") && phone.Length == 11)
            return "+234" + phone[1..]; // local format: 0801... → +23481...

        // Numbers starting with 7,8,9 and 10 digits (local without leading 0)
        if ((phone.StartsWith("7") || phone.StartsWith("8") || phone.StartsWith("9")) && phone.Length == 10)
            return "+234" + phone;

        return phone; // return as-is — may be valid international number
    }
}