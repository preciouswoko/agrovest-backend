// AgroVest.Core — DTOs & Response Models

namespace AgroVest.Core.DTOs;

// ─── Auth ───
public record LoginRequest(string Email, string Password);
public record LoginResponse(string Token, string RefreshToken, UserDto User, DateTime ExpiresAt);

public record RegisterRequest(
    string FullName,
    string Email,
    string Password,
    string Phone,
    string Role,        // Farmer | FieldAgent | Admin | Investor
    string? State,
    string? Lga,
    string? InviteCode  // Required for Admin/Agent registration
);

public record UpdateUserRequest(
    string? FullName,
    string? Phone,
    string? State,
    string? Lga,
    string? Role,       // Admin only — change another user's role
    bool? IsActive    // Admin only — deactivate/reactivate
);

public record UserDto(Guid Id, long SnowflakeId, string Email, string FullName, string Role,
    string? Phone, string? State, string? Lga, string? AvatarUrl, DateTime CreatedAt);

// ─── Farms ───
public record FarmDto(
    Guid Id, Guid FarmerId, string FarmerName,
    string Name, decimal SizeHectares, string Status,
    double? Latitude, double? Longitude,
    string State, string Lga, string? SoilType,
    decimal? NdviScore, DateTime? LastSatellite,
    string? ClusterName, DateTime CreatedAt,
    List<CropSeasonDto> CropSeasons);

public record FarmPerformanceDto(
    Guid FarmId, string FarmName, string FarmerName,
    string State, string Lga, decimal SizeHectares,
    decimal? NdviScore, string FarmStatus,
    long TotalSeasons, decimal AvgYieldKg,
    decimal TotalRevenue, decimal TotalCosts,
    decimal NetProfit, decimal AvgMarginPct,
    long CompletedSeasons);

public record CreateFarmRequest(
    string Name, decimal SizeHectares,
    double? Latitude, double? Longitude,
    string State, string Lga,
    string? SoilType, Guid? ClusterId);

// ─── Crop Seasons ───
public record CropSeasonDto(
    Guid Id, Guid FarmId, string CropType, string? Variety,
    string Stage, DateOnly PlantedDate, DateOnly? ExpectedHarvest,
    decimal? PlantedArea, decimal? ExpectedYieldKg, decimal? ActualYieldKg,
    decimal InputCost, decimal Revenue, decimal? ProfitMargin);

// ─── Loans ───
public record LoanDto(
    Guid Id, Guid FarmerId, string FarmerName,
    string? ClusterName, decimal Amount, decimal InterestRate,
    string Status, decimal? MlCreditScore, decimal? SocialScore,
    decimal? CombinedScore, DateTime? DisbursedAt,
    DateOnly? DueDate, DateTime CreatedAt);

public record CreateLoanRequest(
    decimal Amount, Guid? ClusterId, Guid? CropSeasonId,
    string IdempotencyKey);

public record ApproveLoanRequest(Guid LoanId, decimal MlCreditScore, decimal SocialScore);

// ─── Transactions ───
public record TransactionDto(
    Guid Id, long SnowflakeId, string? UserName,
    string Type, decimal Amount, string Currency,
    string? Description, string Status, DateTime CreatedAt);

// ─── Inventory & Orders ───
public record InventoryDto(
    Guid Id, string Name, string Category, string Unit,
    decimal UnitPrice, int StockQuantity, int ReorderLevel,
    string? Supplier, string? ImageUrl);

public record CreateOrderRequest(
    Guid FarmId, string DeliveryAddress,
    List<OrderItemRequest> Items,
    string IdempotencyKey);

public record OrderItemRequest(Guid InventoryId, int Quantity);

public record OrderDto(
    Guid Id, Guid FarmerId, string FarmerName,
    string? FarmName, string Status, decimal TotalAmount,
    string? DeliveryAddress, DateTime CreatedAt,
    List<OrderItemDto> Items);

public record OrderItemDto(
    Guid InventoryId, string ItemName, int Quantity,
    decimal UnitPrice, decimal TotalPrice);

// ─── Alerts ───
public record AlertDto(
    Guid Id, string? FarmName, string Severity,
    string Title, string Message, bool IsRead, DateTime CreatedAt);

// ─── Weather ───
public record WeatherDto(
    Guid FarmId, DateTime RecordedAt,
    decimal? TemperatureC, decimal? HumidityPct,
    decimal? RainfallMm, decimal? WindSpeedKph,
    decimal? UvIndex, string Source);

// ─── Platform Stats ───
public record PlatformStatsDto(
    long TotalFarmers, long ActiveFarms,
    decimal TotalLoansNgn, decimal TotalYieldKg,
    long DefaultedLoans, decimal AvgCreditScore,
    DateTime RefreshedAt);

// ─── Norm AI Agent ───
public record NormChatRequest(
    Guid? FarmId, string Message,
    Guid? ConversationId);

public record NormChatResponse(
    Guid ConversationId, string Reply,
    List<NormMessageDto> History,
    NormContextDto? FarmContext);

public record NormMessageDto(string Role, string Content, DateTime Timestamp);

public record NormContextDto(
    string? FarmName, string? CropType, string? Stage,
    decimal? NdviScore, string? SoilType, string? State);

// ─── Pagination ───
public record PagedResult<T>(
    List<T> Items, int TotalCount, int Page, int PageSize,
    int TotalPages, bool HasNextPage, bool HasPreviousPage)
{
    public static PagedResult<T> Create(List<T> items, int totalCount, int page, int pageSize)
    {
        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
        return new PagedResult<T>(items, totalCount, page, pageSize, totalPages,
            page < totalPages, page > 1);
    }
}

