using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgroVest.Core.DTOs;

// ─── Flush Request (client → server) ─────────────────────────────────────────
/// <summary>
/// Sent by a field-agent device when it comes back online.
/// Contains all mutations queued in IndexedDB while offline.
/// </summary>
public record SyncFlushRequest(
    string ClientId,
    string ClientVersion,               // app semver for forward-compat checks
    DateTimeOffset ClientTimestamp,
    Dictionary<string, long> VectorClock,  // clientId → sequence number
    List<SyncOperationDto> Operations
);

public record SyncOperationDto(
    Guid OperationId,                   // idempotency key, UUID generated client-side
    string EntityType,                  // Farm | Loan | Order | Transaction | Alert
    string? EntityId,                   // null for CREATEs
    string Operation,                   // CREATE | UPDATE | DELETE
    DateTimeOffset ClientTimestamp,     // when the action happened offline
    Dictionary<string, long> VectorClock,
    JsonElement Payload                 // the mutation data
);

// ─── Flush Response (server → client) ────────────────────────────────────────
public record SyncFlushResponse(
    string ClientId,
    int Accepted,
    int Conflicted,
    int Rejected,
    int Skipped,
    List<SyncOperationResult> Results,
    long ServerSeq,                     // current server high-water mark
    Dictionary<string, long> ServerVectorClock
);

public record SyncOperationResult(
    Guid OperationId,
    string Status,                      // Applied | Conflicted | Rejected | Skipped
    string? AppliedEntityId,            // resolved server ID after CREATE
    string? ConflictReason,
    string? ConflictResolution,
    JsonElement? ServerSnapshot         // server state at conflict time (for client merge UI)
);

// ─── Delta Pull (server → client on reconnect) ────────────────────────────────
/// <summary>
/// Client requests all server changes since its last sync seq.
/// Server returns entity snapshots the client needs to apply locally.
/// </summary>
public record SyncDeltaRequest(
    string ClientId,
    long LastServerSeq,
    DateTimeOffset LastSyncAt,
    List<string> EntityTypes            // which entity types to pull deltas for
);

public record SyncDeltaResponse(
    long ServerSeq,
    DateTimeOffset ServerTimestamp,
    int TotalChanges,
    List<SyncDeltaItem> Changes
);

public record SyncDeltaItem(
    string EntityType,
    string EntityId,
    string Operation,
    DateTimeOffset ChangedAt,
    JsonElement Snapshot
);

// ─── Conflict List (admin review) ─────────────────────────────────────────────
public record SyncConflictDto(
    long Id,
    long SyncQueueId,
    string EntityType,
    string EntityId,
    string ClientId,
    string UserName,
    JsonElement ClientPayload,
    JsonElement ServerSnapshot,
    string Resolution,
    bool AutoResolved,
    string? Notes,
    DateTimeOffset CreatedAt
);

public record ResolveConflictRequest(
    string Resolution,                  // ServerWins | ClientWins | Merged
    JsonElement? MergedPayload,
    string? Notes
);

// ─── Sync Status (client polling) ────────────────────────────────────────────
public record ClientSyncStatusResponse(
    string ClientId,
    DateTimeOffset LastSyncAt,
    long LastServerSeq,
    int PendingCount,
    int ConflictCount,
    bool HasUnresolvedConflicts
);
