using System.Text.Json;

namespace AgroVest.Core.Entities;

// ─── Sync Queue ───────────────────────────────────────────────────────────────
public class SyncQueueItem
{
    public long Id { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public Guid OperationId { get; set; }           // client idempotency key
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public SyncOperation Operation { get; set; }
    public JsonDocument Payload { get; set; } = JsonDocument.Parse("{}");
    public DateTimeOffset ClientTimestamp { get; set; }
    public DateTimeOffset ServerTimestamp { get; set; } = DateTimeOffset.UtcNow;
    public JsonDocument VectorClock { get; set; } = JsonDocument.Parse("{}");
    public SyncStatus Status { get; set; } = SyncStatus.Pending;
    public string? ConflictReason { get; set; }
    public ConflictResolution? ConflictResolutionType { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public Guid? ResolvedById { get; set; }
    public int RetryCount { get; set; }
    public string? LastError { get; set; }
    public string? AppliedEntityId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    // Navigation
    public User User { get; set; } = null!;
}

// ─── Conflict Log ─────────────────────────────────────────────────────────────
public class SyncConflict
{
    public long Id { get; set; }
    public long SyncQueueId { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public JsonDocument ClientPayload { get; set; } = JsonDocument.Parse("{}");
    public JsonDocument ServerSnapshot { get; set; } = JsonDocument.Parse("{}");
    public JsonDocument? MergedPayload { get; set; }
    public ConflictResolution Resolution { get; set; }
    public bool AutoResolved { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    // Navigation
    public SyncQueueItem SyncQueueItem { get; set; } = null!;
    public User User { get; set; } = null!;
}

// ─── Client Sync State ────────────────────────────────────────────────────────
public class ClientSyncState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ClientId { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public DateTimeOffset LastSyncAt { get; set; } = DateTimeOffset.UtcNow;
    public long LastServerSeq { get; set; }
    public JsonDocument VectorClock { get; set; } = JsonDocument.Parse("{}");
    public int PendingCount { get; set; }
    public int ConflictCount { get; set; }

    // Navigation
    public User User { get; set; } = null!;
}

// ─── Enums ────────────────────────────────────────────────────────────────────
public enum SyncOperation   { CREATE, UPDATE, DELETE }
public enum SyncStatus      { Pending, Applied, Conflicted, Rejected, Skipped }
public enum ConflictResolution { ServerWins, ClientWins, Merged, ManualRequired }
