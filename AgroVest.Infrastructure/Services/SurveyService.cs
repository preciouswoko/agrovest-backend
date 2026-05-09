using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.Text;

namespace AgroVest.Infrastructure.Services;

public interface ISurveyService
{
    Task<List<SurveyJobDto>> ListAsync(Guid? farmId, string? status, int page, int pageSize, CancellationToken ct);
    Task<SurveyJobDetailDto> GetAsync(Guid id, CancellationToken ct);
    Task<SurveyJobDto> CreateAsync(Guid agentId, CreateSurveyJobRequest req, CancellationToken ct);
    Task<SurveyPointDto> AddPointAsync(Guid jobId, AddSurveyPointRequest req, CancellationToken ct);
    Task<SurveyLegDto> AddLegAsync(Guid jobId, AddSurveyLegRequest req, CancellationToken ct);
    Task<SurveyTreeDto> AddTreeAsync(Guid jobId, AddTreeRequest req, CancellationToken ct);
    Task<SurveyBenchmarkDto> AddBenchmarkAsync(Guid jobId, AddBenchmarkRequest req, CancellationToken ct);
    Task<ComputationResultDto> ComputeAsync(Guid jobId, CancellationToken ct);
    Task<bool> UpdateStatusAsync(Guid jobId, string status, CancellationToken ct);
    Task<byte[]> GenerateReportPdfAsync(Guid jobId, CancellationToken ct);
    Task<byte[]> GeneratePlanPdfAsync(Guid jobId, CancellationToken ct);
}

public class SurveyService : ISurveyService
{
    private readonly AgroVestDbContext _db;
    private readonly ISurveyComputationService _compute;

    public SurveyService(AgroVestDbContext db, ISurveyComputationService compute)
    {
        _db = db;
        _compute = compute;
    }

    // ── List ──────────────────────────────────────────────────────────────────
    public async Task<List<SurveyJobDto>> ListAsync(
        Guid? farmId, string? status, int page, int pageSize, CancellationToken ct)
    {
        var q = _db.Set<SurveyJob>()
            .Include(j => j.Agent)
            .Include(j => j.Farm)
            .Include(j => j.Points)
            .Include(j => j.Trees)
            .AsQueryable();

        if (farmId.HasValue) q = q.Where(j => j.FarmId == farmId);
        if (!string.IsNullOrEmpty(status) &&
            Enum.TryParse<SurveyStatus>(status, true, out var s))
            q = q.Where(j => j.Status == s);

        var jobs = await q
            .OrderByDescending(j => j.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        return jobs.Select(ToDto).ToList();
    }

    // ── Get detail ────────────────────────────────────────────────────────────
    public async Task<SurveyJobDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var job = await _db.Set<SurveyJob>()
            .Include(j => j.Agent).Include(j => j.Farm)
            .Include(j => j.Points.OrderBy(p => p.PointNumber))
            .Include(j => j.Legs.OrderBy(l => l.FromPoint))
            .Include(j => j.Computation)
            .Include(j => j.Trees.OrderBy(t => t.TreeNumber))
            .Include(j => j.Benchmarks)
            .FirstOrDefaultAsync(j => j.Id == id, ct)
            ?? throw new KeyNotFoundException($"Survey job {id} not found");

        return new SurveyJobDetailDto(
            ToDto(job),
            job.Points.Select(ToPointDto).ToList(),
            job.Legs.Select(ToLegDto).ToList(),
            job.Computation is null ? null : ToComputationDto(job.Computation),
            job.Trees.Select(ToTreeDto).ToList(),
            job.Benchmarks.Select(ToBenchmarkDto).ToList());
    }

    // ── Create ────────────────────────────────────────────────────────────────
    public async Task<SurveyJobDto> CreateAsync(Guid agentId, CreateSurveyJobRequest req, CancellationToken ct)
    {
        var job = new SurveyJob
        {
            Id = Guid.NewGuid(),
            AgentId = agentId,
            FarmId = req.FarmId,
            Title = req.Title,
            SurveyType = Enum.Parse<SurveyType>(req.SurveyType, true),
            Datum = req.Datum,
            ClientName = req.ClientName,
            NearestLandmark = req.NearestLandmark,
            EquipmentUsed = req.EquipmentUsed,
            WeatherConditions = req.WeatherConditions,
            Description = req.Description,
            IsClosedTraverse = req.IsClosedTraverse,
            FieldDate = string.IsNullOrEmpty(req.FieldDate)
                               ? null : DateOnly.Parse(req.FieldDate),
        };
        _db.Set<SurveyJob>().Add(job);
        await _db.SaveChangesAsync(ct);
        await _db.Entry(job).Reference(j => j.Agent).LoadAsync(ct);
        await _db.Entry(job).Reference(j => j.Farm).LoadAsync(ct);
        return ToDto(job);
    }

