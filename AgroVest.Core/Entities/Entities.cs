// AgroVest.Core — Domain Entities
// Mirrors the PostgreSQL schema with clean domain model

namespace AgroVest.Core.Entities;

public abstract class BaseEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public enum UserRole { Farmer, Agent, Admin, Investor, SuperAdmin , FieldAgent }
public enum FarmStatus { Active, Fallow, Harvested, Flooded }
public enum CropStage { Planting, Germination, Vegetative, Flowering, Ripening, Harvest }
public enum LoanStatus { Pending, Approved, Disbursed, Repaying, Completed, Defaulted }
public enum TransactionType { LoanDisbursement, Repayment, InputPurchase, ProduceSale, InsurancePayout }
public enum AlertSeverity { Info, Warning, Critical }
public enum OrderStatus { Pending, Confirmed, Processing, Shipped, Delivered, Cancelled }

public class User : BaseEntity
{
    public long SnowflakeId { get; set; }
    public string Email { get; set; } = "";
    public string? Phone { get; set; }
    public string FullName { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Farmer;
    public string PasswordHash { get; set; } = "";
    public string? AvatarUrl { get; set; }
    public string? State { get; set; }
    public string? Lga { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? LastLogin { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Farm> Farms { get; set; } = new List<Farm>();
    public ICollection<Loan> Loans { get; set; } = new List<Loan>();
    public ICollection<Alert> Alerts { get; set; } = new List<Alert>();
}

public class CooperativeCluster : BaseEntity
{
    public string Name { get; set; } = "";
    public string State { get; set; } = "";
    public string Lga { get; set; } = "";
    public Guid? AgentId { get; set; }
    public User? Agent { get; set; }
    public int MaxMembers { get; set; } = 20;
    public decimal CreditPool { get; set; }

    public ICollection<CooperativeMember> Members { get; set; } = new List<CooperativeMember>();
}

public class CooperativeMember
{
    public Guid ClusterId { get; set; }
    public CooperativeCluster Cluster { get; set; } = null!;
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
    public decimal GuaranteeLimit { get; set; }
    public bool IsGuarantor { get; set; }
}

public class Farm : BaseEntity
{
    public Guid FarmerId { get; set; }
    public User Farmer { get; set; } = null!;
    public Guid? ClusterId { get; set; }
    public CooperativeCluster? Cluster { get; set; }
    public string Name { get; set; } = "";
    public decimal SizeHectares { get; set; }
    public FarmStatus Status { get; set; } = FarmStatus.Active;
    // Stored as WKT for API serialization; EF Core maps to PostGIS geometry
    public string? CentroidWkt { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string State { get; set; } = "";
    public string Lga { get; set; } = "";
    public string? SoilType { get; set; }
    public decimal? NdviScore { get; set; }
    public DateTime? LastSatellite { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<CropSeason> CropSeasons { get; set; } = new List<CropSeason>();
    public ICollection<Alert> Alerts { get; set; } = new List<Alert>();
    public ICollection<WeatherReading> WeatherReadings { get; set; } = new List<WeatherReading>();
}

public class CropSeason : BaseEntity
{
    public Guid FarmId { get; set; }
    public Farm Farm { get; set; } = null!;
    public string CropType { get; set; } = "";
    public string? Variety { get; set; }
    public CropStage Stage { get; set; } = CropStage.Planting;
    public DateOnly PlantedDate { get; set; }
    public DateOnly? ExpectedHarvest { get; set; }
    public DateOnly? ActualHarvest { get; set; }
    public decimal? PlantedArea { get; set; }
    public decimal? ExpectedYieldKg { get; set; }
    public decimal? ActualYieldKg { get; set; }
    public decimal InputCost { get; set; }
    public decimal Revenue { get; set; }
    public decimal? ProfitMargin { get; set; } // computed in DB
}

public class Loan : BaseEntity
{
    public Guid FarmerId { get; set; }
    public User Farmer { get; set; } = null!;
    public Guid? ClusterId { get; set; }
    public CooperativeCluster? Cluster { get; set; }
    public Guid? CropSeasonId { get; set; }
    public CropSeason? CropSeason { get; set; }
    public decimal Amount { get; set; }
    public decimal InterestRate { get; set; } = 5.0m;
    public LoanStatus Status { get; set; } = LoanStatus.Pending;
    public decimal? MlCreditScore { get; set; }
    public decimal? SocialScore { get; set; }
    public decimal? CombinedScore { get; set; } // computed in DB
    public DateTime? DisbursedAt { get; set; }
    public DateOnly? DueDate { get; set; }
    public DateTime? RepaidAt { get; set; }
    public string? IdempotencyKey { get; set; }
}

public class Transaction : BaseEntity
{
    public long SnowflakeId { get; set; }
    public Guid? UserId { get; set; }
    public User? User { get; set; }
    public Guid? LoanId { get; set; }
    public Loan? Loan { get; set; }
    public TransactionType Type { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "NGN";
    public string? Description { get; set; }
    public Dictionary<string, object>? Metadata { get; set; }
    public string? IdempotencyKey { get; set; }
    public string Status { get; set; } = "completed";
}

public class InputsInventory : BaseEntity
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public int StockQuantity { get; set; }
    public int ReorderLevel { get; set; } = 100;
    public string? Supplier { get; set; }
    public string? ImageUrl { get; set; }
}

public class Order : BaseEntity
{
    public Guid FarmerId { get; set; }
    public User Farmer { get; set; } = null!;
    public Guid? FarmId { get; set; }
    public Farm? Farm { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Pending;
    public decimal TotalAmount { get; set; }
    public string? DeliveryAddress { get; set; }
    public string? IdempotencyKey { get; set; }

    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();
}

public class OrderItem : BaseEntity
{
    public Guid OrderId { get; set; }
    public Order Order { get; set; } = null!;
    public Guid InventoryId { get; set; }
    public InputsInventory Inventory { get; set; } = null!;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TotalPrice { get; set; } // computed in DB
}

public class WeatherReading : BaseEntity
{
    public Guid FarmId { get; set; }
    public Farm Farm { get; set; } = null!;
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
    public decimal? TemperatureC { get; set; }
    public decimal? HumidityPct { get; set; }
    public decimal? RainfallMm { get; set; }
    public decimal? WindSpeedKph { get; set; }
    public decimal? UvIndex { get; set; }
    public string Source { get; set; } = "openweather";
}

public class Alert : BaseEntity
{
    public Guid? FarmId { get; set; }
    public Farm? Farm { get; set; }
    public Guid FarmerId { get; set; }
    public User Farmer { get; set; } = null!;
    public AlertSeverity Severity { get; set; } = AlertSeverity.Info;
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public bool IsRead { get; set; }
    public Dictionary<string, object>? Metadata { get; set; }
}

public class NormConversation : BaseEntity
{
    public Guid FarmerId { get; set; }
    public User Farmer { get; set; } = null!;
    public Guid? FarmId { get; set; }
    public Farm? Farm { get; set; }
    public List<NormMessage> Messages { get; set; } = new();
    public Dictionary<string, object>? Context { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class NormMessage
{
    public string Role { get; set; } = ""; // user | assistant
    public string Content { get; set; } = "";
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

// Read models (from materialized views)
public class FarmPerformanceView
{
    public Guid FarmId { get; set; }
    public string FarmName { get; set; } = "";
    public Guid FarmerId { get; set; }
    public string FarmerName { get; set; } = "";
    public string State { get; set; } = "";
    public string Lga { get; set; } = "";
    public decimal SizeHectares { get; set; }
    public decimal? NdviScore { get; set; }
    public string FarmStatus { get; set; } = "";
    public long TotalSeasons { get; set; }
    public decimal AvgYieldKg { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal TotalCosts { get; set; }
    public decimal NetProfit { get; set; }
    public decimal AvgMarginPct { get; set; }
    public DateOnly? LastPlanted { get; set; }
    public long CompletedSeasons { get; set; }
}

public class PlatformStats
{
    public long TotalFarmers { get; set; }
    public long ActiveFarms { get; set; }
    public decimal TotalLoansNgn { get; set; }
    public decimal TotalYieldKg { get; set; }
    public long DefaultedLoans { get; set; }
    public decimal AvgCreditScore { get; set; }
    public DateTime RefreshedAt { get; set; }
}
// ─── OTP / Email Invite ───────────────────────────────────────────────────────
public enum OtpPurpose { EmailVerification, PasswordReset, LoginMFA, AdminInvite }

public class OtpToken
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public OtpPurpose Purpose { get; set; }
    public string? Role { get; set; }
    public Guid? InvitedBy { get; set; }
    public string? InviteCode { get; set; }   // long token in email link
    public bool IsUsed { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }

    public User? InvitedByUser { get; set; }
}
// ─── Approval Workflow ───────────────────────────────────────────────────────
public enum ApprovalEntityType
{
    Product, LoanApplication, Survey, UserRegistration, AdminAction,  Loan, OrderDispute, AgentVerification
}
public enum ApprovalStatus { Pending, Approved, Rejected, Escalated, UnderReview, Suspended }

public class ApprovalRequest
{
    public Guid Id { get; set; }
    public ApprovalEntityType EntityType { get; set; }
    public Guid EntityId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public Guid RequestedBy { get; set; }
    public Guid? ReviewedBy { get; set; }
    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;
    public string? RejectionReason { get; set; }
    public Dictionary<string, object>? Metadata { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }

    public User Requester { get; set; } = null!;
    public User? Reviewer { get; set; }
}

// ─── Billing ─────────────────────────────────────────────────────────────────
public enum BillingEventStatus
{
    Subscription, SurveyFee, MarketplaceCommission, LoanCommission, ManualCharge
}
public enum BillingStatus { Pending, Paid, Failed, Waived, Refunded }

public class BillingInvoice
{
    public Guid Id { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    //  public BillingEvent EventType { get; set; }
    public BillingEventType EventType { get; set; }

    public Guid? ReferenceId { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Subtotal { get; set; }
    public decimal CommissionRate { get; set; }
    public decimal CommissionAmt { get; set; }
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "NGN";
    public BillingStatus Status { get; set; } = BillingStatus.Pending;
    public DateTime? DueDate { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? PaymentRef { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Dictionary<string, object>? Metadata { get; set; }

    public User User { get; set; } = null!;
}

// ─── Subscription ─────────────────────────────────────────────────────────────
public enum SubscriptionStatus { Active, Expired, Cancelled, Trial, Suspended }

public class Subscription
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Plan { get; set; } = "Standard";
    public decimal MonthlyFee { get; set; } = 2000m;
    public SubscriptionStatus Status { get; set; } = SubscriptionStatus.Trial;
    public DateTime? TrialEndsAt { get; set; }
    public DateTime? CurrentPeriodStart { get; set; }
    public DateTime? CurrentPeriodEnd { get; set; }
    public bool AutoRenew { get; set; } = true;
    public string? PaymentRef { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime StartedAt { get; set; }
    public User User { get; set; } = null!;
   
    public DateTime ExpiresAt { get; set; }
    public DateTime? CancelledAt { get; set; }
   
}

// ─────────────────────────────────────────────────────────────────────────────
// APPROVAL, PRODUCT, BILLING & SUBSCRIPTION ENTITIES
// ─────────────────────────────────────────────────────────────────────────────

public enum ProductStatus { Draft, PendingApproval, Active, Rejected, Suspended, OutOfStock }
public enum BillingEventType { SurveyFee, MarketplaceCommission, LoanCommission, SubscriptionCharge, SubscriptionRenewal, Refund, ManualCredit }
public enum PaymentStatus { Pending, Paid, Failed, Refunded, Waived }

// ── Approval ──────────────────────────────────────────────────────────────────
public class Approval
{
    public Guid Id { get; set; }
    public ApprovalEntityType EntityType { get; set; }
    public Guid EntityId { get; set; }
    public string? EntityRef { get; set; }
    public Guid SubmittedBy { get; set; }
    public Guid? ReviewedBy { get; set; }
    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;
    public string? Notes { get; set; }
    public string? RejectionReason { get; set; }
    public DateTime SubmittedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public User? Submitter { get; set; }
    public User? Reviewer { get; set; }
    public Dictionary<string, object>? Metadata { get; set; }

}

// ── Product (marketplace listing by seller) ───────────────────────────────────
public class Product
{
    public Guid Id { get; set; }
    public Guid SellerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public int StockQuantity { get; set; }
    public int ReorderLevel { get; set; } = 10;
    public string? ImageUrl { get; set; }
    public string Images { get; set; } = "[]"; // JSON array
    public ProductStatus Status { get; set; } = ProductStatus.Draft;
    public decimal CommissionPct { get; set; } = 10m;
    public Guid? ApprovalId { get; set; }
    public bool IsFeatured { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public User? Seller { get; set; }
    public Approval? ApprovalRecord { get; set; }
}
// ── Billing event ─────────────────────────────────────────────────────────────
public class BillingEvent
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public BillingEventType EventType { get; set; }
    public Guid? EntityId { get; set; }
    public string? EntityRef { get; set; }
    public decimal AmountNgn { get; set; }
    public decimal? CommissionPct { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public string? InvoiceNumber { get; set; }
    public string? PaymentMethod { get; set; }
    public string? PaymentRef { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime? DueDate { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public User? User { get; set; }
}


// ── Deactivation log ──────────────────────────────────────────────────────────
public class Deactivation
{
    public Guid Id { get; set; }
    public Guid TargetId { get; set; }
    public string TargetType { get; set; } = string.Empty;
    public Guid DeactivatedBy { get; set; }
    public string? Reason { get; set; }
    public DateTime DeactivatedAt { get; set; }
    public DateTime? ReactivatedAt { get; set; }
    public Guid? ReactivatedBy { get; set; }
}