using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Data;
using System.Text.Json;

namespace AgroVest.Infrastructure.Services;

public interface ISyncService
{
    Task<SyncFlushResponse> FlushAsync(Guid userId, SyncFlushRequest request, CancellationToken ct = default);
    Task<SyncDeltaResponse> PullDeltaAsync(Guid userId, SyncDeltaRequest request, CancellationToken ct = default);
    Task<List<SyncConflictDto>> GetConflictsAsync(Guid userId, CancellationToken ct = default);
    Task<bool> ResolveConflictAsync(long conflictId, Guid resolvedById, ResolveConflictRequest request, CancellationToken ct = default);
    Task<ClientSyncStatusResponse> GetStatusAsync(string clientId, Guid userId, CancellationToken ct = default);
}

public class SyncService : ISyncService
{
    private readonly AgroVestDbContext _db;
    private readonly IConflictResolver _resolver;
    private readonly ILogger<SyncService> _log;
    private readonly string _connString;

    public SyncService(AgroVestDbContext db, IConflictResolver resolver,
        ILogger<SyncService> log, IConfiguration config)
    {
        _db = db;
        _resolver = resolver;
        _log = log;
        _connString = config.GetConnectionString("DefaultConnection")!;
    }

    // ─── FLUSH: Client pushes offline mutations ───────────────────────────────
    public async Task<SyncFlushResponse> FlushAsync(Guid userId, SyncFlushRequest request, CancellationToken ct)
    {
        _log.LogInformation("Sync flush: client={Client} ops={Count}", request.ClientId, request.Operations.Count);

        var results = new List<SyncOperationResult>();
        int accepted = 0, conflicted = 0, rejected = 0, skipped = 0;

        foreach (var op in request.Operations)
        {
            // ── Idempotency check — skip already-processed operations ─────────
            var existing = await _db.Set<SyncQueueItem>()
                .FirstOrDefaultAsync(x => x.OperationId == op.OperationId, ct);

            if (existing != null)
            {
                skipped++;
                results.Add(new SyncOperationResult(
                    op.OperationId, "Skipped", existing.AppliedEntityId,
                    "Already processed", existing.ConflictResolutionType?.ToString(), null));
                continue;
            }

            // ── Persist to sync_queue first (guarantees durability) ───────────
            var queueItem = new SyncQueueItem
            {
                ClientId = request.ClientId,
                UserId = userId,
                OperationId = op.OperationId,
                EntityType = op.EntityType,
                EntityId = op.EntityId,
                Operation = Enum.Parse<SyncOperation>(op.Operation),
                Payload = JsonDocument.Parse(op.Payload.GetRawText()),
                ClientTimestamp = op.ClientTimestamp,
                VectorClock = JsonDocument.Parse(
                    JsonSerializer.Serialize(op.VectorClock)),
                Status = SyncStatus.Pending,
            };
            _db.Set<SyncQueueItem>().Add(queueItem);
            await _db.SaveChangesAsync(ct);

            // ── Try to apply the operation ────────────────────────────────────
            var result = await ApplyOperationAsync(queueItem, op, ct);
            results.Add(result);

            switch (result.Status)
            {
                case "Applied": accepted++; break;
                case "Conflicted": conflicted++; break;
                case "Rejected": rejected++; break;
                case "Skipped": skipped++; break;
            }
        }

        // Update client sync state watermark
        await UpsertClientSyncStateAsync(request.ClientId, userId, request.VectorClock, conflicted, ct);

        var serverSeq = await GetCurrentServerSeqAsync(ct);
        return new SyncFlushResponse(
            request.ClientId, accepted, conflicted, rejected, skipped,
            results, serverSeq,
            new Dictionary<string, long> { [request.ClientId] = serverSeq });
    }

