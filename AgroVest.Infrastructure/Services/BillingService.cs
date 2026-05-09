using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgroVest.Infrastructure.Services;

public interface IBillingService
{
    Task<BillingEvent> ChargeSurveyFeeAsync(Guid userId, Guid surveyId, string? notes = null);
    Task<BillingEvent> ChargeMarketplaceCommissionAsync(Guid sellerId, Guid orderId, decimal saleAmount, decimal commissionPct = 10m);
    Task<BillingEvent> ChargeLoanCommissionAsync(Guid farmerId, Guid loanId, decimal loanAmount);
    Task<BillingEvent> ChargeSubscriptionAsync(Guid userId);
    Task<BillingEvent> AddCreditAsync(Guid userId, decimal amount, string reason);
    Task<Subscription> GetOrCreateSubscriptionAsync(Guid userId);
    Task<SubscriptionDto1> GetSubscriptionAsync(Guid userId);
    Task<bool> CancelSubscriptionAsync(Guid userId);
    Task<BillingSummaryDtoResponse> GetSummaryAsync(Guid userId);
    Task<List<BillingEventDto>> GetHistoryAsync(Guid userId, int page, int pageSize);
    Task<BillingEvent?> GetInvoiceAsync(string invoiceNumber);
    Task<bool> MarkPaidAsync(Guid billingEventId, Guid adminId, string method, string? paymentRef);
    Task<string> GenerateInvoiceHtmlAsync(string invoiceNumber);
    Task<List<BillingSummaryDtoResponse>> GetAdminOverviewAsync(int page, int pageSize);
}

public class BillingService : IBillingService
{
    private readonly AgroVestDbContext _db;
    private const decimal SURVEY_FEE_NGN = 50_000m;
    private const decimal LOAN_COMMISSION_PCT = 10m;
    private const decimal SUBSCRIPTION_NGN = 2_000m;

    public BillingService(AgroVestDbContext db) { _db = db; }

    public async Task<BillingEvent> ChargeSurveyFeeAsync(Guid userId, Guid surveyId, string? notes = null)
    {
        var survey = await _db.Set<SurveyJob>().FindAsync(surveyId);
        return await CreateEventAsync(userId, BillingEventType.SurveyFee, surveyId,
            survey?.Title ?? "Land Survey", SURVEY_FEE_NGN, null, due: DateTime.UtcNow.AddDays(7), notes: notes);
    }

    public async Task<BillingEvent> ChargeMarketplaceCommissionAsync(
        Guid sellerId, Guid orderId, decimal saleAmount, decimal commissionPct = 10m)
    {
        var commission = Math.Round(saleAmount * commissionPct / 100m, 2);
        return await CreateEventAsync(sellerId, BillingEventType.MarketplaceCommission,
            orderId, $"Commission on order (N{saleAmount:N2})", commission, commissionPct, due: DateTime.UtcNow.AddDays(14));
    }

    public async Task<BillingEvent> ChargeLoanCommissionAsync(Guid farmerId, Guid loanId, decimal loanAmount)
    {
        var commission = Math.Round(loanAmount * LOAN_COMMISSION_PCT / 100m, 2);
        return await CreateEventAsync(farmerId, BillingEventType.LoanCommission,
            loanId, $"Platform commission on loan of N{loanAmount:N2}", commission, LOAN_COMMISSION_PCT, due: DateTime.UtcNow.AddDays(30));
    }

    public async Task<BillingEvent> ChargeSubscriptionAsync(Guid userId)
    {
        var sub = await GetOrCreateSubscriptionAsync(userId);
        var ev = await CreateEventAsync(userId, BillingEventType.SubscriptionCharge,
            sub.Id, $"Monthly subscription - {sub.Plan}", SUBSCRIPTION_NGN, null, due: sub.ExpiresAt);
        sub.ExpiresAt = sub.ExpiresAt.AddMonths(1);
        sub.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return ev;
    }

    public async Task<BillingEvent> AddCreditAsync(Guid userId, decimal amount, string reason)
        => await CreateEventAsync(userId, BillingEventType.ManualCredit, null,
            reason, -Math.Abs(amount), null, status: PaymentStatus.Paid, due: null);

    public async Task<Subscription> GetOrCreateSubscriptionAsync(Guid userId)
    {
        var sub = await _db.Subscriptions.FirstOrDefaultAsync(s => s.UserId == userId);
        if (sub != null) return sub;
        sub = new Subscription
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Plan = "Standard",
            Status = SubscriptionStatus.Trial,
            MonthlyFee = SUBSCRIPTION_NGN,
            StartedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(30),
            TrialEndsAt = DateTime.UtcNow.AddDays(30),
            AutoRenew = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        _db.Subscriptions.Add(sub);
        await _db.SaveChangesAsync();
        return sub;
    }

