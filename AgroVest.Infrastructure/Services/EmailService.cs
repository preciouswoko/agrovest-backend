using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;
using System.Net.Mail;
using System.Xml.Linq;

namespace AgroVest.Infrastructure.Services;

public interface IEmailService
{
    Task SendOtpAsync(string toEmail, string toName, string otp, string purpose);
    Task SendInviteAsync(string toEmail, string role, string inviteUrl, string inviterName, string? personalMessage);
    Task SendWelcomeAsync(string toEmail, string fullName, string role);
}

public class EmailService : IEmailService
{
    private readonly IConfiguration _cfg;
    private readonly ILogger<EmailService> _log;

    public EmailService(IConfiguration cfg, ILogger<EmailService> log)
    {
        _cfg = cfg;
        _log = log;
    }

    // ── Send OTP ──────────────────────────────────────────────────────────────
    public async Task SendOtpAsync(string toEmail, string toName, string otp, string purpose)
    {
        var subject = purpose switch
        {
            "EmailVerification" => "Verify your AgroVest account",
            "PasswordReset" => "Reset your AgroVest password",
            "LoginMFA" => "Your AgroVest login code",
            _ => "Your AgroVest verification code",
        };

        var body = BuildOtpEmail(toName, otp, purpose);
        var environment = _cfg["Environment"]?.ToLower();

        if (environment != "test")
        {
            await SendAsync(toEmail, toName, subject, body);

        }
    }

    // ── Send invite ───────────────────────────────────────────────────────────
    public async Task SendInviteAsync(
        string toEmail, string role, string inviteUrl,
        string inviterName, string? personalMessage)
    {
        var subject = $"You've been invited to AgroVest Africa as a {role}";
        var body = BuildInviteEmail(toEmail, role, inviteUrl, inviterName, personalMessage);
        var environment = _cfg["Environment"]?.ToLower();

        if (environment != "test")
        {
            await SendAsync(toEmail, toEmail, subject, body);

        }
    }

    // ── Welcome email after registration ─────────────────────────────────────
    public async Task SendWelcomeAsync(string toEmail, string fullName, string role)
    {
        var body = BuildWelcomeEmail(fullName, role);
        var environment = _cfg["Environment"]?.ToLower();

        if (environment != "test")
        {
            await SendAsync(toEmail, fullName, "Welcome to AgroVest Africa 🌿", body);

        }
    }

    // ── Core send method ──────────────────────────────────────────────────────
    private async Task SendAsync(string toEmail, string toName, string subject, string htmlBody)
    {
        var host = _cfg["Email:SmtpHost"] ?? "";
        var port = int.Parse(_cfg["Email:SmtpPort"] ?? "587");
        var user = _cfg["Email:SmtpUser"] ?? "";
        var pass = _cfg["Email:SmtpPass"] ?? "";
        var from = _cfg["Email:FromAddress"] ?? "noreply@agrovest.africa";
        var fromName = _cfg["Email:FromName"] ?? "AgroVest Africa";

        // If no SMTP configured, log and return (dev mode)
        if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(user))
        {
            _log.LogWarning(
                "[EmailService] SMTP not configured. Would send to {Email}: {Subject}\nOTP Body Preview: {Body}",
                toEmail, subject, htmlBody.Length > 300 ? htmlBody[..300] + "..." : htmlBody);
            return;
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(fromName, from));
        message.To.Add(new MailboxAddress(toName, toEmail));
        message.Subject = subject;

        var builder = new BodyBuilder { HtmlBody = htmlBody };
        message.Body = builder.ToMessageBody();