    // ─── Apply a single operation ─────────────────────────────────────────────
    private async Task<SyncOperationResult> ApplyOperationAsync(
        SyncQueueItem queueItem, SyncOperationDto op, CancellationToken ct)
    {
        try
        {
            await using var conn = new NpgsqlConnection(_connString);
            await conn.OpenAsync(ct);

            // Get current server snapshot for conflict detection
            var (serverSnapshot, serverUpdatedAt) = await GetServerSnapshotAsync(
                conn, op.EntityType, op.EntityId, ct);

            // If entity exists and we're not creating — check for conflicts
            if (serverSnapshot.HasValue && op.Operation != "CREATE")
            {
                var decision = await _resolver.ResolveAsync(op, serverSnapshot.Value, serverUpdatedAt, ct);

                if (decision.Resolution == ConflictResolution.ManualRequired)
                {
                    await LogConflictAsync(queueItem, serverSnapshot.Value, decision, ct);
                    await UpdateQueueItemAsync(queueItem.Id, SyncStatus.Conflicted,
                        decision.Reason, decision.Resolution, null, ct);
                    return new SyncOperationResult(
                        op.OperationId, "Conflicted", null,
                        decision.Reason, decision.Resolution.ToString(), serverSnapshot);
                }

                if (decision.Resolution == ConflictResolution.ServerWins)
                {
                    await UpdateQueueItemAsync(queueItem.Id, SyncStatus.Skipped,
                        decision.Reason, decision.Resolution, null, ct);
                    return new SyncOperationResult(
                        op.OperationId, "Skipped", op.EntityId,
                        decision.Reason, "ServerWins", serverSnapshot);
                }

                // ClientWins or Merged — apply the payload (or merged payload)
                var payloadToApply = decision.Resolution == ConflictResolution.Merged && decision.MergedPayload.HasValue
                    ? decision.MergedPayload.Value
                    : op.Payload;

                await ApplyToEntityAsync(conn, op.EntityType, op.EntityId!, op.Operation, payloadToApply, ct);
                await LogConflictAsync(queueItem, serverSnapshot.Value, decision, ct);
                await UpdateQueueItemAsync(queueItem.Id, SyncStatus.Applied,
                    null, decision.Resolution, op.EntityId, ct);

                return new SyncOperationResult(
                    op.OperationId, "Applied", op.EntityId,
                    $"Conflict auto-resolved: {decision.Resolution}", decision.Resolution.ToString(), null);
            }

            // No conflict — apply directly
            var appliedId = await ApplyToEntityAsync(conn, op.EntityType, op.EntityId, op.Operation, op.Payload, ct);
            await UpdateQueueItemAsync(queueItem.Id, SyncStatus.Applied, null, null, appliedId, ct);

            return new SyncOperationResult(op.OperationId, "Applied", appliedId, null, null, null);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to apply sync op {OpId}", op.OperationId);
            await UpdateQueueItemAsync(queueItem.Id, SyncStatus.Rejected, ex.Message, null, null, ct);
            return new SyncOperationResult(op.OperationId, "Rejected", null, ex.Message, null, null);
        }
    }

    // ─── Apply mutation to actual entity table ────────────────────────────────
    private async Task<string?> ApplyToEntityAsync(NpgsqlConnection conn,
        string entityType, string? entityId, string operation, JsonElement payload, CancellationToken ct)
    {
        var table = entityType.ToLowerInvariant() switch
        {
            "farm" => "farms",
            "loan" => "loans",
            "order" => "orders",
            "transaction" => "transactions",
            "alert" => "alerts",
            _ => throw new InvalidOperationException($"Unknown entity type: {entityType}")
        };

        switch (operation)
        {
            case "CREATE":
                {
                    // Build INSERT from payload keys
                    var obj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(payload.GetRawText())!;
                    obj.Remove("id"); // let DB generate snowflake ID
                    var cols = string.Join(", ", obj.Keys.Select(ToSnakeCase));
                    var vals = string.Join(", ", obj.Keys.Select((k, i) => $"@p{i}"));
                    var sql = $"INSERT INTO {table} ({cols}) VALUES ({vals}) RETURNING id";

                    var cmd = new NpgsqlCommand(sql, conn);
                    var paramList = obj.Values.ToList();
                    for (int i = 0; i < paramList.Count; i++)
                        cmd.Parameters.AddWithValue($"p{i}", GetValue(paramList[i]));

                    var newId = await cmd.ExecuteScalarAsync(ct);
                    return newId?.ToString();
                }
            case "UPDATE":
                {
                    var obj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(payload.GetRawText())!;
                    obj.Remove("id");
                    obj["updated_at"] = JsonSerializer.SerializeToElement(DateTimeOffset.UtcNow);

                    var sets = string.Join(", ", obj.Keys.Select((k, i) => $"{ToSnakeCase(k)} = @p{i}"));
                    var sql = $"UPDATE {table} SET {sets} WHERE id = @id";

                    var cmd = new NpgsqlCommand(sql, conn);
                    var paramList = obj.Values.ToList();
                    for (int i = 0; i < paramList.Count; i++)
                        cmd.Parameters.AddWithValue($"p{i}", GetValue(paramList[i]));
                    cmd.Parameters.AddWithValue("id", long.Parse(entityId!));

                    await cmd.ExecuteNonQueryAsync(ct);
                    return entityId;
                }
            case "DELETE":
                {
                    await conn.ExecuteAsync($"DELETE FROM {table} WHERE id = @id", new { id = long.Parse(entityId!) });
                    return entityId;
                }
            default:
                throw new InvalidOperationException($"Unknown operation: {operation}");
        }
    }