public record ApiResponse<T>(bool Success, T? Data, string? Error, string? Message)
{
    public static ApiResponse<T> Ok(T data, string? message = null) =>
        new(true, data, null, message);
    public static ApiResponse<T> Fail(string error) =>
        new(false, default, error, null);
}

// ─── Filters ───
public record FarmFilter(
    string? State, string? Lga, string? Status,
    string? Search, string? SortBy, bool Desc,
    int Page = 1, int PageSize = 20);

public record LoanFilter(
    string? Status, Guid? FarmerId, Guid? ClusterId,
    decimal? MinAmount, decimal? MaxAmount,
    string? SortBy, bool Desc,
    int Page = 1, int PageSize = 20);

public record TransactionFilter(
    string? Type, Guid? UserId,
    DateTime? From, DateTime? To,
    string? SortBy, bool Desc,
    int Page = 1, int PageSize = 20);

// ─── OTP DTOs ─────────────────────────────────────────────────────────────────
public record SendOtpRequest(string Email, string Purpose);
public record VerifyOtpRequest(string Email, string Code, string Purpose);
public record VerifyOtpResponse(bool Success, string? Token, UserDto? User, string Message);
public record ForgotPasswordRequest(string Email);
public record ResetPasswordWithOtpRequest(string Email, string Code, string NewPassword);
public record SendInviteRequest(
    string ToEmail,
    string Role,           // Farmer | FieldAgent | Admin | Investor
    string? PersonalMessage
);
public record AcceptInviteRequest(
    string InviteToken,    // from email link
    string FullName,
    string Phone,
    string Password,
    string? State,
    string? Lga
);

// ─── SMS DTOs ─────────────────────────────────────────────────────────────────
public record SendSmsOtpRequest(string Phone, string Purpose);
public record VerifySmsOtpRequest(string Phone, string Code, string Purpose);

// ─── Approval DTOs ────────────────────────────────────────────────────────────
public record ApprovalRequestDto(
    Guid Id, string EntityType, Guid EntityId, string Title, string? Description,
    string Status, string RequesterName, string RequesterEmail,
    string? ReviewerName, string? RejectionReason, string CreatedAt, string? ReviewedAt
);
public record ReviewApprovalRequest(string Decision, string? RejectionReason); // Approved | Rejected
public record CreateProductRequest(
    string Name, string Category, string Unit,
    decimal UnitPrice, int StockQuantity, string? Description, string? ImageUrl
);
public record ApproveProductRequest(string Decision, string? Reason);

// ─── Billing DTOs ────────────────────────────────────────────────────────────
public record InvoiceDto(
    Guid Id, string InvoiceNumber, string UserName, string UserEmail,
    string EventType, string Description,
    decimal Subtotal, decimal CommissionRate, decimal CommissionAmt, decimal TotalAmount,
    string Currency, string Status,
    string? DueDate, string? PaidAt, string? PaymentRef, string? Notes,
    string CreatedAt
);
public record SubscriptionDto(
    Guid Id, Guid UserId, string UserName, string Plan, decimal MonthlyFee,
    string Status, string? TrialEndsAt, string? CurrentPeriodEnd, bool AutoRenew, string CreatedAt
);
public record BillingSummaryDto(
    Guid UserId, string UserName, string Email, string Role,
    string? SubscriptionStatus, string? SubscriptionPlan, string? SubscriptionExpires,
    int TotalInvoices, decimal TotalPaid, decimal TotalOutstanding, string? LastInvoiceAt
);
public record PayInvoiceRequest(string PaymentRef);
public record CreateManualChargeRequest(Guid UserId, decimal Amount, string Description, string? Notes);

// ─── Approval DTOs ────────────────────────────────────────────────────────────
public record ApprovalDto(
    Guid Id, string EntityType, Guid EntityId, string? EntityRef,
    string SubmittedByName, string SubmittedByEmail,
    string Status, string? Notes, string? RejectionReason,
    string SubmittedAt, string? ReviewedAt
);

// ─── Product DTOs ─────────────────────────────────────────────────────────────

public record UpdateProductRequest(
    string? Name, string? Description, decimal? UnitPrice,
    int? StockQuantity, string? ImageUrl, bool? IsFeatured
);
public record ProductDto(
    Guid Id, Guid SellerId, string SellerName,
    string Name, string? Description, string Category,
    string Unit, decimal UnitPrice, int StockQuantity,
    string? ImageUrl, string Status, decimal CommissionPct,
    bool IsFeatured, string CreatedAt, string? ApprovalStatus
);

// ─── Billing DTOs ─────────────────────────────────────────────────────────────
public record BillingEventDto(
    Guid Id, string EventType, string? EntityRef,
    decimal AmountNgn, decimal? CommissionPct, string Status,
    string? InvoiceNumber, string? PaymentMethod,
    string? PaidAt, string? DueDate, string CreatedAt
);
public record BillingSummaryDtoResponse(
    decimal TotalPaidNgn, decimal OutstandingNgn,
    int PendingInvoices, int TotalInvoices,
    List<BillingEventDto> RecentEvents
);
public record MarkPaidRequest(string PaymentMethod, string? PaymentRef);

// ─── Subscription DTOs ────────────────────────────────────────────────────────
public record SubscriptionDto1(
    Guid Id, string Plan, string Status, decimal AmountNgn,
    string StartedAt, string ExpiresAt, bool AutoRenew,
    bool IsActive, int DaysRemaining
);
public record CreateSubscriptionRequest(string Plan = "Standard", bool AutoRenew = true);