    // ── Add point ─────────────────────────────────────────────────────────────
    public async Task<SurveyPointDto> AddPointAsync(Guid jobId, AddSurveyPointRequest req, CancellationToken ct)
    {
        var pt = new SurveyPoint
        {
            Id = Guid.NewGuid(),
            SurveyJobId = jobId,
            PointNumber = req.PointNumber,
            Label = req.Label,
            Latitude = (decimal)req.Latitude,
            Longitude = (decimal)req.Longitude,
            Elevation = req.Elevation.HasValue ? (decimal)req.Elevation : null,
            GpsAccuracyM = req.GpsAccuracyM.HasValue ? (decimal)req.GpsAccuracyM : null,
            NumReadings = req.NumReadings,
            Notes = req.Notes,
        };
        _db.Set<SurveyPoint>().Add(pt);
        await _db.SaveChangesAsync(ct);
        return ToPointDto(pt);
    }

    // ── Add leg ───────────────────────────────────────────────────────────────
    public async Task<SurveyLegDto> AddLegAsync(Guid jobId, AddSurveyLegRequest req, CancellationToken ct)
    {
        var leg = new SurveyLeg
        {
            Id = Guid.NewGuid(),
            SurveyJobId = jobId,
            FromPoint = req.FromPoint,
            ToPoint = req.ToPoint,
            ObservedBearing = (decimal)req.ObservedBearing,
            ObservedDistance = (decimal)req.ObservedDistance,
        };
        _db.Set<SurveyLeg>().Add(leg);
        await _db.SaveChangesAsync(ct);
        return ToLegDto(leg);
    }

    // ── Add tree ──────────────────────────────────────────────────────────────
    public async Task<SurveyTreeDto> AddTreeAsync(Guid jobId, AddTreeRequest req, CancellationToken ct)
    {
        var tree = new SurveyTree
        {
            Id = Guid.NewGuid(),
            SurveyJobId = jobId,
            TreeNumber = req.TreeNumber,
            Species = req.Species,
            Latitude = (decimal)req.Latitude,
            Longitude = (decimal)req.Longitude,
            DiameterCm = req.DiameterCm.HasValue ? (decimal)req.DiameterCm : null,
            HeightM = req.HeightM.HasValue ? (decimal)req.HeightM : null,
            CanopySpreadM = req.CanopySpreadM.HasValue ? (decimal)req.CanopySpreadM : null,
            Condition = Enum.Parse<TreeCondition>(req.Condition, true),
            Notes = req.Notes,
        };
        _db.Set<SurveyTree>().Add(tree);
        await _db.SaveChangesAsync(ct);
        return ToTreeDto(tree);
    }

    // ── Add benchmark ─────────────────────────────────────────────────────────
    public async Task<SurveyBenchmarkDto> AddBenchmarkAsync(Guid jobId, AddBenchmarkRequest req, CancellationToken ct)
    {
        var bm = new SurveyBenchmark
        {
            Id = Guid.NewGuid(),
            SurveyJobId = jobId,
            Label = req.Label,
            Description = req.Description,
            MarkType = Enum.Parse<BenchmarkType>(req.MarkType, true),
            Latitude = req.Latitude.HasValue ? (decimal)req.Latitude : null,
            Longitude = req.Longitude.HasValue ? (decimal)req.Longitude : null,
            Elevation = req.Elevation.HasValue ? (decimal)req.Elevation : null,
            FoundSet = req.FoundSet,
        };
        _db.Set<SurveyBenchmark>().Add(bm);
        await _db.SaveChangesAsync(ct);
        return ToBenchmarkDto(bm);
    }

