using AgroVest.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using System.Reflection.Emit;
using System.Text.Json;
using static Dapper.SqlMapper;

namespace AgroVest.Infrastructure.Data;

/// <summary>
/// AgroVest EF Core DbContext — PostgreSQL with PostGIS spatial support.
/// Covers: AgriFintech core + Offline Sync layer + Land Survey module.
/// </summary>
public class AgroVestDbContext : DbContext
{
    public AgroVestDbContext(DbContextOptions<AgroVestDbContext> options) : base(options) { }

    // ── AgriFintech core ─────────────────────────────────────────────────────
    public DbSet<User> Users => Set<User>();
    public DbSet<CooperativeCluster> CooperativeClusters => Set<CooperativeCluster>();
    public DbSet<CooperativeMember> CooperativeMembers => Set<CooperativeMember>();
    public DbSet<Farm> Farms => Set<Farm>();
    public DbSet<CropSeason> CropSeasons => Set<CropSeason>();
    public DbSet<Loan> Loans => Set<Loan>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<InputsInventory> InputsInventory => Set<InputsInventory>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<WeatherReading> WeatherReadings => Set<WeatherReading>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<NormConversation> NormConversations => Set<NormConversation>();

    // ── Offline sync ──────────────────────────────────────────────────────────
    public DbSet<SyncQueueItem> SyncQueue => Set<SyncQueueItem>();
    public DbSet<SyncConflict> SyncConflicts => Set<SyncConflict>();
    public DbSet<ClientSyncState> ClientSyncStates => Set<ClientSyncState>();

    // ── Land survey ───────────────────────────────────────────────────────────
    public DbSet<SurveyJob> SurveyJobs => Set<SurveyJob>();
    public DbSet<SurveyPoint> SurveyPoints => Set<SurveyPoint>();
    public DbSet<SurveyLeg> SurveyLegs => Set<SurveyLeg>();
    public DbSet<SurveyComputation> SurveyComputations => Set<SurveyComputation>();
    public DbSet<SurveyTree> SurveyTrees => Set<SurveyTree>();
    public DbSet<SurveyBenchmark> SurveyBenchmarks => Set<SurveyBenchmark>();

    // ── Approval workflow ─────────────────────────────────────────────────────
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();

    // ── Billing ───────────────────────────────────────────────────────────────
    public DbSet<BillingInvoice> BillingInvoices => Set<BillingInvoice>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    // ── Approval / Marketplace / Billing ──────────────────────────────────────
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<Product> Products => Set<Product>();
 //   public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<BillingEvent> BillingEvents => Set<BillingEvent>();
    public DbSet<Deactivation> Deactivations => Set<Deactivation>();

    // ── OTP / Email invites ────────────────────────────────────────────────────
    public DbSet<OtpToken> OtpTokens => Set<OtpToken>();