    public async Task<SubscriptionDto1> GetSubscriptionAsync(Guid userId)
    {
        var sub = await GetOrCreateSubscriptionAsync(userId);
        var daysLeft = (int)(sub.ExpiresAt - DateTime.UtcNow).TotalDays;
        return new SubscriptionDto1(sub.Id, sub.Plan, sub.Status.ToString(), sub.MonthlyFee,
            sub.StartedAt.ToString("O"), sub.ExpiresAt.ToString("O"), sub.AutoRenew,
            sub.Status is SubscriptionStatus.Active or SubscriptionStatus.Trial && sub.ExpiresAt > DateTime.UtcNow,
            Math.Max(0, daysLeft));
    }

    public async Task<bool> CancelSubscriptionAsync(Guid userId)
    {
        var sub = await _db.Subscriptions.FirstOrDefaultAsync(s => s.UserId == userId);
        if (sub == null) return false;
        sub.Status = SubscriptionStatus.Cancelled; sub.CancelledAt = DateTime.UtcNow;
        sub.AutoRenew = false; sub.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(); return true;
    }

    public async Task<BillingSummaryDtoResponse> GetSummaryAsync(Guid userId)
    {
        var events = await _db.BillingEvents.Where(b => b.UserId == userId)
            .OrderByDescending(b => b.CreatedAt).ToListAsync();
        return new BillingSummaryDtoResponse(
            events.Where(e => e.Status == PaymentStatus.Paid).Sum(e => e.AmountNgn),
            events.Where(e => e.Status == PaymentStatus.Pending && e.AmountNgn > 0).Sum(e => e.AmountNgn),
            events.Count(e => e.Status == PaymentStatus.Pending && e.AmountNgn > 0),
            events.Count, events.Take(5).Select(ToDto).ToList());
    }

