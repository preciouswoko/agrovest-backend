using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using static Confluent.Kafka.ConfigPropertyNames;

namespace AgroVest.Infrastructure.Services;

public interface IApprovalService
{
    Task<Approval> SubmitAsync(Guid submittedBy, ApprovalEntityType type, Guid entityId, string entityRef, string? notes = null);
    Task<List<ApprovalDto>> ListPendingAsync(string? entityType, int page, int pageSize);
    Task<List<ApprovalDto>> ListAllAsync(string? status, int page, int pageSize);
    Task<(bool ok, string? error)> ReviewAsync(Guid approvalId, Guid reviewerId, string decision, string? reason);
    Task<ApprovalDto?> GetForEntityAsync(Guid entityId);
}

public class ApprovalService : IApprovalService
{
    private readonly AgroVestDbContext _db;
    private readonly IBillingService _billing;

    public ApprovalService(AgroVestDbContext db, IBillingService billing)
    { _db = db; _billing = billing; }

    public async Task<Approval> SubmitAsync(Guid submittedBy, ApprovalEntityType type,
        Guid entityId, string entityRef, string? notes = null)
    {
        var existing = await _db.Approvals
            .Where(a => a.EntityId == entityId && a.Status == ApprovalStatus.Pending)
            .FirstOrDefaultAsync();
        if (existing != null)
        { existing.Status = ApprovalStatus.Rejected; existing.RejectionReason = "Superseded by new submission"; }

        var approval = new Approval
        {
            Id = Guid.NewGuid(),
            EntityType = type,
            EntityId = entityId,
            EntityRef = entityRef,
            SubmittedBy = submittedBy,
            Status = ApprovalStatus.Pending,
            Notes = notes,
            SubmittedAt = DateTime.UtcNow,
        };
        _db.Approvals.Add(approval);
        await _db.SaveChangesAsync();
        return approval;
    }

    public async Task<List<ApprovalDto>> ListPendingAsync(string? entityType, int page, int pageSize)
    {
        var q = _db.Approvals.Include(a => a.Submitter)
            .Where(a => a.Status == ApprovalStatus.Pending || a.Status == ApprovalStatus.UnderReview);
        if (!string.IsNullOrEmpty(entityType) && Enum.TryParse<ApprovalEntityType>(entityType, true, out var et))
            q = q.Where(a => a.EntityType == et);
        var items = await q.OrderBy(a => a.SubmittedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        return items.Select(ToDto).ToList();
    }

    public async Task<List<ApprovalDto>> ListAllAsync(string? status, int page, int pageSize)
    {
        var q = _db.Approvals.Include(a => a.Submitter).Include(a => a.Reviewer).AsQueryable();
        if (!string.IsNullOrEmpty(status) && Enum.TryParse<ApprovalStatus>(status, true, out var s))
            q = q.Where(a => a.Status == s);
        var items = await q.OrderByDescending(a => a.SubmittedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        return items.Select(ToDto).ToList();
    }

    public async Task<(bool ok, string? error)> ReviewAsync(
        Guid approvalId, Guid reviewerId, string decision, string? reason)
    {
        var reviewer = await _db.Users.FindAsync(reviewerId);
        if (reviewer?.Role is not (UserRole.Admin or UserRole.SuperAdmin))
            return (false, "Only Admin or SuperAdmin can review approvals.");

        var approval = await _db.Approvals.Include(a => a.Submitter)
            .FirstOrDefaultAsync(a => a.Id == approvalId);
        if (approval == null) return (false, "Approval not found.");
        if (approval.Status is ApprovalStatus.Approved or ApprovalStatus.Rejected)
            return (false, "This approval has already been finalised.");

        var newStatus = decision.ToLower() switch
        {
            "approve" => ApprovalStatus.Approved,
            "reject" => ApprovalStatus.Rejected,
            "suspend" => ApprovalStatus.Suspended,
            "review" => ApprovalStatus.UnderReview,
            _ => ApprovalStatus.Pending,
        };
        approval.Status = newStatus; approval.ReviewedBy = reviewerId;
        approval.ReviewedAt = DateTime.UtcNow; approval.RejectionReason = reason;
        await ApplyDecisionAsync(approval, newStatus);
        await _db.SaveChangesAsync();
        return (true, null);
    }

    public async Task<ApprovalDto?> GetForEntityAsync(Guid entityId)
    {
        var a = await _db.Approvals.Include(a => a.Submitter).Include(a => a.Reviewer)
            .Where(a => a.EntityId == entityId).OrderByDescending(a => a.SubmittedAt).FirstOrDefaultAsync();
        return a == null ? null : ToDto(a);
    }

    private async Task ApplyDecisionAsync(Approval approval, ApprovalStatus status)
    {
        switch (approval.EntityType)
        {
            case ApprovalEntityType.Product:
                var product = await _db.Set<Product>().FindAsync(approval.EntityId);
                if (product != null)
                {
                    product.Status = status switch
                    {
                        ApprovalStatus.Approved => ProductStatus.Active,
                        ApprovalStatus.Rejected => ProductStatus.Rejected,
                        ApprovalStatus.Suspended => ProductStatus.Suspended,
                        _ => product.Status,
                    };
                    product.ApprovalId = approval.Id;
                }
                break;
            case ApprovalEntityType.Survey:
                if (status == ApprovalStatus.Approved)
                {
                    var survey = await _db.Set<SurveyJob>().FindAsync(approval.EntityId);
                    if (survey != null)
                        await _billing.ChargeSurveyFeeAsync(survey.AgentId, survey.Id, "Survey approved");
                }
                break;
            case ApprovalEntityType.UserRegistration:
                var user = await _db.Users.FindAsync(approval.EntityId);
                if (user != null) user.IsActive = status == ApprovalStatus.Approved;
                break;
        }
    }

    private static ApprovalDto ToDto(Approval a) => new(
        a.Id, a.EntityType.ToString(), a.EntityId, a.EntityRef,
        a.Submitter?.FullName ?? "—", a.Submitter?.Email ?? "—",
        a.Status.ToString(), a.Notes, a.RejectionReason,
        a.SubmittedAt.ToString("O"), a.ReviewedAt?.ToString("O"));
}