    // ─── DELTA PULL: Server pushes changes client missed ─────────────────────
    public async Task<SyncDeltaResponse> PullDeltaAsync(Guid userId, SyncDeltaRequest request, CancellationToken ct)
    {
        var changes = new List<SyncDeltaItem>();

        // Convert lastServerSeq (Unix ms) back to a UTC timestamp for filtering.
        // If the client sends 0 (first sync), pull everything from the last 30 days.
        var sinceDate = request.LastServerSeq > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(request.LastServerSeq).UtcDateTime
            : DateTime.UtcNow.AddDays(-30);

        // Also honour the explicit LastSyncAt if it is older (take the earlier of the two)
        if (request.LastSyncAt != default && request.LastSyncAt.UtcDateTime < sinceDate)
            sinceDate = request.LastSyncAt.UtcDateTime;

        await using var conn = new NpgsqlConnection(_connString);
        await conn.OpenAsync(ct);

        foreach (var entityType in request.EntityTypes)
        {
            // Each table has slightly different timestamp column availability
            var (table, timestampCol) = entityType.ToLowerInvariant() switch
            {
                "farm" => ("farms", "COALESCE(updated_at, created_at)"),
                "loan" => ("loans", "COALESCE(updated_at, created_at)"),
                "alert" => ("alerts", "created_at"),
                _ => (string.Empty, string.Empty)
            };
            if (string.IsNullOrEmpty(table)) continue;

            // Filter purely by timestamp — no UUID/BIGINT comparison
            var sql = $@"
                SELECT id::text AS id,
                       {timestampCol} AS changed_at,
                       row_to_json(t)::text AS snapshot
                FROM   {table} t
                WHERE  {timestampCol} > @since
                ORDER  BY {timestampCol}
                LIMIT  500";

            var rows = await conn.QueryAsync(sql, new { since = sinceDate });
            foreach (var row in rows)
            {
                var snapshot = JsonSerializer.Deserialize<JsonElement>((string)row.snapshot);
                changes.Add(new SyncDeltaItem(
                    entityType,
                    (string)row.id,
                    "UPDATE",
                    (DateTimeOffset)(DateTime)row.changed_at,
                    snapshot));
            }
        }

        // Use current UTC Unix ms as the new watermark — avoids UUID arithmetic entirely
        var serverSeq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return new SyncDeltaResponse(serverSeq, DateTimeOffset.UtcNow, changes.Count, changes);
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────
    private async Task<(JsonElement? snapshot, DateTimeOffset updatedAt)> GetServerSnapshotAsync(
        NpgsqlConnection conn, string entityType, string? entityId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(entityId)) return (null, default);

        var table = entityType.ToLowerInvariant() switch
        {
            "farm" => "farms",
            "loan" => "loans",
            "order" => "orders",
            _ => string.Empty
        };
        if (string.IsNullOrEmpty(table)) return (null, default);

        var row = await conn.QueryFirstOrDefaultAsync(
            $"SELECT row_to_json(t)::text as snap, updated_at FROM {table} t WHERE id = @id",
            new { id = long.Parse(entityId) });

        if (row == null) return (null, default);
        return (JsonSerializer.Deserialize<JsonElement>((string)row.snap), (DateTimeOffset)row.updated_at);
    }

    private async Task LogConflictAsync(SyncQueueItem item, JsonElement serverSnapshot,
        ConflictDecision decision, CancellationToken ct)
    {
        var conflict = new SyncConflict
        {
            SyncQueueId = item.Id,
            EntityType = item.EntityType,
            EntityId = item.EntityId ?? "",
            ClientId = item.ClientId,
            UserId = item.UserId,
            ClientPayload = JsonDocument.Parse(item.Payload.RootElement.GetRawText()),
            ServerSnapshot = JsonDocument.Parse(serverSnapshot.GetRawText()),
            MergedPayload = decision.MergedPayload.HasValue
                ? JsonDocument.Parse(decision.MergedPayload.Value.GetRawText()) : null,
            Resolution = decision.Resolution,
            AutoResolved = decision.AutoResolved,
            Notes = decision.Reason,
        };
        _db.Set<SyncConflict>().Add(conflict);
        await _db.SaveChangesAsync(ct);
    }