        using var client = new MailKit.Net.Smtp.SmtpClient();
        try
        {
            await client.ConnectAsync(host, port, SecureSocketOptions.StartTls);
            await client.AuthenticateAsync(user, pass);
            await client.SendAsync(message);
            await client.DisconnectAsync(true);
            _log.LogInformation("[EmailService] Sent '{Subject}' to {Email}", subject, toEmail);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[EmailService] Failed to send email to {Email}", toEmail);
            throw;
        }
    }

    // ── HTML templates ────────────────────────────────────────────────────────
    private static string BuildOtpEmail(string name, string otp, string purpose)
    {
        var (heading, instruction, expiry) = purpose switch
        {
            "EmailVerification" =>
                ("Verify your email address",
                 "Enter this code to verify your email and activate your AgroVest account.",
                 "This code expires in <strong>15 minutes</strong>."),
            "PasswordReset" =>
                ("Reset your password",
                 "Enter this code to reset your password. If you didn't request this, you can safely ignore this email.",
                 "This code expires in <strong>15 minutes</strong>."),
            _ =>
                ("Your verification code",
                 "Use the code below to complete your action.",
                 "This code expires in <strong>15 minutes</strong>."),
        };

        return $@"<!DOCTYPE html>
<html lang='en'><head><meta charset='UTF-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'>
<style>
  body{{margin:0;padding:0;background:#0d1a0d;font-family:Arial,sans-serif}}
  .wrap{{max-width:480px;margin:40px auto;background:#1a2a1a;border-radius:16px;overflow:hidden;border:1px solid #2d4a2d}}
  .header{{background:#2d6e2d;padding:32px 40px;text-align:center}}
  .leaf{{font-size:40px}}
  .brand{{color:white;font-size:22px;font-weight:700;margin-top:8px}}
  .body{{padding:40px}}
  h1{{color:#e8f0e8;font-size:20px;margin:0 0 12px}}
  p{{color:#8aaa8a;font-size:14px;line-height:1.6;margin:0 0 20px}}
  .otp-box{{background:#0d1a0d;border:2px solid #2d6e2d;border-radius:12px;padding:24px;text-align:center;margin:24px 0}}
  .otp{{font-size:42px;font-weight:700;letter-spacing:10px;color:#4ade80;font-family:monospace}}
  .note{{color:#5a7a5a;font-size:12px;margin-top:8px}}
  .footer{{padding:24px 40px;border-top:1px solid #2d4a2d;text-align:center;color:#3d5a3d;font-size:11px}}
</style></head>
<body>
<div class='wrap'>
  <div class='header'>
    <div class='leaf'>🌿</div>
    <div class='brand'>AgroVest Africa</div>
  </div>
  <div class='body'>
    <h1>Hello, {name}!</h1>
    <h1>{heading}</h1>
    <p>{instruction}</p>
    <div class='otp-box'>
      <div class='otp'>{otp}</div>
      <div class='note'>{expiry}</div>
    </div>
    <p>If you did not request this code, please ignore this email. Your account remains secure.</p>
  </div>
  <div class='footer'>
    AgroVest Africa · Empowering Nigerian farmers with technology<br>
    &copy; {DateTime.UtcNow.Year} AgroVest Africa. All rights reserved.
  </div>
</div>
</body></html>";
    }

    private static string BuildInviteEmail(
        string toEmail, string role, string inviteUrl,
        string inviterName, string? personalMessage)
    {
        var roleEmoji = role.ToLower() switch
        {
            "admin" => "⚙️",
            "fieldagent" => "🧑‍🌾",
            "investor" => "💼",
            _ => "🌾",
        };
        var msgBlock = string.IsNullOrEmpty(personalMessage)
            ? ""
            : $"<div style='background:#1a3a1a;border-left:3px solid #4ade80;padding:12px 16px;border-radius:0 8px 8px 0;margin:16px 0;color:#8aaa8a;font-style:italic'>{personalMessage}</div>";

        return $@"<!DOCTYPE html>
<html lang='en'><head><meta charset='UTF-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'>
<style>
  body{{margin:0;padding:0;background:#0d1a0d;font-family:Arial,sans-serif}}
  .wrap{{max-width:520px;margin:40px auto;background:#1a2a1a;border-radius:16px;overflow:hidden;border:1px solid #2d4a2d}}
  .header{{background:linear-gradient(135deg,#2d6e2d,#1a4a1a);padding:40px;text-align:center}}
  .brand{{color:white;font-size:24px;font-weight:700;margin-top:8px}}
  .sub{{color:#a8c8a8;font-size:13px;margin-top:4px}}
  .body{{padding:40px}}
  h1{{color:#e8f0e8;font-size:22px;margin:0 0 8px}}
  p{{color:#8aaa8a;font-size:14px;line-height:1.6;margin:0 0 16px}}
  .role-badge{{display:inline-block;background:#2d6e2d;color:white;padding:6px 16px;border-radius:999px;font-size:14px;font-weight:600;margin:8px 0 20px}}
  .cta{{display:block;background:#2d6e2d;color:white;text-decoration:none;padding:16px 32px;border-radius:12px;text-align:center;font-size:16px;font-weight:600;margin:24px 0}}
  .cta:hover{{background:#3d8e3d}}
  .url-box{{background:#0d1a0d;border:1px solid #2d4a2d;border-radius:8px;padding:12px;word-break:break-all;font-family:monospace;font-size:11px;color:#5a7a5a;margin-top:8px}}
  .footer{{padding:24px 40px;border-top:1px solid #2d4a2d;text-align:center;color:#3d5a3d;font-size:11px}}
  .expire-note{{color:#6a8a6a;font-size:12px;text-align:center;margin-top:16px}}
</style></head>
<body>
<div class='wrap'>
  <div class='header'>
    <div style='font-size:48px'>🌿</div>
    <div class='brand'>AgroVest Africa</div>
    <div class='sub'>Empowering Nigerian farmers with technology</div>
  </div>
  <div class='body'>
    <h1>You've been invited!</h1>
    <p><strong style='color:#e8f0e8'>{inviterName}</strong> has invited you to join AgroVest Africa as:</p>
    <div class='role-badge'>{roleEmoji} {role}</div>
    {msgBlock}
    <p>Click the button below to set up your account. The link will take you directly to the registration page with your role pre-configured.</p>
    <a class='cta' href='{inviteUrl}'>Accept invitation &amp; create account →</a>
    <p style='color:#5a7a5a;font-size:12px'>Or copy this link:</p>
    <div class='url-box'>{inviteUrl}</div>
    <div class='expire-note'>⏰ This invitation link expires in <strong>48 hours</strong>.</div>
  </div>
  <div class='footer'>
    AgroVest Africa · {toEmail}<br>
    If you were not expecting this invitation, you can safely ignore this email.<br>
    &copy; {DateTime.UtcNow.Year} AgroVest Africa.
  </div>
</div>
</body></html>";
    }

    private static string BuildWelcomeEmail(string fullName, string role)
    {
        return $@"<!DOCTYPE html>
<html lang='en'><head><meta charset='UTF-8'>
<style>
  body{{margin:0;padding:0;background:#0d1a0d;font-family:Arial,sans-serif}}
  .wrap{{max-width:480px;margin:40px auto;background:#1a2a1a;border-radius:16px;overflow:hidden;border:1px solid #2d4a2d}}
  .header{{background:#2d6e2d;padding:32px 40px;text-align:center}}
  .body{{padding:40px}} h1{{color:#e8f0e8;font-size:20px;margin:0 0 12px}}
  p{{color:#8aaa8a;font-size:14px;line-height:1.6;margin:0 0 16px}}
  .cta{{display:block;background:#2d6e2d;color:white;text-decoration:none;padding:14px 24px;border-radius:10px;text-align:center;font-size:15px;font-weight:600;margin:20px 0}}
  .footer{{padding:20px 40px;border-top:1px solid #2d4a2d;text-align:center;color:#3d5a3d;font-size:11px}}
</style></head>
<body>
<div class='wrap'>
  <div class='header'><div style='font-size:40px'>🌿</div><div style='color:white;font-size:22px;font-weight:700;margin-top:8px'>Welcome to AgroVest!</div></div>
  <div class='body'>
    <h1>Hello, {fullName}! 👋</h1>
    <p>Your account has been created successfully. You're now registered as a <strong style='color:#4ade80'>{role}</strong> on the AgroVest Africa platform.</p>
    <p>You can now:</p>
    <ul style='color:#8aaa8a;font-size:14px;line-height:2'>
      <li>Access your personalised dashboard</li>
      <li>Manage your farms and crop seasons</li>
      <li>Apply for agricultural loans</li>
      <li>Chat with Norm — our AI agronomist</li>
      <li>Order inputs from the marketplace</li>
    </ul>
    <a class='cta' href='https://agrovest.africa/login'>Go to your dashboard →</a>
  </div>
  <div class='footer'>AgroVest Africa &copy; {DateTime.UtcNow.Year}</div>
</div>
</body></html>";
    }
}