    // ── Compute ───────────────────────────────────────────────────────────────
    public async Task<ComputationResultDto> ComputeAsync(Guid jobId, CancellationToken ct)
    {
        var job = await _db.Set<SurveyJob>()
            .Include(j => j.Points).Include(j => j.Legs)
            .FirstOrDefaultAsync(j => j.Id == jobId, ct)
            ?? throw new KeyNotFoundException($"Survey job {jobId} not found");

        var result = _compute.Compute(job.Points, job.Legs, job.IsClosedTraverse);

        // Persist computation results
        var existing = await _db.Set<SurveyComputation>()
            .FirstOrDefaultAsync(c => c.SurveyJobId == jobId, ct);
        if (existing != null) _db.Set<SurveyComputation>().Remove(existing);

        _db.Set<SurveyComputation>().Add(new SurveyComputation
        {
            Id = Guid.NewGuid(),
            SurveyJobId = jobId,
            TotalPerimeterM = (decimal)result.TotalPerimeterM,
            AreaSqm = (decimal)result.AreaSqm,
            AreaHectares = (decimal)result.AreaHectares,
            AreaAcres = (decimal)result.AreaAcres,
            LinearMisclosureM = (decimal)result.LinearMisclosureM,
            RelativePrecision = result.RelativePrecision,
            AdjustmentMethod = AdjustmentMethod.Bowditch,
            SumDeltaEBefore = (decimal)result.SumDeltaEBefore,
            SumDeltaNBefore = (decimal)result.SumDeltaNBefore,
            SumDeltaEAfter = (decimal)result.SumDeltaEAfter,
            SumDeltaNAfter = (decimal)result.SumDeltaNAfter,
            ComputedAt = DateTimeOffset.UtcNow,
        });

        // Update point E/N from computed coordinate rows
        foreach (var row in result.CoordinateRows)
        {
            var pt = job.Points.FirstOrDefault(p =>
                (p.Label ?? p.PointNumber.ToString()) == row.PointLabel);
            if (pt != null)
            {
                pt.Easting = (decimal)row.Easting;
                pt.Northing = (decimal)row.Northing;
            }
        }

        // Advance status to Processing if still at Fieldwork
        if (job.Status == SurveyStatus.Fieldwork)
            job.Status = SurveyStatus.Processing;

        await _db.SaveChangesAsync(ct);
        return result;
    }

