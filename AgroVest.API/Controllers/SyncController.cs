using AgroVest.Core.DTOs;
using AgroVest.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace AgroVest.API.Controllers;

/// <summary>
/// Offline-First Sync API
///
/// POST /api/sync/flush        — field agent uploads queued offline mutations
/// POST /api/sync/delta        — field agent pulls server changes since last sync
/// GET  /api/sync/status       — check sync state for a client device
/// GET  /api/sync/conflicts    — list unresolved conflicts (admin)
/// POST /api/sync/conflicts/{id}/resolve — manually resolve a conflict
/// </summary>
[ApiController]
[Route("api/sync")]
[Authorize]
public class SyncController : ControllerBase
{
    private readonly ISyncService _sync;
    private readonly ILogger<SyncController> _log;

    public SyncController(ISyncService sync, ILogger<SyncController> log)
    {
        _sync = sync;
        _log = log;
    }

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new UnauthorizedAccessException("No user ID in token"));

    // ── POST /api/sync/flush ──────────────────────────────────────────────────
    /// <summary>
    /// Field agent uploads all mutations queued in IndexedDB while offline.
    /// Operations are processed in order; idempotency keys prevent double-apply.
    /// Returns per-operation results including conflict details.
    /// </summary>
    [HttpPost("flush")]
    [ProducesResponseType(typeof(ApiResponse<SyncFlushResponse>), 200)]
    public async Task<IActionResult> Flush([FromBody] SyncFlushRequest request, CancellationToken ct)
    {
        if (request.Operations.Count == 0)
            return Ok( ApiResponse<SyncFlushResponse>.Ok(
                new SyncFlushResponse(request.ClientId, 0, 0, 0, 0, [], 0, []),
                "No operations to sync"));
        //        return Ok(ApiResponse<SyncFlushResponse>.Ok(
        //new SyncFlushResponse(request.ClientId, 0, 0, 0, 0, [], 0, []),
        //"No operations to sync"));

        if (request.Operations.Count > 500)
               return BadRequest( ApiResponse<object>.Fail( "Max 500 operations per flush"));
       //     return BadRequest( ApiResponse<object>.Fail("Max 500 operations per flush"));

        _log.LogInformation("Sync flush from client={Client} user={User} ops={Count}",
            request.ClientId, UserId, request.Operations.Count);

        var result = await _sync.FlushAsync(UserId, request, ct);

        return Ok(  ApiResponse<SyncFlushResponse>.Ok(result,
            $"Flush complete: {result.Accepted} applied, {result.Conflicted} conflicted, " +
            $"{result.Rejected} rejected, {result.Skipped} skipped"));
    }

    // ── POST /api/sync/delta ──────────────────────────────────────────────────
    /// <summary>
    /// Pull all server-side changes since client's last sync watermark.
    /// Client uses this to update its local IndexedDB cache on reconnect.
    /// </summary>
    [HttpPost("delta")]
    [ProducesResponseType(typeof(ApiResponse<SyncDeltaResponse>), 200)]
    public async Task<IActionResult> PullDelta([FromBody] SyncDeltaRequest request, CancellationToken ct)
    {
        _log.LogInformation("Delta pull: client={Client} sinceSeq={Seq} sinceDate={Date}",
            request.ClientId, request.LastServerSeq, request.LastSyncAt);

        var result = await _sync.PullDeltaAsync(UserId, request, ct);
        return Ok( ApiResponse<SyncDeltaResponse>.Ok(result,
            $"{result.TotalChanges} changes since last sync"));
    }

    // ── GET /api/sync/status?clientId=xxx ────────────────────────────────────
    [HttpGet("status")]
    [ProducesResponseType(typeof(ApiResponse<ClientSyncStatusResponse>), 200)]
    public async Task<IActionResult> GetStatus([FromQuery] string clientId, CancellationToken ct)
    {
        var result = await _sync.GetStatusAsync(clientId, UserId, ct);
        return Ok(ApiResponse<ClientSyncStatusResponse>.Ok(result, "OK"));
    }

    // ── GET /api/sync/conflicts ───────────────────────────────────────────────
    [HttpGet("conflicts")]
    [Authorize(Roles = "SuperAdmin,Admin,FieldAgent")]
    [ProducesResponseType(typeof(ApiResponse<List<SyncConflictDto>>), 200)]
    public async Task<IActionResult> GetConflicts(CancellationToken ct)
    {
        var conflicts = await _sync.GetConflictsAsync(UserId, ct);
        return Ok( ApiResponse<List<SyncConflictDto>>.Ok(conflicts,
            $"{conflicts.Count} conflicts"));
    }

    // ── POST /api/sync/conflicts/{id}/resolve ─────────────────────────────────
    [HttpPost("conflicts/{id:long}/resolve")]
    [Authorize(Roles = "SuperAdmin,Admin")]
    [ProducesResponseType(typeof(ApiResponse<object>), 200)]
    public async Task<IActionResult> ResolveConflict(long id,
        [FromBody] ResolveConflictRequest request, CancellationToken ct)
    {
        var ok = await _sync.ResolveConflictAsync(id, UserId, request, ct);
        if (!ok) return NotFound( ApiResponse<object>.Fail( "Conflict not found"));
        return Ok( ApiResponse<object>.Ok(new { }, "Conflict resolved"));
    }
}
