using System.Text.Json;
using System.Text.Json.Nodes;
using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using Microsoft.Extensions.Logging;

namespace AgroVest.Infrastructure.Services;

/// <summary>
/// Conflict Resolver — determines how to handle concurrent edits when an offline
/// client flushes mutations that conflict with server state.
///
/// Strategy (per BRD):
///   1. Vector clock comparison — if client clock strictly dominates, ClientWins
///   2. Timestamp fallback — if server is newer, ServerWins (last-write-wins)
///   3. Field-level merge — for non-overlapping field edits, Merged
///   4. ManualRequired — for financial entities (Loan amounts, Transaction totals)
/// </summary>
public interface IConflictResolver
{
    Task<ConflictDecision> ResolveAsync(
        SyncOperationDto incoming,
        JsonElement serverSnapshot,
        DateTimeOffset serverUpdatedAt,
        CancellationToken ct = default);
}

public record ConflictDecision(
    ConflictResolution Resolution,
    bool AutoResolved,
    JsonElement? MergedPayload,
    string Reason
);

public class ConflictResolver : IConflictResolver
{
    private readonly ILogger<ConflictResolver> _log;

    // These fields on financial entities ALWAYS require manual review if conflicted
    private static readonly HashSet<string> _financialFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "principalAmount", "interestRate", "totalRepayable", "amountRepaid",
        "unitPrice", "totalAmount", "amount"
    };

    // These entities are too sensitive for auto-merge — always ManualRequired if conflicted
    private static readonly HashSet<string> _sensitiveEntities = new(StringComparer.OrdinalIgnoreCase)
    {
        "Transaction", "Loan"
    };

    public ConflictResolver(ILogger<ConflictResolver> log) => _log = log;

    public Task<ConflictDecision> ResolveAsync(
        SyncOperationDto incoming,
        JsonElement serverSnapshot,
        DateTimeOffset serverUpdatedAt,
        CancellationToken ct = default)
    {
        _log.LogInformation(
            "Resolving conflict: entity={Entity}/{Id} op={Op} clientTs={ClientTs} serverTs={ServerTs}",
            incoming.EntityType, incoming.EntityId, incoming.Operation,
            incoming.ClientTimestamp, serverUpdatedAt);

        // ── Rule 1: Sensitive financial entities → always ManualRequired ──────
        if (_sensitiveEntities.Contains(incoming.EntityType))
        {
            return Task.FromResult(new ConflictDecision(
                ConflictResolution.ManualRequired,
                AutoResolved: false,
                MergedPayload: null,
                Reason: $"{incoming.EntityType} mutations require manual review due to financial sensitivity"));
        }

        // ── Rule 2: DELETE operations → ServerWins (protect data integrity) ──
        if (incoming.Operation == "DELETE")
        {
            return Task.FromResult(new ConflictDecision(
                ConflictResolution.ServerWins,
                AutoResolved: true,
                MergedPayload: null,
                Reason: "DELETE conflicts default to ServerWins to protect referential integrity"));
        }

        // ── Rule 3: Vector clock comparison ───────────────────────────────────
        var vcResult = CompareVectorClocks(incoming.VectorClock, serverSnapshot);
        if (vcResult == VectorClockRelation.ClientDominates)
        {
            return Task.FromResult(new ConflictDecision(
                ConflictResolution.ClientWins,
                AutoResolved: true,
                MergedPayload: null,
                Reason: "Client vector clock strictly dominates server — client has causally later state"));
        }

        // ── Rule 4: Timestamp last-write-wins for non-financial fields ────────
        if (incoming.ClientTimestamp > serverUpdatedAt)
        {
            // Try field-level merge first
            var mergeResult = TryFieldMerge(incoming.Payload, serverSnapshot, incoming.EntityType);
            if (mergeResult.Success)
            {
                return Task.FromResult(new ConflictDecision(
                    ConflictResolution.Merged,
                    AutoResolved: true,
                    MergedPayload: mergeResult.Merged,
                    Reason: $"Field-level merge succeeded. Client fields: [{mergeResult.ClientFields}], Server fields: [{mergeResult.ServerFields}]"));
            }

            // Client is newer but fields overlap — ClientWins if no financial fields
            if (!mergeResult.HasFinancialConflict)
            {
                return Task.FromResult(new ConflictDecision(
                    ConflictResolution.ClientWins,
                    AutoResolved: true,
                    MergedPayload: null,
                    Reason: "Client timestamp is more recent; non-financial field conflict resolved as ClientWins"));
            }
        }

        // ── Rule 5: Server is newer or financial conflict → ServerWins / Manual
        var hasFinancial = HasFinancialFields(incoming.Payload);
        return Task.FromResult(new ConflictDecision(
            hasFinancial ? ConflictResolution.ManualRequired : ConflictResolution.ServerWins,
            AutoResolved: !hasFinancial,
            MergedPayload: null,
            Reason: hasFinancial
                ? "Financial field conflict detected — manual review required"
                : "Server state is more recent; applying ServerWins"));
    }

    // ─── Vector Clock Comparison ──────────────────────────────────────────────
    private enum VectorClockRelation { ClientDominates, ServerDominates, Concurrent }

    private static VectorClockRelation CompareVectorClocks(
        Dictionary<string, long> clientClock,
        JsonElement serverSnapshot)
    {
        // Extract server vector clock from snapshot if present
        if (!serverSnapshot.TryGetProperty("vectorClock", out var serverClockEl) &&
            !serverSnapshot.TryGetProperty("vector_clock", out serverClockEl))
            return VectorClockRelation.Concurrent; // no server clock, treat as concurrent

        var serverClock = new Dictionary<string, long>();
        foreach (var prop in serverClockEl.EnumerateObject())
            serverClock[prop.Name] = prop.Value.GetInt64();

        bool clientAhead = false, serverAhead = false;

        var allKeys = clientClock.Keys.Union(serverClock.Keys);
        foreach (var key in allKeys)
        {
            var cv = clientClock.GetValueOrDefault(key, 0L);
            var sv = serverClock.GetValueOrDefault(key, 0L);
            if (cv > sv) clientAhead = true;
            if (sv > cv) serverAhead = true;
        }

        if (clientAhead && !serverAhead) return VectorClockRelation.ClientDominates;
        if (serverAhead && !clientAhead) return VectorClockRelation.ServerDominates;
        return VectorClockRelation.Concurrent;
    }

    // ─── Field-Level Merge ────────────────────────────────────────────────────
    private record MergeResult(bool Success, bool HasFinancialConflict,
        JsonElement? Merged, string ClientFields, string ServerFields);

    private MergeResult TryFieldMerge(JsonElement client, JsonElement server, string entityType)
    {
        try
        {
            var clientProps = client.EnumerateObject().ToDictionary(p => p.Name, p => p);
            var serverProps = server.EnumerateObject().ToDictionary(p => p.Name, p => p);

            // Find which fields each side modified (compared to common base fields)
            var skipFields = new HashSet<string> { "id", "updatedAt", "updated_at", "createdAt", "created_at" };
            var clientChanged = clientProps.Keys.Except(skipFields).ToHashSet();
            var serverChanged = serverProps.Keys.Except(skipFields).ToHashSet();
            var overlap = clientChanged.Intersect(serverChanged).ToList();

            // If overlap contains financial fields — can't auto-merge
            var financialOverlap = overlap.Where(f => _financialFields.Contains(f)).ToList();
            if (financialOverlap.Any())
                return new MergeResult(false, true, null,
                    string.Join(",", clientChanged), string.Join(",", serverChanged));

            // No overlap — merge client and server non-overlapping fields
            if (!overlap.Any())
            {
                var merged = new JsonObject();
                // Start with server state as base
                foreach (var (k, v) in serverProps)
                    merged[k] = JsonNode.Parse(v.Value.GetRawText());
                // Apply client-only fields on top
                foreach (var key in clientChanged.Except(serverChanged))
                    merged[key] = JsonNode.Parse(clientProps[key].Value.GetRawText());

                return new MergeResult(true, false,
                    JsonSerializer.SerializeToElement(merged),
                    string.Join(",", clientChanged.Except(serverChanged)),
                    string.Join(",", serverChanged));
            }

            // Overlap exists but no financial fields — check if values are identical
            var realConflicts = overlap.Where(f =>
                clientProps.TryGetValue(f, out var cv) &&
                serverProps.TryGetValue(f, out var sv) &&
                cv.Value.GetRawText() != sv.Value.GetRawText()).ToList();

            if (!realConflicts.Any())
            {
                // Overlap but same values — trivial merge, take server
                return new MergeResult(true, false, server,
                    string.Join(",", clientChanged), string.Join(",", serverChanged));
            }

            return new MergeResult(false, false, null,
                string.Join(",", clientChanged), string.Join(",", serverChanged));
        }
        catch (Exception ex)
        {
            return new MergeResult(false, false, null, "", ex.Message);
        }
    }

    private static bool HasFinancialFields(JsonElement payload)
    {
        return payload.EnumerateObject().Any(p => _financialFields.Contains(p.Name));
    }
}