    private async Task UpdateQueueItemAsync(long id, SyncStatus status, string? conflictReason,
        ConflictResolution? resolution, string? appliedId, CancellationToken ct)
    {
        await _db.Database.ExecuteSqlRawAsync(
            @"UPDATE sync_queue SET status=@s, conflict_reason=@cr, conflict_resolution=@res,
              applied_entity_id=@aid, resolved_at=@rat WHERE id=@id",
            new NpgsqlParameter("@s", status.ToString()),
            new NpgsqlParameter("@cr", (object?)conflictReason ?? DBNull.Value),
            new NpgsqlParameter("@res", (object?)resolution?.ToString() ?? DBNull.Value),
            new NpgsqlParameter("@aid", (object?)appliedId ?? DBNull.Value),
            new NpgsqlParameter("@rat", status == SyncStatus.Applied ? (object)DateTimeOffset.UtcNow : DBNull.Value),
            new NpgsqlParameter("@id", id));
    }

    private async Task UpsertClientSyncStateAsync(string clientId, Guid userId,
        Dictionary<string, long> vectorClock, int newConflicts, CancellationToken ct)
    {
        var vcJson = JsonSerializer.Serialize(vectorClock);
        await _db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO client_sync_state (client_id, user_id, last_sync_at, vector_clock, conflict_count)
            VALUES (@cid, @uid, NOW(), @vc::jsonb, @cc)
            ON CONFLICT (client_id, user_id) DO UPDATE SET
                last_sync_at = NOW(),
                vector_clock = @vc::jsonb,
                conflict_count = client_sync_state.conflict_count + @cc",
            new NpgsqlParameter("@cid", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = clientId },
            new NpgsqlParameter("@uid", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = userId },
            new NpgsqlParameter("@vc", NpgsqlTypes.NpgsqlDbType.Text) { Value = vcJson },
            new NpgsqlParameter("@cc", NpgsqlTypes.NpgsqlDbType.Integer) { Value = newConflicts });
    }

    private Task<long> GetCurrentServerSeqAsync(CancellationToken ct)
    {
        // Use Unix milliseconds as the watermark — avoids any UUID arithmetic.
        // Clients store this and send it back as LastServerSeq on the next delta pull.
        return Task.FromResult(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    public async Task<List<SyncConflictDto>> GetConflictsAsync(Guid userId, CancellationToken ct)
    {
        return await _db.Set<SyncConflict>()
            .Where(c => c.UserId == userId || c.AutoResolved == false)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new SyncConflictDto(
                c.Id, c.SyncQueueId, c.EntityType, c.EntityId, c.ClientId,
                c.User.FullName,
                JsonSerializer.Deserialize<JsonElement>(c.ClientPayload.RootElement.GetRawText()),
                JsonSerializer.Deserialize<JsonElement>(c.ServerSnapshot.RootElement.GetRawText()),
                c.Resolution.ToString(), c.AutoResolved, c.Notes, c.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<bool> ResolveConflictAsync(long conflictId, Guid resolvedById,
        ResolveConflictRequest request, CancellationToken ct)
    {
        var conflict = await _db.Set<SyncConflict>().FindAsync([conflictId], ct);
        if (conflict == null) return false;

        conflict.Resolution = Enum.Parse<ConflictResolution>(request.Resolution);
        conflict.Notes = request.Notes;
        if (request.MergedPayload.HasValue)
            conflict.MergedPayload = JsonDocument.Parse(request.MergedPayload.Value.GetRawText());

        var queueItem = await _db.Set<SyncQueueItem>().FindAsync([conflict.SyncQueueId], ct);
        if (queueItem != null)
        {
            queueItem.Status = SyncStatus.Applied;
            queueItem.ConflictResolutionType = conflict.Resolution;
            queueItem.ResolvedAt = DateTimeOffset.UtcNow;
            queueItem.ResolvedById = resolvedById;
        }

        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<ClientSyncStatusResponse> GetStatusAsync(string clientId, Guid userId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_connString);
        await conn.OpenAsync(ct);

        // Use DynamicParameters so Dapper sends the correct wire types
        var p = new DynamicParameters();
        p.Add("cid", clientId, DbType.String);
        p.Add("uid", userId, DbType.Guid);

        var row = await conn.QueryFirstOrDefaultAsync(
            "SELECT * FROM client_sync_state WHERE client_id=@cid AND user_id=@uid", p);

        if (row == null)
            return new ClientSyncStatusResponse(clientId, DateTimeOffset.MinValue, 0, 0, 0, false);

        var conflictCount = (int)row.conflict_count;
        return new ClientSyncStatusResponse(
            clientId, (DateTimeOffset)row.last_sync_at, (long)row.last_server_seq,
            (int)row.pending_count, conflictCount, conflictCount > 0);
    }

    // ─── Utility ──────────────────────────────────────────────────────────────
    private static string ToSnakeCase(string s) =>
        string.Concat(s.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + c : c.ToString())).ToLower();

    private static object GetValue(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString()!,
        JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => DBNull.Value,
        _ => el.GetRawText()
    };
}