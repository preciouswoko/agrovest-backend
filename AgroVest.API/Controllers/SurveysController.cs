using AgroVest.Core.DTOs;
using AgroVest.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace AgroVest.API.Controllers;

/// <summary>
/// Survey Management API
///
/// POST   /api/surveys                         Create survey job
/// GET    /api/surveys                         List surveys
/// GET    /api/surveys/{id}                    Get full survey detail
/// POST   /api/surveys/{id}/points             Add GPS point
/// POST   /api/surveys/{id}/legs               Add traverse leg
/// POST   /api/surveys/{id}/trees              Add tree
/// POST   /api/surveys/{id}/benchmarks         Add benchmark/TBM
/// POST   /api/surveys/{id}/compute            Run computation engine
/// PATCH  /api/surveys/{id}/status             Update pipeline status
/// GET    /api/surveys/{id}/report             Download technical report (HTML/PDF)
/// GET    /api/surveys/{id}/plan               Download survey plan (HTML/PDF)
/// </summary>
[ApiController]
[Route("api/surveys")]
[Authorize]
public class SurveysController : ControllerBase
{
    private readonly ISurveyService _survey;

    public SurveysController(ISurveyService survey) => _survey = survey;

    private Guid AgentId => Guid.Parse(
        User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new UnauthorizedAccessException());

    // ── GET /api/surveys ──────────────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? farmId,
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var jobs = await _survey.ListAsync(farmId, status, page, pageSize, ct);
        return Ok( ApiResponse<List<SurveyJobDto>>.Ok(jobs, $"{jobs.Count} surveys"));
    }

    // ── GET /api/surveys/{id} ─────────────────────────────────────────────────
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        try
        {
            var detail = await _survey.GetAsync(id, ct);
            return Ok(ApiResponse<SurveyJobDetailDto>.Ok(detail, "OK"));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound( ApiResponse<object>.Fail( ex.Message));
        }
    }

    // ── POST /api/surveys ─────────────────────────────────────────────────────
    [HttpPost]
    [Authorize(Roles = "SuperAdmin,Admin,FieldAgent")]
    public async Task<IActionResult> Create(
        [FromBody] CreateSurveyJobRequest req, CancellationToken ct)
    {
        var job = await _survey.CreateAsync(AgentId, req, ct);
        return CreatedAtAction(nameof(Get), new { id = job.Id },
             ApiResponse<SurveyJobDto>.Ok(job, "Survey job created"));
    }

    // ── POST /api/surveys/{id}/points ─────────────────────────────────────────
    [HttpPost("{id:guid}/points")]
    public async Task<IActionResult> AddPoint(
        Guid id, [FromBody] AddSurveyPointRequest req, CancellationToken ct)
    {
        var pt = await _survey.AddPointAsync(id, req, ct);
        return Ok( ApiResponse<SurveyPointDto>.Ok(pt, "Point added"));
    }

    // ── POST /api/surveys/{id}/legs ───────────────────────────────────────────
    [HttpPost("{id:guid}/legs")]
    public async Task<IActionResult> AddLeg(
        Guid id, [FromBody] AddSurveyLegRequest req, CancellationToken ct)
    {
        var leg = await _survey.AddLegAsync(id, req, ct);
        return Ok( ApiResponse<SurveyLegDto>.Ok(leg, "Leg added"));
    }

    // ── POST /api/surveys/{id}/trees ──────────────────────────────────────────
    [HttpPost("{id:guid}/trees")]
    public async Task<IActionResult> AddTree(
        Guid id, [FromBody] AddTreeRequest req, CancellationToken ct)
    {
        var tree = await _survey.AddTreeAsync(id, req, ct);
        return Ok(ApiResponse<SurveyTreeDto>.Ok(tree, "Tree added"));
    }

    // ── POST /api/surveys/{id}/benchmarks ─────────────────────────────────────
    [HttpPost("{id:guid}/benchmarks")]
    public async Task<IActionResult> AddBenchmark(
        Guid id, [FromBody] AddBenchmarkRequest req, CancellationToken ct)
    {
        var bm = await _survey.AddBenchmarkAsync(id, req, ct);
        return Ok(ApiResponse<SurveyBenchmarkDto>.Ok(bm, "Benchmark added"));
    }

    // ── POST /api/surveys/{id}/compute ────────────────────────────────────────
    [HttpPost("{id:guid}/compute")]
    [Authorize(Roles = "SuperAdmin,Admin,FieldAgent")]
    public async Task<IActionResult> Compute(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _survey.ComputeAsync(id, ct);
            return Ok( ApiResponse<ComputationResultDto>.Ok(result,
                $"Computation complete · Area: {result.AreaHectares:F4} ha · {result.RelativePrecision}"));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest( ApiResponse<object>.Fail( ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound( ApiResponse<object>.Fail( ex.Message));
        }
    }

    // ── PATCH /api/surveys/{id}/status ────────────────────────────────────────
    [HttpPatch("{id:guid}/status")]
    [Authorize(Roles = "SuperAdmin,Admin,FieldAgent")]
    public async Task<IActionResult> UpdateStatus(
        Guid id, [FromBody] UpdateSurveyStatusRequest req, CancellationToken ct)
    {
        var ok = await _survey.UpdateStatusAsync(id, req.Status, ct);
        return ok
            ? Ok(ApiResponse<object>.Ok(new
            {
            }, "Status updated"))
            : BadRequest( ApiResponse<object>.Fail("Invalid status value"));
    }

    // ── GET /api/surveys/{id}/report ──────────────────────────────────────────
    [HttpGet("{id:guid}/report")]
    public async Task<IActionResult> DownloadReport(Guid id, CancellationToken ct)
    {
        var bytes = await _survey.GenerateReportPdfAsync(id, ct);
        return File(bytes, "text/html", $"survey-report-{id:N}.html");
    }

    // ── GET /api/surveys/{id}/plan ────────────────────────────────────────────
    [HttpGet("{id:guid}/plan")]
    public async Task<IActionResult> DownloadPlan(Guid id, CancellationToken ct)
    {
        var bytes = await _survey.GeneratePlanPdfAsync(id, ct);
        return File(bytes, "text/html", $"survey-plan-{id:N}.html");
    }
}