    public async Task<List<BillingEventDto>> GetHistoryAsync(Guid userId, int page, int pageSize)
    {
        var events = await _db.BillingEvents.Where(b => b.UserId == userId)
            .OrderByDescending(b => b.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        return events.Select(ToDto).ToList();
    }

    public async Task<BillingEvent?> GetInvoiceAsync(string invoiceNumber)
        => await _db.BillingEvents.Include(b => b.User).FirstOrDefaultAsync(b => b.InvoiceNumber == invoiceNumber);

    public async Task<bool> MarkPaidAsync(Guid billingEventId, Guid adminId, string method, string? paymentRef)
    {
        var admin = await _db.Users.FindAsync(adminId);
        if (admin?.Role is not (UserRole.Admin or UserRole.SuperAdmin)) return false;
        var ev = await _db.BillingEvents.FindAsync(billingEventId);
        if (ev == null) return false;
        ev.Status = PaymentStatus.Paid; ev.PaymentMethod = method;
        ev.PaymentRef = paymentRef; ev.PaidAt = DateTime.UtcNow;
        if (ev.EventType is BillingEventType.SubscriptionCharge or BillingEventType.SubscriptionRenewal)
        {
            var sub = await _db.Subscriptions.FirstOrDefaultAsync(s => s.UserId == ev.UserId);
            if (sub != null) { sub.Status = SubscriptionStatus.Active; sub.UpdatedAt = DateTime.UtcNow; }
        }
        await _db.SaveChangesAsync(); return true;
    }

    public async Task<List<BillingSummaryDtoResponse>> GetAdminOverviewAsync(int page, int pageSize)
    {
        var userIds = await _db.BillingEvents.Select(b => b.UserId).Distinct()
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        var result = new List<BillingSummaryDtoResponse>();
        foreach (var uid in userIds) result.Add(await GetSummaryAsync(uid));
        return result;
    }

    public async Task<string> GenerateInvoiceHtmlAsync(string invoiceNumber)
    {
        var ev = await GetInvoiceAsync(invoiceNumber);
        if (ev == null) return "<html><body>Invoice not found</body></html>";
        var statusBadge = ev.Status == PaymentStatus.Paid
            ? "<span style='background:#d4edda;color:#155724;padding:3px 10px;border-radius:999px;font-size:11px;font-weight:600'>PAID</span>"
            : "<span style='background:#fff3cd;color:#856404;padding:3px 10px;border-radius:999px;font-size:11px;font-weight:600'>PENDING</span>";
        var paidSection = ev.Status == PaymentStatus.Paid
            ? $"<div style='text-align:center;margin:20px 0'><div style='display:inline-block;border:3px solid #2d6e2d;color:#2d6e2d;padding:8px 24px;border-radius:8px;font-size:20px;font-weight:900;transform:rotate(-8deg);letter-spacing:4px;opacity:0.7'>PAID</div></div><div style='text-align:center;color:#155724;font-size:12px'>Paid {ev.PaidAt:dd/MM/yyyy} via {ev.PaymentMethod ?? "—"}{(ev.PaymentRef != null ? $" · Ref: {ev.PaymentRef}" : "")}</div>"
            : $"<div style='background:#fff3cd;border:1px solid #ffc107;border-radius:8px;padding:12px 16px;margin-top:16px;font-size:12px;color:#856404'><strong>Payment Instructions</strong><br>Bank: Access Bank | Account: 0123456789 | Name: AgroVest Africa Ltd<br>Reference: <strong>{invoiceNumber}</strong></div>";
        return $@"<!DOCTYPE html><html><head><meta charset='UTF-8'><style>body{{font-family:Arial,sans-serif;max-width:680px;margin:40px auto;color:#111;font-size:13px}}.header{{display:flex;justify-content:space-between;border-bottom:2px solid #2d6e2d;padding-bottom:20px;margin-bottom:24px}}.brand{{font-size:22px;font-weight:700;color:#2d6e2d}}table{{width:100%;border-collapse:collapse;margin:20px 0}}th{{background:#f4f4f4;padding:8px 12px;text-align:left;font-size:12px;border:1px solid #ddd}}td{{padding:8px 12px;border:1px solid #ddd;font-size:12px}}.footer{{margin-top:32px;border-top:1px solid #ddd;padding-top:16px;color:#666;font-size:11px}}</style></head><body>
<div class='header'><div><div class='brand'>AgroVest Africa</div><div style='color:#666;font-size:12px'>Agricultural Finance and Survey Platform</div><div style='margin-top:12px;font-size:12px;color:#555'>Billed to:<br><strong>{ev.User?.FullName}</strong><br>{ev.User?.Email}<br>{ev.User?.State}, Nigeria</div></div>
<div style='text-align:right'><div style='font-size:18px;font-weight:700;color:#2d6e2d'>{invoiceNumber}</div><div style='font-size:12px;color:#555;margin:4px 0'>Date: {ev.CreatedAt:dd/MM/yyyy}</div>{(ev.DueDate.HasValue ? $"<div style='font-size:12px;color:#555'>Due: {ev.DueDate:dd/MM/yyyy}</div>" : "")}<div style='margin-top:8px'>{statusBadge}</div></div></div>
<table><thead><tr><th>Description</th><th>Type</th><th style='text-align:right'>Amount (N)</th></tr></thead><tbody>
<tr><td>{ev.EntityRef ?? ev.EventType.ToString()}</td><td>{ev.EventType}</td><td style='text-align:right'>N{ev.AmountNgn:N2}</td></tr>
{(ev.CommissionPct.HasValue ? $"<tr><td colspan='2' style='color:#666;font-size:11px'>Commission rate: {ev.CommissionPct}%</td><td></td></tr>" : "")}
<tr style='font-weight:700;background:#f9f9f9'><td colspan='2'>Total Due</td><td style='text-align:right'>N{ev.AmountNgn:N2}</td></tr>
</tbody></table>
{paidSection}
<div class='footer'>AgroVest Africa Limited · Nigeria · support@agrovest.africa<br>Computer-generated invoice. No signature required. &copy; {DateTime.UtcNow.Year} AgroVest Africa.</div>
</body></html>";
    }

    private async Task<BillingEvent> CreateEventAsync(
        Guid userId, BillingEventType type, Guid? entityId, string entityRef,
        decimal amount, decimal? commissionPct, PaymentStatus status = PaymentStatus.Pending,
        DateTime? due = null, string? notes = null)
    {
        var invoiceNum = await _db.Database
            .SqlQuery<string>($"SELECT next_invoice_number()").FirstAsync();
        var ev = new BillingEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            EventType = type,
            EntityId = entityId,
            EntityRef = entityRef,
            AmountNgn = amount,
            CommissionPct = commissionPct,
            Status = status,
            InvoiceNumber = invoiceNum,
            DueDate = due,
            Notes = notes,
            PaidAt = status == PaymentStatus.Paid ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow,
        };
        _db.BillingEvents.Add(ev);
        await _db.SaveChangesAsync();
        return ev;
    }

    private static BillingEventDto ToDto(BillingEvent b) => new(
        b.Id, b.EventType.ToString(), b.EntityRef, b.AmountNgn, b.CommissionPct,
        b.Status.ToString(), b.InvoiceNumber, b.PaymentMethod,
        b.PaidAt?.ToString("O"), b.DueDate?.ToString("O"), b.CreatedAt.ToString("O"));
}