    // ── Update status ─────────────────────────────────────────────────────────
    public async Task<bool> UpdateStatusAsync(Guid jobId, string status, CancellationToken ct)
    {
        var job = await _db.Set<SurveyJob>().FindAsync([jobId], ct);
        if (job is null) return false;
        if (!Enum.TryParse<SurveyStatus>(status, true, out var s)) return false;
        job.Status = s;
        if (s == SurveyStatus.Complete) job.CompletedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    // ── PDF Report ────────────────────────────────────────────────────────────
    public async Task<byte[]> GenerateReportPdfAsync(Guid jobId, CancellationToken ct)
    {
        var detail = await GetAsync(jobId, ct);
        var html = BuildReportHtml(detail);
        // Return HTML bytes — in production swap for a headless PDF library
        return Encoding.UTF8.GetBytes(html);
    }

    public async Task<byte[]> GeneratePlanPdfAsync(Guid jobId, CancellationToken ct)
    {
        var detail = await GetAsync(jobId, ct);
        var html = BuildSurveyPlanHtml(detail);
        return Encoding.UTF8.GetBytes(html);
    }

    // ── HTML report builder ───────────────────────────────────────────────────
    private static string BuildReportHtml(SurveyJobDetailDto d)
    {
        var c = d.Computation;
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang='en'><head><meta charset='UTF-8'>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{font-family:Arial,sans-serif;font-size:11pt;margin:40px;color:#111}");
        sb.AppendLine("h1{font-size:14pt;text-align:center;text-transform:uppercase;border-bottom:2px solid #000;padding-bottom:8px}");
        sb.AppendLine("h2{font-size:12pt;margin-top:20px;border-bottom:1px solid #666}");
        sb.AppendLine("table{width:100%;border-collapse:collapse;margin-top:8px;font-size:10pt}");
        sb.AppendLine("th{background:#333;color:#fff;padding:5px 8px;text-align:left}");
        sb.AppendLine("td{padding:4px 8px;border-bottom:1px solid #ccc}");
        sb.AppendLine("tr:nth-child(even) td{background:#f5f5f5}");
        sb.AppendLine(".sig-block{margin-top:60px;border-top:1px solid #000;width:280px;padding-top:8px;font-size:10pt}");
        sb.AppendLine(".two-col{display:grid;grid-template-columns:1fr 1fr;gap:20px}");
        sb.AppendLine(".info-row{margin:4px 0;font-size:10pt}");
        sb.AppendLine(".info-row b{display:inline-block;min-width:160px}");
        sb.AppendLine("@media print{.no-print{display:none}}");
        sb.AppendLine("</style></head><body>");

        // Title
        sb.AppendLine($"<h1>Technical Survey Report</h1>");
        sb.AppendLine($"<h2 style='text-align:center;border:none;margin-top:0'>{d.Job.Title}</h2>");

        // Job info
        sb.AppendLine("<h2>Survey Information</h2><div class='two-col'><div>");
        Info(sb, "Survey type", d.Job.SurveyType);
        Info(sb, "Status", d.Job.Status);
        Info(sb, "Field date", d.Job.FieldDate ?? "—");
        Info(sb, "Datum", d.Job.Datum);
        Info(sb, "Equipment", d.Job.EquipmentUsed ?? "—");
        Info(sb, "Weather", d.Job.WeatherConditions ?? "—");
        sb.AppendLine("</div><div>");
        Info(sb, "Farm / Property", d.Job.FarmName ?? "—");
        Info(sb, "State", d.Job.FarmState ?? "—");
        Info(sb, "LGA", d.Job.FarmLga ?? "—");
        Info(sb, "Nearest landmark", d.Job.NearestLandmark ?? "—");
        Info(sb, "Client", d.Job.ClientName ?? "—");
        Info(sb, "Surveyed by", d.Job.AgentName);
        sb.AppendLine("</div></div>");

        // Computation results
        if (c != null)
        {
            sb.AppendLine("<h2>Computation Results</h2><div class='two-col'><div>");
            Info(sb, "Total perimeter", $"{c.TotalPerimeterM:F3} m");
            Info(sb, "Area (m²)", $"{c.AreaSqm:F4} m²");
            Info(sb, "Area (hectares)", $"{c.AreaHectares:F6} ha");
            Info(sb, "Area (acres)", $"{c.AreaAcres:F6} ac");
            sb.AppendLine("</div><div>");
            Info(sb, "Linear misclosure", $"{c.LinearMisclosureM:F4} m");
            Info(sb, "Relative precision", c.RelativePrecision ?? "—");
            Info(sb, "Adjustment method", c.AdjustmentMethod);
            Info(sb, "ΣΔE (before adj.)", $"{c.SumDeltaEBefore:F6}");
            Info(sb, "ΣΔN (before adj.)", $"{c.SumDeltaNBefore:F6}");
            Info(sb, "ΣΔE (after adj.)", $"{c.SumDeltaEAfter:F8}");
            Info(sb, "ΣΔN (after adj.)", $"{c.SumDeltaNAfter:F8}");
            sb.AppendLine("</div></div>");
        }

        // Coordinate schedule
        if (d.Points.Count > 0)
        {
            sb.AppendLine("<h2>Coordinate Schedule</h2>");
            sb.AppendLine("<table><thead><tr><th>Pt</th><th>Easting (m)</th><th>Northing (m)</th><th>Latitude</th><th>Longitude</th><th>Elev. (m)</th></tr></thead><tbody>");
            foreach (var p in d.Points)
            {
                sb.AppendLine($"<tr><td>{p.Label ?? p.PointNumber.ToString()}</td><td>{p.Easting:F3}</td><td>{p.Northing:F3}</td><td>{p.Latitude:F8}</td><td>{p.Longitude:F8}</td><td>{p.Elevation?.ToString("F3") ?? "—"}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");
        }

        // Traverse computation table
        if (d.Legs.Count > 0)
        {
            sb.AppendLine("<h2>Traverse Computation</h2>");
            sb.AppendLine("<table><thead><tr><th>From</th><th>To</th><th>Bearing (°)</th><th>Dist (m)</th><th>ΔE</th><th>ΔN</th><th>Corr E</th><th>Corr N</th><th>Adj ΔE</th><th>Adj ΔN</th></tr></thead><tbody>");
            foreach (var l in d.Legs)
            {
                sb.AppendLine($"<tr><td>{l.FromPoint}</td><td>{l.ToPoint}</td><td>{l.ObservedBearing:F4}</td><td>{l.ObservedDistance:F3}</td><td>{l.DeltaE:F4}</td><td>{l.DeltaN:F4}</td><td>{l.CorrectionE:F6}</td><td>{l.CorrectionN:F6}</td><td>{l.CorrectedDeltaE:F4}</td><td>{l.CorrectedDeltaN:F4}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");
        }

        // Tree schedule
        if (d.Trees.Count > 0)
        {
            sb.AppendLine("<h2>Tree Schedule</h2>");
            sb.AppendLine("<table><thead><tr><th>Tree#</th><th>Species</th><th>DBH (cm)</th><th>Height (m)</th><th>Canopy (m)</th><th>Condition</th><th>Easting</th><th>Northing</th></tr></thead><tbody>");
            foreach (var t in d.Trees)
            {
                sb.AppendLine($"<tr><td>{t.TreeNumber}</td><td>{t.Species ?? "—"}</td><td>{t.DiameterCm?.ToString("F1") ?? "—"}</td><td>{t.HeightM?.ToString("F1") ?? "—"}</td><td>{t.CanopySpreadM?.ToString("F1") ?? "—"}</td><td>{t.Condition}</td><td>{t.Easting:F3}</td><td>{t.Northing:F3}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");
        }

        // Benchmarks
        if (d.Benchmarks.Count > 0)
        {
            sb.AppendLine("<h2>Benchmarks & Reference Marks</h2>");
            sb.AppendLine("<table><thead><tr><th>Label</th><th>Type</th><th>Description</th><th>Elevation (m)</th><th>Found/Set</th></tr></thead><tbody>");
            foreach (var b in d.Benchmarks)
            {
                sb.AppendLine($"<tr><td>{b.Label}</td><td>{b.MarkType}</td><td>{b.Description ?? "—"}</td><td>{b.Elevation?.ToString("F3") ?? "—"}</td><td>{b.FoundSet}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");
        }

        // Methodology
        sb.AppendLine("<h2>Methodology</h2>");
        sb.AppendLine("<p>GPS traverse survey conducted using " + (d.Job.EquipmentUsed ?? "field GPS equipment") + ". " +
                      "Coordinates recorded in WGS84 datum. Boundary points captured by direct GPS observation. " +
                      "Traverse computation performed using the Bowditch (Compass Rule) adjustment method. " +
                      "Area computed using the coordinate (Shoelace) formula.</p>");
        sb.AppendLine("<p><b>Note:</b> This document is an assistive survey record. It does not constitute a legal Certificate of Survey. " +
                      "The signature block below must be completed by a licensed surveyor before this document has legal standing.</p>");

        // Signature block (BLANK — for manual completion)
        sb.AppendLine("<h2>Certification</h2>");
        sb.AppendLine("<div style='display:flex;gap:60px;margin-top:20px'>");
        sb.AppendLine("<div class='sig-block'>Licensed Surveyor<br><br><br>Name: ____________________________<br><br>Reg. No.: _________________________<br><br>Date: ____________________________<br><br>Stamp: □</div>");
        sb.AppendLine("<div class='sig-block'>Client / Owner<br><br><br>Name: ____________________________<br><br>Signature: ________________________<br><br>Date: ____________________________</div>");
        sb.AppendLine("</div>");

        sb.AppendLine($"<p style='margin-top:40px;font-size:9pt;color:#666'>Generated by AgroVest Africa Survey Module · {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC · For assistive purposes only</p>");
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    private static void Info(StringBuilder sb, string label, string value)
        => sb.AppendLine($"<div class='info-row'><b>{label}:</b> {value}</div>");

    // ── Survey Plan HTML ──────────────────────────────────────────────────────
    private static string BuildSurveyPlanHtml(SurveyJobDetailDto d)
    {
        var pts = d.Points.OrderBy(p => p.PointNumber).ToList();

        // Compute bounding box for SVG scaling
        double minE = pts.Count > 0 ? pts.Min(p => p.Easting ?? 0) : 0;
        double maxE = pts.Count > 0 ? pts.Max(p => p.Easting ?? 0) : 100;
        double minN = pts.Count > 0 ? pts.Min(p => p.Northing ?? 0) : 0;
        double maxN = pts.Count > 0 ? pts.Max(p => p.Northing ?? 0) : 100;

        double rangeE = Math.Max(maxE - minE, 1);
        double rangeN = Math.Max(maxN - minN, 1);
        double scale = 400.0 / Math.Max(rangeE, rangeN);
        double padX = 60, padY = 60;

        double ToSvgX(double e) => padX + (e - minE) * scale;
        double ToSvgY(double n) => padY + (maxN - n) * scale; // flip Y

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang='en'><head><meta charset='UTF-8'>");
        sb.AppendLine("<style>body{font-family:Arial,sans-serif;margin:20px} svg{border:1px solid #999;background:#fff}</style></head><body>");
        sb.AppendLine($"<h2 style='text-align:center;font-size:13pt'>BOUNDARY SURVEY PLAN</h2>");
        sb.AppendLine($"<p style='text-align:center;font-size:10pt'>{d.Job.Title}</p>");
        sb.AppendLine($"<p style='text-align:center;font-size:9pt'>{d.Job.FarmName} · {d.Job.FarmState}, Nigeria · Datum: {d.Job.Datum}</p>");

        double svgW = padX * 2 + 400 + 120; // extra right for labels
        double svgH = padY * 2 + 400 + 80;

        sb.AppendLine($"<svg width='{svgW}' height='{svgH}' xmlns='http://www.w3.org/2000/svg'>");

        // Grid lines (light)
        for (int i = 0; i <= 4; i++)
        {
            double gx = padX + i * 100;
            double gy = padY + i * 100;
            sb.AppendLine($"<line x1='{gx}' y1='{padY}' x2='{gx}' y2='{padY + 400}' stroke='#ddd' stroke-width='0.5' stroke-dasharray='4 4'/>");
            sb.AppendLine($"<line x1='{padX}' y1='{gy}' x2='{padX + 400}' y2='{gy}' stroke='#ddd' stroke-width='0.5' stroke-dasharray='4 4'/>");
        }

        // Boundary polygon
        if (pts.Count >= 3)
        {
            string polyPts = string.Join(" ", pts.Select(p =>
                $"{ToSvgX(p.Easting ?? 0):F1},{ToSvgY(p.Northing ?? 0):F1}"));
            sb.AppendLine($"<polygon points='{polyPts}' fill='#EAF3DE' fill-opacity='0.6' stroke='#000' stroke-width='1.5'/>");

            // Boundary lines with bearing labels
            for (int i = 0; i < pts.Count; i++)
            {
                var p1 = pts[i];
                var p2 = pts[(i + 1) % pts.Count];
                var leg = d.Legs.FirstOrDefault(l => l.FromPoint == p1.PointNumber && l.ToPoint == p2.PointNumber);
                double x1 = ToSvgX(p1.Easting ?? 0), y1 = ToSvgY(p1.Northing ?? 0);
                double x2 = ToSvgX(p2.Easting ?? 0), y2 = ToSvgY(p2.Northing ?? 0);
                double mx = (x1 + x2) / 2, my = (y1 + y2) / 2;
                if (leg != null && leg.ObservedBearing.HasValue && leg.ObservedDistance.HasValue)
                {
                    string rb = SurveyComputationService.ToReducedBearing(leg.ObservedBearing.Value);
                    sb.AppendLine($"<text x='{mx:F0}' y='{my - 4:F0}' font-size='8' text-anchor='middle' fill='#333'>{rb}</text>");
                    sb.AppendLine($"<text x='{mx:F0}' y='{my + 8:F0}' font-size='7' text-anchor='middle' fill='#666'>{leg.ObservedDistance:F2}m</text>");
                }
            }

            // Point labels
            foreach (var p in pts)
            {
                double x = ToSvgX(p.Easting ?? 0), y = ToSvgY(p.Northing ?? 0);
                sb.AppendLine($"<circle cx='{x:F1}' cy='{y:F1}' r='4' fill='#000'/>");
                sb.AppendLine($"<text x='{x + 6:F0}' y='{y - 4:F0}' font-size='9' font-weight='bold' fill='#000'>{p.Label ?? p.PointNumber.ToString()}</text>");
            }
        }

        // Trees
        foreach (var t in d.Trees)
        {
            if (t.Easting == null) continue;
            double tx = ToSvgX(t.Easting ?? 0), ty = ToSvgY(t.Northing ?? 0);
            sb.AppendLine($"<circle cx='{tx:F1}' cy='{ty:F1}' r='5' fill='#27500A' fill-opacity='0.7' stroke='#173404' stroke-width='0.5'/>");
            sb.AppendLine($"<text x='{tx + 7:F0}' y='{ty + 3:F0}' font-size='7' fill='#173404'>T{t.TreeNumber}</text>");
        }

        // Benchmarks
        foreach (var b in d.Benchmarks)
        {
            if (b.Easting == null) continue;
            double bx = ToSvgX(b.Easting ?? 0), by = ToSvgY(b.Northing ?? 0);
            sb.AppendLine($"<rect x='{bx - 4:F0}' y='{by - 4:F0}' width='8' height='8' fill='none' stroke='#000' stroke-width='1.5'/>");
            sb.AppendLine($"<text x='{bx + 8:F0}' y='{by + 3:F0}' font-size='8' font-weight='bold' fill='#000'>{b.Label}</text>");
            if (b.Elevation.HasValue)
                sb.AppendLine($"<text x='{bx + 8:F0}' y='{by + 13:F0}' font-size='7' fill='#555'>Elev={b.Elevation:F2}m</text>");
        }

        // North arrow
        double nx = padX + 420, ny = padY + 20;
        sb.AppendLine($"<polygon points='{nx},{ny} {nx - 5},{ny + 25} {nx},{ny + 20} {nx + 5},{ny + 25}' fill='#000'/>");
        sb.AppendLine($"<text x='{nx}' y='{ny - 5}' font-size='10' font-weight='bold' text-anchor='middle' fill='#000'>N</text>");

        // Scale bar
        double sbx = padX + 10, sby = padY + 415;
        double barLen = scale * 10; // 10m in SVG units
        sb.AppendLine($"<line x1='{sbx}' y1='{sby}' x2='{sbx + barLen:F0}' y2='{sby}' stroke='#000' stroke-width='2'/>");
        sb.AppendLine($"<line x1='{sbx}' y1='{sby - 3}' x2='{sbx}' y2='{sby + 3}' stroke='#000' stroke-width='1'/>");
        sb.AppendLine($"<line x1='{sbx + barLen:F0}' y1='{sby - 3}' x2='{sbx + barLen:F0}' y2='{sby + 3}' stroke='#000' stroke-width='1'/>");
        sb.AppendLine($"<text x='{sbx + barLen / 2:F0}' y='{sby + 12}' font-size='8' text-anchor='middle' fill='#000'>10 m</text>");

        // Area & precision box (bottom right)
        if (d.Computation != null)
        {
            double bkx = padX + 230, bky = padY + 408;
            sb.AppendLine($"<rect x='{bkx}' y='{bky}' width='230' height='48' fill='#fff' stroke='#000' stroke-width='0.5'/>");
            sb.AppendLine($"<text x='{bkx + 5}' y='{bky + 13}' font-size='8' fill='#000'>Area: {d.Computation.AreaHectares:F4} ha ({d.Computation.AreaSqm:F1} m²)</text>");
            sb.AppendLine($"<text x='{bkx + 5}' y='{bky + 25}' font-size='8' fill='#000'>Perimeter: {d.Computation.TotalPerimeterM:F2} m</text>");
            sb.AppendLine($"<text x='{bkx + 5}' y='{bky + 37}' font-size='8' fill='#000'>Closure: {d.Computation.RelativePrecision} · {d.Computation.AdjustmentMethod}</text>");
        }

        // Title block (bottom)
        double tbY = svgH - 72;
        sb.AppendLine($"<rect x='0' y='{tbY}' width='{svgW}' height='72' fill='#f0f0f0' stroke='#999' stroke-width='0.5'/>");
        sb.AppendLine($"<text x='10' y='{tbY + 14}' font-size='9' font-weight='bold' fill='#000'>{d.Job.Title?.ToUpperInvariant()}</text>");
        sb.AppendLine($"<text x='10' y='{tbY + 26}' font-size='8' fill='#333'>Date: {d.Job.FieldDate ?? "—"}   Datum: {d.Job.Datum}   Agent: {d.Job.AgentName}</text>");
        sb.AppendLine($"<text x='10' y='{tbY + 38}' font-size='8' fill='#333'>Location: {d.Job.FarmName}, {d.Job.FarmLga}, {d.Job.FarmState}, Nigeria</text>");
        sb.AppendLine($"<rect x='{svgW - 220}' y='{tbY + 4}' width='210' height='60' fill='#fff' stroke='#000' stroke-width='0.5'/>");
        sb.AppendLine($"<text x='{svgW - 215}' y='{tbY + 18}' font-size='8' font-weight='bold' fill='#000'>PRELIMINARY — NOT FOR LEGAL USE</text>");
        sb.AppendLine($"<text x='{svgW - 215}' y='{tbY + 30}' font-size='8' fill='#000'>Surveyor: ________________________</text>");
        sb.AppendLine($"<text x='{svgW - 215}' y='{tbY + 42}' font-size='8' fill='#000'>Reg. No.: ________________________</text>");
        sb.AppendLine($"<text x='{svgW - 215}' y='{tbY + 54}' font-size='8' fill='#000'>Date: ____________________________</text>");

        // Legend
        sb.AppendLine($"<rect x='{padX + 412}' y='{padY + 50}' width='100' height='85' fill='#fff' stroke='#999' stroke-width='0.5'/>");
        sb.AppendLine($"<text x='{padX + 417}' y='{padY + 63}' font-size='8' font-weight='bold' fill='#000'>LEGEND</text>");
        sb.AppendLine($"<circle cx='{padX + 420}' cy='{padY + 76}' r='4' fill='#27500A' fill-opacity='0.7'/><text x='{padX + 428}' y='{padY + 80}' font-size='7' fill='#000'>Tree</text>");
        sb.AppendLine($"<rect x='{padX + 416}' y='{padY + 87}' width='8' height='8' fill='none' stroke='#000' stroke-width='1.5'/><text x='{padX + 428}' y='{padY + 95}' font-size='7' fill='#000'>Benchmark</text>");
        sb.AppendLine($"<circle cx='{padX + 420}' cy='{padY + 107}' r='4' fill='#000'/><text x='{padX + 428}' y='{padY + 111}' font-size='7' fill='#000'>Boundary pt</text>");
        sb.AppendLine($"<polygon points='{padX + 416},{padY + 118} {padX + 424},{padY + 118} {padX + 420},{padY + 128}' fill='#EAF3DE' stroke='#000' stroke-width='1'/><text x='{padX + 428}' y='{padY + 126}' font-size='7' fill='#000'>Boundary</text>");

        sb.AppendLine("</svg>");
        sb.AppendLine($"<p style='font-size:8pt;color:#666;margin-top:8px'>AgroVest Africa Survey Module · Generated {DateTime.UtcNow:yyyy-MM-dd} · PRELIMINARY — Not valid for legal purposes until signed by a licensed surveyor</p>");
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    // ── Mapping helpers ───────────────────────────────────────────────────────
    private static SurveyJobDto ToDto(SurveyJob j) => new(
        j.Id, j.FarmId, j.Farm?.Name, j.Farm?.State, j.Farm?.Lga,
        j.AgentId, j.Agent?.FullName ?? "—",
        j.Title, j.SurveyType.ToString(), j.Status.ToString(), j.Datum,
        j.ClientName, j.NearestLandmark, j.EquipmentUsed, j.WeatherConditions,
        j.Description, j.FieldDate?.ToString("yyyy-MM-dd"),
        j.IsClosedTraverse,
        j.Points.Count, j.Trees.Count,
        j.CreatedAt.ToString("O"),
        j.CompletedAt?.ToString("O"));

    private static SurveyPointDto ToPointDto(SurveyPoint p) => new(
        p.Id, p.PointNumber, p.Label,
        (double)p.Latitude, (double)p.Longitude,
        p.Easting is null ? null : (double?)p.Easting,
        p.Northing is null ? null : (double?)p.Northing,
        p.Elevation is null ? null : (double?)p.Elevation,
        p.GpsAccuracyM is null ? null : (double?)p.GpsAccuracyM,
        p.NumReadings, p.Notes, p.CapturedAt.ToString("O"));

    private static SurveyLegDto ToLegDto(SurveyLeg l) => new(
        l.Id, l.FromPoint, l.ToPoint,
        l.ObservedBearing is null ? null : (double?)l.ObservedBearing,
        l.ObservedDistance is null ? null : (double?)l.ObservedDistance,
        l.DeltaE is null ? null : (double?)l.DeltaE,
        l.DeltaN is null ? null : (double?)l.DeltaN,
        l.CorrectedDeltaE is null ? null : (double?)l.CorrectedDeltaE,
        l.CorrectedDeltaN is null ? null : (double?)l.CorrectedDeltaN,
        l.CorrectionE is null ? null : (double?)l.CorrectionE,
        l.CorrectionN is null ? null : (double?)l.CorrectionN);

    private static SurveyComputationDto ToComputationDto(SurveyComputation c) => new(
        c.Id,
        c.TotalPerimeterM is null ? null : (double?)c.TotalPerimeterM,
        c.AreaSqm is null ? null : (double?)c.AreaSqm,
        c.AreaHectares is null ? null : (double?)c.AreaHectares,
        c.AreaAcres is null ? null : (double?)c.AreaAcres,
        c.AngularMisclosure is null ? null : (double?)c.AngularMisclosure,
        c.LinearMisclosureM is null ? null : (double?)c.LinearMisclosureM,
        c.RelativePrecision, c.AdjustmentMethod.ToString(),
        c.SumDeltaEBefore is null ? null : (double?)c.SumDeltaEBefore,
        c.SumDeltaNBefore is null ? null : (double?)c.SumDeltaNBefore,
        c.SumDeltaEAfter is null ? null : (double?)c.SumDeltaEAfter,
        c.SumDeltaNAfter is null ? null : (double?)c.SumDeltaNAfter,
        c.ComputedAt.ToString("O"));

    private static SurveyTreeDto ToTreeDto(SurveyTree t) => new(
        t.Id, t.TreeNumber, t.Species,
        t.DiameterCm is null ? null : (double?)t.DiameterCm,
        t.HeightM is null ? null : (double?)t.HeightM,
        t.CanopySpreadM is null ? null : (double?)t.CanopySpreadM,
        t.Condition.ToString(), (double)t.Latitude, (double)t.Longitude,
        t.Easting is null ? null : (double?)t.Easting,
        t.Northing is null ? null : (double?)t.Northing,
        t.Notes);

    private static SurveyBenchmarkDto ToBenchmarkDto(SurveyBenchmark b) => new(
        b.Id, b.Label, b.Description, b.MarkType.ToString(),
        b.Latitude is null ? null : (double?)b.Latitude,
        b.Longitude is null ? null : (double?)b.Longitude,
        b.Easting is null ? null : (double?)b.Easting,
        b.Northing is null ? null : (double?)b.Northing,
        b.Elevation is null ? null : (double?)b.Elevation,
        b.FoundSet);
}