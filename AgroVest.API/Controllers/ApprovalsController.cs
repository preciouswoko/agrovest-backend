using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using AgroVest.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json;

namespace AgroVest.API.Controllers;

// ─────────────────────────────────────────────────────────────────────────────
// APPROVALS CONTROLLER
// GET    /api/approvals/pending          — list pending (Admin)
// GET    /api/approvals                  — list all with filters (Admin)
// GET    /api/approvals/{id}             — single approval
// POST   /api/approvals/{id}/review      — approve/reject/suspend (Admin)
// GET    /api/approvals/entity/{entityId}— approval for a specific entity
// ─────────────────────────────────────────────────────────────────────────────
[ApiController]
[Route("api/approvals")]
[Authorize]
public class ApprovalsController : ControllerBase
{
    private readonly IApprovalService _approvals;

    public ApprovalsController(IApprovalService approvals) => _approvals = approvals;

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("pending")]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> Pending(
        [FromQuery] string? entityType,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 30,
        CancellationToken ct = default)
    {
        var items = await _approvals.ListPendingAsync(entityType, page, pageSize);
        return Ok( ApiResponse<List<ApprovalDto>>.Ok(items, $"{items.Count} pending"));
    }

    [HttpGet]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> List(
        [FromQuery] string? status,
        [FromQuery] string? entityType,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 30,
        CancellationToken ct = default)
    {
        var items = await _approvals.ListAllAsync(status, page, pageSize);
        return Ok( ApiResponse<List<ApprovalDto>>.Ok(items, $"{items.Count} approvals"));
    }

    [HttpGet("entity/{entityId:guid}")]
    public async Task<IActionResult> ForEntity(Guid entityId)
    {
        var a = await _approvals.GetForEntityAsync(entityId);
        return a != null
            ? Ok( ApiResponse<ApprovalDto>.Ok(a, "OK"))
            : NotFound( ApiResponse<object>.Fail( "No approval found for this entity"));
    }

    [HttpPost("{id:guid}/review")]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> Review(Guid id, [FromBody] ReviewApprovalRequest req)
    {
        var (ok, error) = await _approvals.ReviewAsync(id, UserId, req.Decision, req.RejectionReason);
        return ok
            ? Ok( ApiResponse<object>.Ok(new { }, $"Approval {req.Decision}d"))
            : BadRequest( ApiResponse<object>.Fail( error ?? "Review failed"));
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// PRODUCTS CONTROLLER  (marketplace seller listings)
// POST   /api/products                   — seller creates product listing
// GET    /api/products                   — list active products (public)
// GET    /api/products/mine              — seller's own listings
// GET    /api/products/pending           — Admin: all pending approval
// GET    /api/products/{id}              — single product
// PATCH  /api/products/{id}              — seller updates own product
// POST   /api/products/{id}/submit       — seller submits for approval
// POST   /api/products/{id}/feature      — Admin: feature/unfeature
// DELETE /api/products/{id}              — seller deletes draft
// ─────────────────────────────────────────────────────────────────────────────
[ApiController]
[Route("api/products")]
[Authorize]
public class ProductsController : ControllerBase
{
    private readonly AgroVestDbContext _db;
    private readonly IApprovalService _approvals;

    public ProductsController(AgroVestDbContext db, IApprovalService approvals)
    { _db = db; _approvals = approvals; }

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string UserRole => User.FindFirstValue(ClaimTypes.Role) ?? "farmer";
    private bool IsAdmin => UserRole is "admin" or "superadmin";

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> List(
        [FromQuery] string? category,
        [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var q = _db.Set<Product>()
            .Include(p => p.Seller)
            .Where(p => p.Status == ProductStatus.Active);

        if (!string.IsNullOrEmpty(category)) q = q.Where(p => p.Category == category);
        if (!string.IsNullOrEmpty(search))
        {
            var s = search.ToLower();
            q = q.Where(p => p.Name.ToLower().Contains(s) || (p.Description != null && p.Description.ToLower().Contains(s)));
        }

        var total = await q.CountAsync();
        var items = await q.OrderByDescending(p => p.IsFeatured)
                           .ThenByDescending(p => p.CreatedAt)
                           .Skip((page - 1) * pageSize).Take(pageSize)
                           .ToListAsync();
        return Ok(ApiResponse<PagedResult<ProductDto>>.Ok(
    PagedResult<ProductDto>.Create(
        items.Select(ToDto).ToList(),
        total,
        page,
        pageSize),
    "OK"));
        //return Ok( ApiResponse<PagedResult<ProductDto>>.Ok(
        //    new PagedResult<ProductDto>(items.Select(ToDto).ToList(), total, page, pageSize),
        //    "OK"));
    }

    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var total = await _db.Set<Product>().CountAsync(p => p.SellerId == UserId);
        var items = await _db.Set<Product>()
            .Include(p => p.Seller)
            .Where(p => p.SellerId == UserId)
            .OrderByDescending(p => p.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync();

      
        return Ok(ApiResponse<PagedResult<ProductDto>>.Ok(
    PagedResult<ProductDto>.Create(
        items.Select(ToDto).ToList(),
        total,
        page,
        pageSize),
    "OK"));
        //return Ok(ApiResponse<PagedResult<ProductDto>>.Ok(
        //    new PagedResult<ProductDto>(items.Select(ToDto).ToList(), total, page, pageSize),
        //    "OK"));
    }

    [HttpGet("pending")]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> Pending()
    {
        var items = await _db.Set<Product>()
            .Include(p => p.Seller)
            .Where(p => p.Status == ProductStatus.PendingApproval)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync();
        return Ok( ApiResponse<List<ProductDto>>.Ok(items.Select(ToDto).ToList(), $"{items.Count} pending"));
    }

    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> Get(Guid id)
    {
        var p = await _db.Set<Product>().Include(p => p.Seller).FirstOrDefaultAsync(p => p.Id == id);
        if (p == null) return NotFound( ApiResponse<object>.Fail( "Product not found"));
        // Non-owners can only see Active products
        if (!IsAdmin && p.SellerId != UserId && p.Status != ProductStatus.Active)
            return NotFound( ApiResponse<object>.Fail( "Product not found"));
        return Ok( ApiResponse<ProductDto>.Ok(ToDto(p), "OK"));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateProductRequest req)
    {
        var product = new Product
        {
            Id = Guid.NewGuid(),
            SellerId = UserId,
            Name = req.Name,
            Description = req.Description,
            Category = req.Category,
            Unit = req.Unit,
            UnitPrice = req.UnitPrice,
            StockQuantity = req.StockQuantity,
            ImageUrl = req.ImageUrl,
            Status = ProductStatus.Draft,
            CommissionPct = 10m,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        _db.Set<Product>().Add(product);
        await _db.SaveChangesAsync();
        return Ok( ApiResponse<ProductDto>.Ok(ToDto(product), "Product created as draft. Submit for approval when ready."));
    }

    [HttpPatch("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateProductRequest req)
    {
        var p = await _db.Set<Product>().FindAsync(id);
        if (p == null) return NotFound( ApiResponse<object>.Fail( "Product not found"));
        if (!IsAdmin && p.SellerId != UserId)
            return Forbid();
        if (!IsAdmin && p.Status == ProductStatus.Active)
            return BadRequest( ApiResponse<object>.Fail( "Cannot edit an active product. Submit a revision instead."));

        if (req.Name != null) p.Name = req.Name;
        if (req.Description != null) p.Description = req.Description;
        if (req.UnitPrice != null) p.UnitPrice = req.UnitPrice.Value;
        if (req.StockQuantity != null) p.StockQuantity = req.StockQuantity.Value;
        if (req.ImageUrl != null) p.ImageUrl = req.ImageUrl;
        if (req.IsFeatured != null && IsAdmin) p.IsFeatured = req.IsFeatured.Value;
        p.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        await _db.Entry(p).Reference(x => x.Seller).LoadAsync();
        return Ok( ApiResponse<ProductDto>.Ok(ToDto(p), "Product updated"));
    }

    [HttpPost("{id:guid}/submit")]
    public async Task<IActionResult> Submit(Guid id)
    {
        var p = await _db.Set<Product>().Include(x => x.Seller).FirstOrDefaultAsync(x => x.Id == id);
        if (p == null) return NotFound( ApiResponse<object>.Fail( "Product not found"));
        if (p.SellerId != UserId && !IsAdmin)
            return Forbid();
        if (p.Status is not (ProductStatus.Draft or ProductStatus.Rejected))
            return BadRequest( ApiResponse<object>.Fail( $"Cannot submit a product with status '{p.Status}'"));

        p.Status = ProductStatus.PendingApproval;
        p.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        // Create approval record
        await _approvals.SubmitAsync(UserId, ApprovalEntityType.Product, id,
            $"{p.Name} by {p.Seller?.FullName}");

        return Ok( ApiResponse<object>.Ok(new { }, "Product submitted for admin approval. You will be notified once reviewed."));
    }

    [HttpPost("{id:guid}/feature")]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> Feature(Guid id, [FromBody] bool featured)
    {
        var p = await _db.Set<Product>().FindAsync(id);
        if (p == null) return NotFound( ApiResponse<object>.Fail( "Product not found"));
        p.IsFeatured = featured;
        p.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok( ApiResponse<object>.Ok(new { }, featured ? "Product featured" : "Product unfeatured"));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var p = await _db.Set<Product>().FindAsync(id);
        if (p == null) return NotFound( ApiResponse<object>.Fail( "Product not found"));
        if (p.SellerId != UserId && !IsAdmin) return Forbid();
        if (p.Status == ProductStatus.Active && !IsAdmin)
            return BadRequest( ApiResponse<object>.Fail( "Cannot delete an active product. Suspend it first."));
        _db.Set<Product>().Remove(p);
        await _db.SaveChangesAsync();
        return Ok( ApiResponse<object>.Ok(new { }, "Product deleted"));
    }

    private static ProductDto ToDto(Product p) => new(
        p.Id, p.SellerId, p.Seller?.FullName ?? "—",
        p.Name, p.Description, p.Category, p.Unit, p.UnitPrice,
        p.StockQuantity, p.ImageUrl, p.Status.ToString(),
        p.CommissionPct, p.IsFeatured, p.CreatedAt.ToString("O"),
        p.ApprovalRecord?.Status.ToString());
}

// ─────────────────────────────────────────────────────────────────────────────
// BILLING CONTROLLER
// GET    /api/billing/summary            — user's billing summary
// GET    /api/billing/history            — paginated billing events
// GET    /api/billing/invoice/{number}   — single invoice
// GET    /api/billing/invoice/{number}/html — HTML invoice for download
// POST   /api/billing/invoice/{id}/pay   — Admin marks invoice as paid
// GET    /api/billing/subscription       — user's subscription status
// POST   /api/billing/subscription/cancel— cancel subscription
// GET    /api/billing/admin/overview     — Admin: all users billing
// ─────────────────────────────────────────────────────────────────────────────
[ApiController]
[Route("api/billing")]
[Authorize]
public class BillingController : ControllerBase
{
    private readonly IBillingService _billing;

    public BillingController(IBillingService billing) => _billing = billing;

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string UserRole => User.FindFirstValue(ClaimTypes.Role) ?? "farmer";
    private bool IsAdmin => UserRole is "admin" or "superadmin";

    [HttpGet("summary")]
    public async Task<IActionResult> Summary()
    {
        var summary = await _billing.GetSummaryAsync(UserId);
        return Ok( ApiResponse<BillingSummaryDtoResponse>.Ok(summary, "OK"));
    }

    [HttpGet("history")]
    public async Task<IActionResult> History([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var events = await _billing.GetHistoryAsync(UserId, page, pageSize);
        return Ok( ApiResponse<List<BillingEventDto>>.Ok(events, $"{events.Count} events"));
    }

    [HttpGet("invoice/{invoiceNumber}")]
    public async Task<IActionResult> Invoice(string invoiceNumber)
    {
        var ev = await _billing.GetInvoiceAsync(invoiceNumber);
        if (ev == null) return NotFound( ApiResponse<object>.Fail( "Invoice not found"));
        // Users can only see their own invoices (admins see all)
        if (!IsAdmin && ev.UserId != UserId)
            return Forbid();

        var dto = new BillingEventDto(ev.Id, ev.EventType.ToString(), ev.EntityRef, ev.AmountNgn,
            ev.CommissionPct, ev.Status.ToString(), ev.InvoiceNumber, ev.PaymentMethod,
            ev.PaidAt?.ToString("O"), ev.DueDate?.ToString("O"), ev.CreatedAt.ToString("O"));
        return Ok( ApiResponse<BillingEventDto>.Ok(dto, "OK"));
    }

    [HttpGet("invoice/{invoiceNumber}/html")]
    [AllowAnonymous] // public link — invoice number is the secret
    public async Task<IActionResult> InvoiceHtml(string invoiceNumber)
    {
        var html = await _billing.GenerateInvoiceHtmlAsync(invoiceNumber);
        return Content(html, "text/html");
    }

    [HttpPost("invoice/{id:guid}/pay")]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> MarkPaid(Guid id, [FromBody] MarkPaidRequest req)
    {
        var ok = await _billing.MarkPaidAsync(id, UserId, req.PaymentMethod, req.PaymentRef);
        return ok
            ? Ok( ApiResponse<object>.Ok(new { }, "Invoice marked as paid"))
            : BadRequest( ApiResponse<object>.Fail( "Failed — check permissions and invoice ID"));
    }

    [HttpGet("subscription")]
    public async Task<IActionResult> Subscription()
    {
        var sub = await _billing.GetSubscriptionAsync(UserId);
        return Ok( ApiResponse<SubscriptionDto1>.Ok(sub, "OK"));
    }

    [HttpPost("subscription/cancel")]
    public async Task<IActionResult> CancelSubscription()
    {
        var ok = await _billing.CancelSubscriptionAsync(UserId);
        return ok
            ? Ok( ApiResponse<object>.Ok(new { }, "Subscription cancelled. Access continues until period ends."))
            : NotFound( ApiResponse<object>.Fail( "No active subscription found"));
    }

    [HttpGet("admin/overview")]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> AdminOverview([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var summaries = await _billing.GetAdminOverviewAsync(page, pageSize);
        return Ok( ApiResponse<List<BillingSummaryDtoResponse>>.Ok(summaries, $"{summaries.Count} users"));
    }

    // Admin: manually trigger a billing event
    [HttpPost("admin/charge-survey/{surveyId:guid}")]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> ChargeSurveyFee(Guid surveyId)
    {
        var ev = await _billing.ChargeSurveyFeeAsync(UserId, surveyId, "Admin-triggered survey fee");
        return Ok( ApiResponse<object>.Ok(new { invoiceNumber = ev.InvoiceNumber },
            $"Survey fee charged: {ev.InvoiceNumber}"));
    }

    [HttpPost("admin/credit/{userId:guid}")]
    [Authorize(Roles = "admin,superadmin")]
    public async Task<IActionResult> AddCredit(Guid userId, [FromBody] AddCreditRequest req)
    {
        var ev = await _billing.AddCreditAsync(userId, req.Amount, req.Reason);
        return Ok( ApiResponse<object>.Ok(new { invoiceNumber = ev.InvoiceNumber },
            $"Credit added: {ev.InvoiceNumber}"));
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// DEACTIVATION CONTROLLER
// PATCH  /api/admin/users/{id}/deactivate   — Admin deactivates user
// PATCH  /api/admin/users/{id}/activate     — Admin reactivates user
// PATCH  /api/admin/products/{id}/suspend   — Admin suspends product
// PATCH  /api/admin/products/{id}/activate  — Admin reactivates product
// GET    /api/admin/deactivations           — log of all deactivations
//
// SuperAdmin-only:
// PATCH  /api/admin/users/{id}/superadmin-deactivate — deactivate any user incl. admins
// ─────────────────────────────────────────────────────────────────────────────
[ApiController]
[Route("api/admin")]
[Authorize(Roles = "admin,superadmin")]
public class AdminController : ControllerBase
{
    private readonly AgroVestDbContext _db;

    public AdminController(AgroVestDbContext db) => _db = db;

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string UserRole => (User.FindFirstValue(ClaimTypes.Role) ?? "").ToLower();
    private bool IsSuperAdmin => UserRole == "superadmin";

    // ── Deactivate user ────────────────────────────────────────────────────────
    [HttpPatch("users/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivateUser(Guid id, [FromBody] DeactivateRequest req)
    {
        var target = await _db.Users.FindAsync(id);
        if (target == null) return NotFound( ApiResponse<object>.Fail( "User not found"));

        // Admin can only deactivate non-admin users; SuperAdmin can deactivate anyone
        if (!IsSuperAdmin && target.Role is AgroVest.Core.Entities.UserRole.Admin or AgroVest.Core.Entities.UserRole.SuperAdmin)
            return StatusCode(403,  ApiResponse<object>.Fail( "Only SuperAdmin can deactivate Admin accounts"));

        target.IsActive = false;
        target.UpdatedAt = DateTime.UtcNow;

        _db.Set<Deactivation>().Add(new Deactivation
        {
            Id = Guid.NewGuid(),
            TargetId = id,
            TargetType = "User",
            DeactivatedBy = UserId,
            Reason = req.Reason,
            DeactivatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        return Ok( ApiResponse<object>.Ok(new { }, $"{target.FullName} deactivated"));
    }

    // ── Reactivate user ────────────────────────────────────────────────────────
    [HttpPatch("users/{id:guid}/activate")]
    public async Task<IActionResult> ActivateUser(Guid id)
    {
        var target = await _db.Users.FindAsync(id);
        if (target == null) return NotFound( ApiResponse<object>.Fail( "User not found"));

        target.IsActive = true;
        target.UpdatedAt = DateTime.UtcNow;

        var log = await _db.Set<Deactivation>()
            .Where(d => d.TargetId == id && d.TargetType == "User" && d.ReactivatedAt == null)
            .FirstOrDefaultAsync();
        if (log != null) { log.ReactivatedAt = DateTime.UtcNow; log.ReactivatedBy = UserId; }

        await _db.SaveChangesAsync();
        return Ok( ApiResponse<object>.Ok(new { }, $"{target.FullName} reactivated"));
    }

    // ── Suspend product ────────────────────────────────────────────────────────
    [HttpPatch("products/{id:guid}/suspend")]
    public async Task<IActionResult> SuspendProduct(Guid id, [FromBody] DeactivateRequest req)
    {
        var p = await _db.Set<Product>().FindAsync(id);
        if (p == null) return NotFound( ApiResponse<object>.Fail( "Product not found"));
        p.Status = ProductStatus.Suspended;
        p.UpdatedAt = DateTime.UtcNow;

        _db.Set<Deactivation>().Add(new Deactivation
        {
            Id = Guid.NewGuid(),
            TargetId = id,
            TargetType = "Product",
            DeactivatedBy = UserId,
            Reason = req.Reason,
            DeactivatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        return Ok( ApiResponse<object>.Ok(new { }, "Product suspended"));
    }

    // ── Reactivate product ─────────────────────────────────────────────────────
    [HttpPatch("products/{id:guid}/activate")]
    public async Task<IActionResult> ActivateProduct(Guid id)
    {
        var p = await _db.Set<Product>().FindAsync(id);
        if (p == null) return NotFound( ApiResponse<object>.Fail( "Product not found"));
        p.Status = ProductStatus.Active;
        p.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok( ApiResponse<object>.Ok(new { }, "Product reactivated"));
    }

    // ── Deactivation log ──────────────────────────────────────────────────────
    [HttpGet("deactivations")]
    public async Task<IActionResult> DeactivationLog(
        [FromQuery] string? targetType, [FromQuery] int page = 1, [FromQuery] int pageSize = 30)
    {
        var q = _db.Set<Deactivation>().AsQueryable();
        if (!string.IsNullOrEmpty(targetType)) q = q.Where(d => d.TargetType == targetType);

        var items = await q.OrderByDescending(d => d.DeactivatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync();

        var result = items.Select(d => new
        {
            d.Id,
            d.TargetId,
            d.TargetType,
            d.Reason,
            DeactivatedAt = d.DeactivatedAt.ToString("O"),
            ReactivatedAt = d.ReactivatedAt?.ToString("O"),
        }).ToList();

        return Ok( ApiResponse<object>.Ok(result, $"{items.Count} records"));
    }
}

// ─── Extra DTOs needed by the new controllers ─────────────────────────────────
public record DeactivateRequest(string? Reason);
public record AddCreditRequest(decimal Amount, string Reason);