    // ── Materialized views (read-only, no-key) ────────────────────────────────
    public DbSet<FarmPerformanceView> FarmPerformanceViews => Set<FarmPerformanceView>();
    public DbSet<PlatformStats> PlatformStats => Set<PlatformStats>();


    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Entity<SyncQueueItem>(e =>
        {
            e.ToTable("sync_queue");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(x => x.ClientId).HasColumnName("client_id").HasMaxLength(100);
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.OperationId).HasColumnName("operation_id");
            e.Property(x => x.EntityType).HasColumnName("entity_type").HasMaxLength(100);
            e.Property(x => x.EntityId).HasColumnName("entity_id").HasMaxLength(100);
            e.Property(x => x.Operation)
                .HasColumnName("operation")
                .HasConversion<string>()
                .HasColumnType("varchar(50)");
            e.Property(x => x.Payload)
                .HasColumnName("payload")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v.RootElement.GetRawText(),
                    v => JsonDocument.Parse(v));
            e.Property(x => x.ClientTimestamp).HasColumnName("client_timestamp");
            e.Property(x => x.ServerTimestamp).HasColumnName("server_timestamp");
            e.Property(x => x.VectorClock)
                .HasColumnName("vector_clock")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v.RootElement.GetRawText(),
                    v => JsonDocument.Parse(v));
            e.Property(x => x.Status)
                .HasColumnName("status")
                .HasConversion<string>()
                .HasColumnType("varchar(50)");
            e.Property(x => x.ConflictReason).HasColumnName("conflict_reason");
            e.Property(x => x.ConflictResolutionType)
                .HasColumnName("conflict_resolution_type")
                .HasConversion<string>()
                .HasColumnType("varchar(50)");
            e.Property(x => x.ResolvedAt).HasColumnName("resolved_at");
            e.Property(x => x.ResolvedById).HasColumnName("resolved_by_id");
            e.Property(x => x.RetryCount).HasColumnName("retry_count").HasDefaultValue(0);
            e.Property(x => x.LastError).HasColumnName("last_error");
            e.Property(x => x.AppliedEntityId).HasColumnName("applied_entity_id").HasMaxLength(100);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");

            e.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            e.HasIndex(x => x.OperationId).IsUnique();
            e.HasIndex(x => new { x.UserId, x.Status });
            e.HasIndex(x => new { x.ClientId, x.EntityType });
        });

        b.Entity<SyncConflict>(e =>
        {
            e.ToTable("sync_conflicts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(x => x.SyncQueueId).HasColumnName("sync_queue_id");
            e.Property(x => x.EntityType).HasColumnName("entity_type").HasMaxLength(100);
            e.Property(x => x.EntityId).HasColumnName("entity_id").HasMaxLength(100);
            e.Property(x => x.ClientId).HasColumnName("client_id").HasMaxLength(100);
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.ClientPayload)
                .HasColumnName("client_payload")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v.RootElement.GetRawText(),
                    v => JsonDocument.Parse(v));
            e.Property(x => x.ServerSnapshot)
                .HasColumnName("server_snapshot")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v.RootElement.GetRawText(),
                    v => JsonDocument.Parse(v));
            e.Property(x => x.MergedPayload)
                .HasColumnName("merged_payload")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v == null ? null : v.RootElement.GetRawText(),
                    v => v == null ? null : JsonDocument.Parse(v));
            e.Property(x => x.Resolution)
                .HasColumnName("resolution")
                .HasConversion<string>()
                .HasColumnType("varchar(50)");
            e.Property(x => x.AutoResolved).HasColumnName("auto_resolved");
            e.Property(x => x.Notes).HasColumnName("notes");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");

            e.HasOne(x => x.SyncQueueItem)
                .WithMany()
                .HasForeignKey(x => x.SyncQueueId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            e.HasIndex(x => x.SyncQueueId);
            e.HasIndex(x => new { x.UserId, x.EntityType });
        });

        b.Entity<ClientSyncState>(e =>
        {
            e.ToTable("client_sync_states");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ClientId).HasColumnName("client_id").HasMaxLength(100);
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.LastSyncAt).HasColumnName("last_sync_at");
            e.Property(x => x.LastServerSeq).HasColumnName("last_server_seq");
            e.Property(x => x.VectorClock)
                .HasColumnName("vector_clock")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v.RootElement.GetRawText(),
                    v => JsonDocument.Parse(v));
            e.Property(x => x.PendingCount).HasColumnName("pending_count").HasDefaultValue(0);
            e.Property(x => x.ConflictCount).HasColumnName("conflict_count").HasDefaultValue(0);

            e.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // One sync state row per client device per user
            e.HasIndex(x => new { x.UserId, x.ClientId }).IsUnique();
        });
        b.Entity<NormConversation>(e =>
        {
            e.ToTable("norm_conversations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FarmerId).HasColumnName("farmer_id");
            e.Property(x => x.FarmId).HasColumnName("farm_id");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");

            // Map Dictionary<string, object> as JSONB — NOT a navigation
            e.Property(x => x.Context)
                .HasColumnName("context")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v == null ? "{}" : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => JsonSerializer.Deserialize<Dictionary<string, object>>(v, (JsonSerializerOptions?)null) ?? new()
                );

            // Map List<NormMessage> as JSONB — owned value object, not a join table
            e.Property(x => x.Messages)
                .HasColumnName("messages")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => JsonSerializer.Deserialize<List<NormMessage>>(v, (JsonSerializerOptions?)null) ?? new()
                );
        });
        b.Entity<BillingInvoice>(entity =>
        {
            entity.ToTable("billing_invoices");

            //// Convert enum to string with explicit column type
            //entity.Property(e => e.EventType)
            //    .HasConversion(
            //        v => v.ToString(),  // Convert enum to string when saving
            //        v => (BillingEvent)Enum.Parse(typeof(BillingEvent), v)  // Convert string to enum when reading
            //    )
            //    .HasColumnName("event_type")
            //    .HasColumnType("varchar(50)");  // Explicit column type

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status")
                .HasColumnType("varchar(50)");

            // Map all other properties
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(30);
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.ReferenceId).HasColumnName("reference_id");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.Subtotal).HasColumnName("subtotal").HasPrecision(15, 2);
            entity.Property(e => e.CommissionRate).HasColumnName("commission_rate").HasPrecision(5, 4);
            entity.Property(e => e.CommissionAmt).HasColumnName("commission_amt").HasPrecision(15, 2);
            entity.Property(e => e.TotalAmount).HasColumnName("total_amount").HasPrecision(15, 2);
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(3);
            entity.Property(e => e.DueDate).HasColumnName("due_date");
            entity.Property(e => e.PaidAt).HasColumnName("paid_at");
            entity.Property(e => e.PaymentRef).HasColumnName("payment_ref").HasMaxLength(200);
            entity.Property(e => e.Notes).HasColumnName("notes");
            entity.Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");

            // Relationships
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            // Indexes
            entity.HasIndex(e => e.InvoiceNumber).IsUnique();
            entity.HasIndex(e => e.UserId);
        });
        // ─────────────────────────────────────────────────────────────────────────
        // ENUM CONVERSIONS (Global configuration for all enums)
        // ─────────────────────────────────────────────────────────────────────────
        //foreach (var entityType in b.Model.GetEntityTypes())
        //{
        //    foreach (var property in entityType.GetProperties())
        //    {
        //        if (property.ClrType.IsEnum)
        //        {
        //            var converterType = typeof(EnumToStringConverter<>).MakeGenericType(property.ClrType);
        //            var converter = Activator.CreateInstance(converterType);
        //            property.SetValueConverter((ValueConverter)converter);
        //        }
        //    }
        //}
        foreach (var entityType in b.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if (property.ClrType.IsEnum)
                {
                    var converterType = typeof(EnumToStringConverter<>).MakeGenericType(property.ClrType);
                    var converter = (ValueConverter)Activator.CreateInstance(converterType);
                    property.SetValueConverter(converter);
                }
            }
        }
        // Billing & Subscription Enums
        b.Entity<BillingInvoice>(entity =>
        {
            entity.ToTable("billing_invoices");

            // Convert enum to string for database storage
            entity.Property(e => e.EventType)
                .HasConversion<string>()
                .HasColumnName("event_type");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");

            // Configure other properties
            entity.Property(e => e.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb");
        });

        b.Entity<BillingEvent>(entity =>
        {
            entity.ToTable("billing_events");

            entity.Property(e => e.EventType)
                .HasConversion<string>()
                .HasColumnName("event_type");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");
        });

        //b.Entity<Subscription>(entity =>
        //{
        //    entity.ToTable("subscriptions");

        //    entity.Property(e => e.Status)
        //        .HasConversion<string>()
        //        .HasColumnName("status");
        //});
        b.HasPostgresEnum<SubscriptionStatus>();
        b.Entity<Subscription>(entity =>
        {
            entity.ToTable("subscriptions");

            entity.Property(e => e.Status)
                .HasColumnType("subscription_status_enum")
                .HasColumnName("status");
        });
        // User & Role Enums
        b.Entity<User>(entity =>
        {
            entity.ToTable("users");

            entity.Property(e => e.Role)
                .HasConversion<string>()
                .HasColumnName("role");
        });

        // Farm & Crop Enums
        b.Entity<Farm>(entity =>
        {
            entity.ToTable("farms");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");
        });

        b.Entity<CropSeason>(entity =>
        {
            entity.ToTable("crop_seasons");

            entity.Property(e => e.Stage)
                .HasConversion<string>()
                .HasColumnName("stage");
        });

        // Loan Enums
        b.Entity<Loan>(entity =>
        {
            entity.ToTable("loans");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");
        });

        // Transaction Enums
        b.Entity<Transaction>(entity =>
        {
            entity.ToTable("transactions");

            entity.Property(e => e.Type)
                .HasConversion<string>()
                .HasColumnName("type");
        });

        // Alert Enums
        b.Entity<Alert>(entity =>
        {
            entity.ToTable("alerts");

            entity.Property(e => e.Severity)
                .HasConversion<string>()
                .HasColumnName("severity");

            entity.Property(e => e.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb");
        });

        // Order Enums
        b.Entity<Order>(entity =>
        {
            entity.ToTable("orders");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");
        });

        // Survey Enums
        b.Entity<SurveyJob>(entity =>
        {
            entity.ToTable("survey_jobs");

            entity.Property(e => e.SurveyType)
                .HasConversion<string>()
                .HasColumnName("survey_type");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");
        });

        b.Entity<SurveyComputation>(entity =>
        {
            entity.ToTable("survey_computations");

            entity.Property(e => e.AdjustmentMethod)
                .HasConversion<string>()
                .HasColumnName("adjustment_method");
        });

        b.Entity<SurveyTree>(entity =>
        {
            entity.ToTable("survey_trees");

            entity.Property(e => e.Condition)
                .HasConversion<string>()
                .HasColumnName("condition");
        });

        b.Entity<SurveyBenchmark>(entity =>
        {
            entity.ToTable("survey_benchmarks");

            entity.Property(e => e.MarkType)
                .HasConversion<string>()
                .HasColumnName("mark_type");
        });

        // OTP Enums
        b.Entity<OtpToken>(entity =>
        {
            entity.ToTable("otp_tokens");

            entity.Property(e => e.Purpose)
                .HasConversion<string>()
                .HasColumnName("purpose");
        });

        // Approval Enums
        b.Entity<Approval>(entity =>
        {
            entity.ToTable("approvals");

            entity.Property(e => e.EntityType)
                .HasConversion<string>()
                .HasColumnName("entity_type");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");

            entity.Property(e => e.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb");
        });

        b.Entity<ApprovalRequest>(entity =>
        {
            entity.ToTable("approval_requests");

            entity.Property(e => e.EntityType)
                .HasConversion<string>()
                .HasColumnName("entity_type");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");

            entity.Property(e => e.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb");
        });

        b.Entity<Product>(entity =>
        {
            entity.ToTable("products");

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasColumnName("status");
        });
        b.Entity<ApprovalRequest>(e =>
        {
            e.ToTable("approval_requests");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.EntityType).HasColumnName("entity_type").HasConversion<string>();
            e.Property(x => x.EntityId).HasColumnName("entity_id");
            e.Property(x => x.Title).HasColumnName("title").HasMaxLength(300);
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.RequestedBy).HasColumnName("requested_by");
            e.Property(x => x.ReviewedBy).HasColumnName("reviewed_by");
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.RejectionReason).HasColumnName("rejection_reason");

            // Fix: Configure Metadata as JSON instead of navigation
            e.Property(x => x.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                    v => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new());

            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");

            e.HasOne(x => x.Requester)
                .WithMany()
                .HasForeignKey(x => x.RequestedBy)
                .OnDelete(DeleteBehavior.Restrict);

            e.HasOne(x => x.Reviewer)
                .WithMany()
                .HasForeignKey(x => x.ReviewedBy)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // ── BillingInvoice Metadata fix ────────────────────────────────────────
        b.Entity<BillingInvoice>(e =>
        {
            // ... other configurations ...

            e.Property(x => x.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v == null ? "{}" : System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                    v => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new());
        });

        // ── Alert Metadata fix ─────────────────────────────────────────────────
        b.Entity<Alert>(e =>
        {
            // ... other configurations ...

            e.Property(x => x.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v == null ? "{}" : System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                    v => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new());
        });

        // ── Transaction Metadata fix ───────────────────────────────────────────
        b.Entity<Transaction>(e =>
        {
            // ... other configurations ...

            e.Property(x => x.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v == null ? "{}" : System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                    v => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new());
        });

        // ── Approval Metadata fix (if you have Approval entity) ─────────────────
        b.Entity<Approval>(e =>
        {
            // ... other configurations ...

            e.Property(x => x.Metadata)
                .HasColumnName("metadata")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v == null ? "{}" : System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                    v => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new());
        });


        // ── User ─────────────────────────────────────────────────────────────
        b.Entity<User>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(e => e.Role).HasConversion<string>().HasColumnType("varchar(50)");
            e.Property(x => x.SnowflakeId).HasColumnName("snowflake_id");
            e.Property(x => x.Email).HasColumnName("email").HasMaxLength(255);
            e.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(20);
            e.Property(x => x.FullName).HasColumnName("full_name").HasMaxLength(200);
            e.Property(x => x.Role).HasColumnName("role");
            e.Property(x => x.PasswordHash).HasColumnName("password_hash");
            e.Property(x => x.AvatarUrl).HasColumnName("avatar_url");
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.Lga).HasColumnName("lga");
            e.Property(x => x.IsActive).HasColumnName("is_active");
            e.Property(x => x.LastLogin).HasColumnName("last_login");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.Phone).IsUnique();
        });

        // ── CooperativeCluster ───────────────────────────────────────────────
        b.Entity<CooperativeCluster>(e =>
        {
            e.ToTable("cooperative_clusters");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.Lga).HasColumnName("lga");
            e.Property(x => x.AgentId).HasColumnName("agent_id");
            e.Property(x => x.MaxMembers).HasColumnName("max_members");
            e.Property(x => x.CreditPool).HasColumnName("credit_pool").HasPrecision(15, 2);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        b.Entity<CooperativeMember>(e =>
        {
            e.ToTable("cooperative_members");
            e.HasKey(x => new { x.ClusterId, x.UserId });
            e.Property(x => x.ClusterId).HasColumnName("cluster_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.JoinedAt).HasColumnName("joined_at");
            e.Property(x => x.GuaranteeLimit).HasColumnName("guarantee_limit").HasPrecision(12, 2);
            e.Property(x => x.IsGuarantor).HasColumnName("is_guarantor");
        });

        // ── Farm ─────────────────────────────────────────────────────────────
        b.Entity<Farm>(e =>
        {
            e.ToTable("farms");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FarmerId).HasColumnName("farmer_id");
            e.Property(x => x.ClusterId).HasColumnName("cluster_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.SizeHectares).HasColumnName("size_hectares").HasPrecision(10, 2);
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.Latitude).HasColumnName("latitude").HasColumnType("double precision");
            e.Property(x => x.Longitude).HasColumnName("longitude").HasColumnType("double precision");
            e.Ignore(x => x.CentroidWkt);
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.Lga).HasColumnName("lga");
            e.Property(x => x.SoilType).HasColumnName("soil_type");
            e.Property(x => x.NdviScore).HasColumnName("ndvi_score").HasPrecision(4, 3);
            e.Property(x => x.LastSatellite).HasColumnName("last_satellite");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasOne(x => x.Farmer).WithMany(x => x.Farms).HasForeignKey(x => x.FarmerId);
            e.HasOne(x => x.Cluster).WithMany().HasForeignKey(x => x.ClusterId);
        });

        // ── CropSeason ───────────────────────────────────────────────────────
        b.Entity<CropSeason>(e =>
        {
            e.ToTable("crop_seasons");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FarmId).HasColumnName("farm_id");
            e.Property(x => x.CropType).HasColumnName("crop_type");
            e.Property(x => x.Variety).HasColumnName("variety");
            e.Property(x => x.Stage).HasColumnName("stage");
            e.Property(x => x.PlantedDate).HasColumnName("planted_date");
            e.Property(x => x.ExpectedHarvest).HasColumnName("expected_harvest");
            e.Property(x => x.ActualHarvest).HasColumnName("actual_harvest");
            e.Property(x => x.PlantedArea).HasColumnName("planted_area").HasPrecision(10, 2);
            e.Property(x => x.ExpectedYieldKg).HasColumnName("expected_yield_kg").HasPrecision(12, 2);
            e.Property(x => x.ActualYieldKg).HasColumnName("actual_yield_kg").HasPrecision(12, 2);
            e.Property(x => x.InputCost).HasColumnName("input_cost").HasPrecision(12, 2);
            e.Property(x => x.Revenue).HasColumnName("revenue").HasPrecision(12, 2);
            e.Property(x => x.ProfitMargin).HasColumnName("profit_margin").HasPrecision(5, 2);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        // ── Loan ─────────────────────────────────────────────────────────────
        b.Entity<Loan>(e =>
        {
            e.ToTable("loans");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FarmerId).HasColumnName("farmer_id");
            e.Property(x => x.ClusterId).HasColumnName("cluster_id");
            e.Property(x => x.CropSeasonId).HasColumnName("crop_season_id");
            e.Property(x => x.Amount).HasColumnName("amount").HasPrecision(15, 2);
            e.Property(x => x.InterestRate).HasColumnName("interest_rate").HasPrecision(5, 2);
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.MlCreditScore).HasColumnName("ml_credit_score").HasPrecision(5, 2);
            e.Property(x => x.SocialScore).HasColumnName("social_score").HasPrecision(5, 2);
            e.Property(x => x.CombinedScore).HasColumnName("combined_score").HasPrecision(5, 2);
            e.Property(x => x.DisbursedAt).HasColumnName("disbursed_at");
            e.Property(x => x.DueDate).HasColumnName("due_date");
            e.Property(x => x.RepaidAt).HasColumnName("repaid_at");
            e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
        });

        // ── Transaction ──────────────────────────────────────────────────────
        b.Entity<Transaction>(e =>
        {
            e.ToTable("transactions");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.SnowflakeId).HasColumnName("snowflake_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.LoanId).HasColumnName("loan_id");
            e.Property(x => x.Type).HasColumnName("type");
            e.Property(x => x.Amount).HasColumnName("amount").HasPrecision(15, 2);
            e.Property(x => x.Currency).HasColumnName("currency");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
            e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
        });

        // ── Inputs Inventory ─────────────────────────────────────────────────
        b.Entity<InputsInventory>(e =>
        {
            e.ToTable("inputs_inventory");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Category).HasColumnName("category");
            e.Property(x => x.Unit).HasColumnName("unit");
            e.Property(x => x.UnitPrice).HasColumnName("unit_price").HasPrecision(12, 2);
            e.Property(x => x.StockQuantity).HasColumnName("stock_quantity");
            e.Property(x => x.ReorderLevel).HasColumnName("reorder_level");
            e.Property(x => x.Supplier).HasColumnName("supplier");
            e.Property(x => x.ImageUrl).HasColumnName("image_url");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        // ── Orders ───────────────────────────────────────────────────────────
        b.Entity<Order>(e =>
        {
            e.ToTable("orders");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FarmerId).HasColumnName("farmer_id");
            e.Property(x => x.FarmId).HasColumnName("farm_id");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.TotalAmount).HasColumnName("total_amount").HasPrecision(15, 2);
            e.Property(x => x.DeliveryAddress).HasColumnName("delivery_address");
            e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
        });

        b.Entity<OrderItem>(e =>
        {
            e.ToTable("order_items");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.OrderId).HasColumnName("order_id");
            e.Property(x => x.InventoryId).HasColumnName("inventory_id");
            e.Property(x => x.Quantity).HasColumnName("quantity");
            e.Property(x => x.UnitPrice).HasColumnName("unit_price").HasPrecision(12, 2);
            e.Property(x => x.TotalPrice).HasColumnName("total_price").HasPrecision(12, 2);
        });

        // ── Weather ──────────────────────────────────────────────────────────
        b.Entity<WeatherReading>(e =>
        {
            e.ToTable("weather_readings");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FarmId).HasColumnName("farm_id");
            e.Property(x => x.RecordedAt).HasColumnName("recorded_at");
            e.Property(x => x.TemperatureC).HasColumnName("temperature_c").HasPrecision(5, 2);
            e.Property(x => x.HumidityPct).HasColumnName("humidity_pct").HasPrecision(5, 2);
            e.Property(x => x.RainfallMm).HasColumnName("rainfall_mm").HasPrecision(8, 2);
            e.Property(x => x.WindSpeedKph).HasColumnName("wind_speed_kph").HasPrecision(6, 2);
            e.Property(x => x.UvIndex).HasColumnName("uv_index").HasPrecision(4, 2);
            e.Property(x => x.Source).HasColumnName("source");
        });

        // ── Alerts ───────────────────────────────────────────────────────────
        b.Entity<Alert>(e =>
        {
            e.ToTable("alerts");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FarmId).HasColumnName("farm_id");
            e.Property(x => x.FarmerId).HasColumnName("farmer_id");
            e.Property(x => x.Severity).HasColumnName("severity");
            e.Property(x => x.Title).HasColumnName("title");
            e.Property(x => x.Message).HasColumnName("message");
            e.Property(x => x.IsRead).HasColumnName("is_read");
            e.Property(x => x.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        // ── BillingInvoice (using the single configuration, not duplicate) ───
        b.Entity<BillingInvoice>(e =>
        {
            e.ToTable("billing_invoices");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(30);
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.EventType).HasColumnName("event_type");
            e.Property(x => x.ReferenceId).HasColumnName("reference_id");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.Subtotal).HasColumnName("subtotal").HasPrecision(15, 2);
            e.Property(x => x.CommissionRate).HasColumnName("commission_rate").HasPrecision(5, 4);
            e.Property(x => x.CommissionAmt).HasColumnName("commission_amt").HasPrecision(15, 2);
            e.Property(x => x.TotalAmount).HasColumnName("total_amount").HasPrecision(15, 2);
            e.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3);
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.DueDate).HasColumnName("due_date");
            e.Property(x => x.PaidAt).HasColumnName("paid_at");
            e.Property(x => x.PaymentRef).HasColumnName("payment_ref").HasMaxLength(200);
            e.Property(x => x.Notes).HasColumnName("notes");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasIndex(x => x.InvoiceNumber).IsUnique();
        });

        // ── BillingEvent (separate table) ────────────────────────────────────
        b.Entity<BillingEvent>(e =>
        {
            e.ToTable("billing_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.EventType).HasColumnName("event_type");
            e.Property(x => x.EntityId).HasColumnName("entity_id");
            e.Property(x => x.EntityRef).HasColumnName("entity_ref");
            e.Property(x => x.AmountNgn).HasColumnName("amount_ngn").HasPrecision(15, 2);
            e.Property(x => x.CommissionPct).HasColumnName("commission_pct").HasPrecision(5, 2);
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(50);
            e.Property(x => x.PaymentMethod).HasColumnName("payment_method").HasMaxLength(50);
            e.Property(x => x.PaymentRef).HasColumnName("payment_ref").HasMaxLength(200);
            e.Property(x => x.PaidAt).HasColumnName("paid_at");
            e.Property(x => x.DueDate).HasColumnName("due_date");
            e.Property(x => x.Notes).HasColumnName("notes");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasIndex(x => x.InvoiceNumber).IsUnique();
        });

        // ── Subscription (single configuration, not duplicate) ───────────────
        b.Entity<Subscription>(e =>
        {
            e.ToTable("subscriptions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.Plan).HasColumnName("plan").HasMaxLength(50);
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.MonthlyFee).HasColumnName("amount_ngn").HasPrecision(12, 2);
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            e.Property(x => x.CancelledAt).HasColumnName("cancelled_at");
            e.Property(x => x.TrialEndsAt).HasColumnName("trial_ends_at");
            e.Property(x => x.AutoRenew).HasColumnName("auto_renew");
            e.Property(x => x.PaymentRef).HasColumnName("payment_ref");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.CurrentPeriodStart).HasColumnName("current_period_start");
            e.Property(x => x.CurrentPeriodEnd).HasColumnName("current_period_end");
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasIndex(x => x.UserId).IsUnique();
        });

        // ── Approval ──────────────────────────────────────────────────────────
        b.Entity<Approval>(e =>
        {
            e.ToTable("approvals");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.EntityType).HasColumnName("entity_type").HasConversion<string>();
            e.Property(x => x.EntityId).HasColumnName("entity_id");
            e.Property(x => x.EntityRef).HasColumnName("entity_ref");
            e.Property(x => x.SubmittedBy).HasColumnName("submitted_by");
            e.Property(x => x.ReviewedBy).HasColumnName("reviewed_by");
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.Notes).HasColumnName("notes");
            e.Property(x => x.RejectionReason).HasColumnName("rejection_reason");
            e.Property(x => x.SubmittedAt).HasColumnName("submitted_at");
            e.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
            e.HasOne(x => x.Submitter).WithMany().HasForeignKey(x => x.SubmittedBy);
            e.HasOne(x => x.Reviewer).WithMany().HasForeignKey(x => x.ReviewedBy);
        });

        // ── Product ───────────────────────────────────────────────────────────
        b.Entity<Product>(e =>
        {
            e.ToTable("products");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.SellerId).HasColumnName("seller_id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.Category).HasColumnName("category").HasMaxLength(100);
            e.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(50);
            e.Property(x => x.UnitPrice).HasColumnName("unit_price").HasPrecision(15, 2);
            e.Property(x => x.StockQuantity).HasColumnName("stock_quantity");
            e.Property(x => x.ReorderLevel).HasColumnName("reorder_level");
            e.Property(x => x.ImageUrl).HasColumnName("image_url");
            e.Property(x => x.Images).HasColumnName("images").HasColumnType("jsonb");
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.CommissionPct).HasColumnName("commission_pct").HasPrecision(5, 2);
            e.Property(x => x.ApprovalId).HasColumnName("approval_id");
            e.Property(x => x.IsFeatured).HasColumnName("is_featured");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasOne(x => x.Seller).WithMany().HasForeignKey(x => x.SellerId);
            e.HasOne(x => x.ApprovalRecord).WithMany().HasForeignKey(x => x.ApprovalId);
        });

        // ── Subscription ──────────────────────────────────────────────────────
        b.Entity<Subscription>(e =>
        {
            e.ToTable("subscriptions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.Plan).HasColumnName("plan").HasMaxLength(50);
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.MonthlyFee).HasColumnName("amount_ngn").HasPrecision(12, 2);
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            e.Property(x => x.CancelledAt).HasColumnName("cancelled_at");
            e.Property(x => x.TrialEndsAt).HasColumnName("trial_ends_at");
            e.Property(x => x.AutoRenew).HasColumnName("auto_renew");
            e.Property(x => x.PaymentRef).HasColumnName("payment_ref");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasIndex(x => x.UserId).IsUnique();
        });

        // ── BillingEvent ──────────────────────────────────────────────────────
        b.Entity<BillingEvent>(e =>
        {
            e.ToTable("billing_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.EventType).HasColumnName("event_type").HasConversion<string>();
            e.Property(x => x.EntityId).HasColumnName("entity_id");
            e.Property(x => x.EntityRef).HasColumnName("entity_ref");
            e.Property(x => x.AmountNgn).HasColumnName("amount_ngn").HasPrecision(15, 2);
            e.Property(x => x.CommissionPct).HasColumnName("commission_pct").HasPrecision(5, 2);
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(50);
            e.Property(x => x.PaymentMethod).HasColumnName("payment_method").HasMaxLength(50);
            e.Property(x => x.PaymentRef).HasColumnName("payment_ref").HasMaxLength(200);
            e.Property(x => x.PaidAt).HasColumnName("paid_at");
            e.Property(x => x.DueDate).HasColumnName("due_date");
            e.Property(x => x.Notes).HasColumnName("notes");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasIndex(x => x.InvoiceNumber).IsUnique();
        });

        // ── Deactivation ──────────────────────────────────────────────────────
        b.Entity<Deactivation>(e =>
        {
            e.ToTable("deactivations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TargetId).HasColumnName("target_id");
            e.Property(x => x.TargetType).HasColumnName("target_type").HasMaxLength(50);
            e.Property(x => x.DeactivatedBy).HasColumnName("deactivated_by");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.DeactivatedAt).HasColumnName("deactivated_at");
            e.Property(x => x.ReactivatedAt).HasColumnName("reactivated_at");
            e.Property(x => x.ReactivatedBy).HasColumnName("reactivated_by");
        });

        // ── OTP tokens & email invites ────────────────────────────────────────
        b.Entity<OtpToken>(e =>
        {
            e.ToTable("otp_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Email).HasColumnName("email").HasMaxLength(255);
            e.Property(x => x.Code).HasColumnName("code").HasMaxLength(8);
            e.Property(x => x.Purpose).HasColumnName("purpose")
                .HasConversion<string>();
            e.Property(x => x.Role).HasColumnName("role").HasMaxLength(50);
            e.Property(x => x.InvitedBy).HasColumnName("invited_by");
            e.Property(x => x.InviteCode).HasColumnName("invite_code").HasMaxLength(100);
            e.Property(x => x.IsUsed).HasColumnName("is_used");
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.InvitedByUser).WithMany().HasForeignKey(x => x.InvitedBy);
            e.HasIndex(x => x.InviteCode).IsUnique();
        });

        // ── Materialized views (read-only, no-key) ────────────────────────────
        b.Entity<FarmPerformanceView>(e =>
        {
            e.ToView("mv_farm_performance");
            e.HasNoKey();
            e.Property(x => x.FarmId).HasColumnName("farm_id");
            e.Property(x => x.FarmName).HasColumnName("farm_name");
            e.Property(x => x.FarmerId).HasColumnName("farmer_id");
            e.Property(x => x.FarmerName).HasColumnName("farmer_name");
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.Lga).HasColumnName("lga");
            e.Property(x => x.SizeHectares).HasColumnName("size_hectares");
            e.Property(x => x.NdviScore).HasColumnName("ndvi_score");
            e.Property(x => x.FarmStatus).HasColumnName("farm_status");
            e.Property(x => x.TotalSeasons).HasColumnName("total_seasons");
            e.Property(x => x.AvgYieldKg).HasColumnName("avg_yield_kg");
            e.Property(x => x.TotalRevenue).HasColumnName("total_revenue");
            e.Property(x => x.TotalCosts).HasColumnName("total_costs");
            e.Property(x => x.NetProfit).HasColumnName("net_profit");
            e.Property(x => x.AvgMarginPct).HasColumnName("avg_margin_pct");
            e.Property(x => x.LastPlanted).HasColumnName("last_planted");
            e.Property(x => x.CompletedSeasons).HasColumnName("completed_seasons");
        });

        b.Entity<PlatformStats>(e =>
        {
            e.ToView("mv_platform_stats");
            e.HasNoKey();
            e.Property(x => x.TotalFarmers).HasColumnName("total_farmers");
            e.Property(x => x.ActiveFarms).HasColumnName("active_farms");
            e.Property(x => x.TotalLoansNgn).HasColumnName("total_loans_ngn");
            e.Property(x => x.TotalYieldKg).HasColumnName("total_yield_kg");
            e.Property(x => x.DefaultedLoans).HasColumnName("defaulted_loans");
            e.Property(x => x.AvgCreditScore).HasColumnName("avg_credit_score");
            e.Property(x => x.RefreshedAt).HasColumnName("refreshed_at");
        });
    }

    private static TransactionType ParseTransactionType(string v) =>
        v.Replace("_", "") switch
        {
            "loandisbursement" => TransactionType.LoanDisbursement,
            "repayment" => TransactionType.Repayment,
            "inputpurchase" => TransactionType.InputPurchase,
            "producesale" => TransactionType.ProduceSale,
            "insurancepayout" => TransactionType.InsurancePayout,
            _ => TransactionType.Repayment
        };
}

public static class StringExtensions
{
    public static string ToSnakeCase(this string s) =>
        string.Concat(s.Select((c, i) =>
            i > 0 && char.IsUpper(c)
                ? "_" + char.ToLower(c)
                : char.ToLower(c).ToString()));
}