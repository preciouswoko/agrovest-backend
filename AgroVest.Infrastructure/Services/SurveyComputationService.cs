using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;

namespace AgroVest.Infrastructure.Services;

/// <summary>
/// Survey Computation Engine
///
/// Implements the full traverse computation workflow:
///   1. Convert GPS lat/lon → local Easting/Northing (simple TM projection)
///   2. Compute ΔE = D·sin(θ)  and  ΔN = D·cos(θ) per leg
///   3. Check closure: ΣΔE ≈ 0 and ΣΔN ≈ 0
///   4. Apply Bowditch (Compass Rule) adjustment proportional to leg length
///   5. Accumulate adjusted coordinates from origin point
///   6. Compute area via Shoelace (coordinate) formula
///   7. Compute relative precision ratio
/// </summary>
public interface ISurveyComputationService
{
    ComputationResultDto Compute(
        List<SurveyPoint> points,
        List<SurveyLeg> legs,
        bool isClosedTraverse,
        decimal originEasting = 500m,
        decimal originNorthing = 500m);
}

public class SurveyComputationService : ISurveyComputationService
{
    private const double EARTH_RADIUS_M = 6_371_000.0;
    private const double SQM_TO_HECTARES = 0.0001;
    private const double SQM_TO_ACRES = 0.000247105;

    public ComputationResultDto Compute(
        List<SurveyPoint> points,
        List<SurveyLeg> legs,
        bool isClosedTraverse,
        decimal originEasting = 500m,
        decimal originNorthing = 500m)
    {
        if (points.Count < 3)
            throw new InvalidOperationException("At least 3 boundary points are required for area computation.");

        // ── 1. Sort points and legs in order ──────────────────────────────────
        var sortedPoints = points.OrderBy(p => p.PointNumber).ToList();
        var sortedLegs = legs.OrderBy(l => l.FromPoint).ToList();

        // ── 2. Convert GPS → local E/N using first point as origin ───────────
        var originLat = (double)sortedPoints[0].Latitude;
        var originLon = (double)sortedPoints[0].Longitude;

        var localEN = sortedPoints.Select(p =>
            LatLonToEN((double)p.Latitude, (double)p.Longitude, originLat, originLon,
                       (double)originEasting, (double)originNorthing))
            .ToList();

        // ── 3. Compute ΔE and ΔN from observed bearings and distances ────────
        var legRows = new List<LegComputationRow>();
        double sumDE_raw = 0, sumDN_raw = 0, totalDist = 0;

        var computedLegs = new List<(double dE, double dN, double dist, SurveyLeg leg)>();

        foreach (var leg in sortedLegs)
        {
            if (leg.ObservedBearing == null || leg.ObservedDistance == null) continue;

            double bearing = (double)leg.ObservedBearing;
            double distance = (double)leg.ObservedDistance;
            var (dE, dN) = ComputeDeltas(bearing, distance);

            sumDE_raw += dE;
            sumDN_raw += dN;
            totalDist += distance;
            computedLegs.Add((dE, dN, distance, leg));
        }

        // ── 4. Bowditch (Compass Rule) adjustment ─────────────────────────────
        double sumDE_adj = 0, sumDN_adj = 0;
        var adjustedLegs = new List<(double corrDE, double corrDN, SurveyLeg leg)>();

        foreach (var (dE, dN, dist, leg) in computedLegs)
        {
            double corrDE = totalDist > 0 ? dE - (sumDE_raw * dist / totalDist) : dE;
            double corrDN = totalDist > 0 ? dN - (sumDN_raw * dist / totalDist) : dN;
            sumDE_adj += corrDE;
            sumDN_adj += corrDN;
            adjustedLegs.Add((corrDE, corrDN, leg));
        }

        // ── 5. Accumulate coordinates from origin ─────────────────────────────
        var coords = new List<(double E, double N, SurveyPoint pt)>();
        double curE = (double)originEasting;
        double curN = (double)originNorthing;
        coords.Add((curE, curN, sortedPoints[0]));

        for (int i = 0; i < adjustedLegs.Count; i++)
        {
            curE += adjustedLegs[i].corrDE;
            curN += adjustedLegs[i].corrDN;
            int toIdx = i + 1;
            if (toIdx < sortedPoints.Count)
                coords.Add((curE, curN, sortedPoints[toIdx]));
        }

        // ── 6. Build leg rows for output table ────────────────────────────────
        for (int i = 0; i < computedLegs.Count; i++)
        {
            var (dE, dN, dist, leg) = computedLegs[i];
            var adjLeg = adjustedLegs[i];
            double corrDE = adjLeg.corrDE;
            double corrDN = adjLeg.corrDN;
            double corrE = totalDist > 0 ? -(sumDE_raw * dist / totalDist) : 0;
            double corrN = totalDist > 0 ? -(sumDN_raw * dist / totalDist) : 0;
            var fromPt = sortedPoints.FirstOrDefault(p => p.PointNumber == leg.FromPoint);
            var toPt = sortedPoints.FirstOrDefault(p => p.PointNumber == leg.ToPoint);
            legRows.Add(new LegComputationRow(
                fromPt?.Label ?? leg.FromPoint.ToString(),
                toPt?.Label ?? leg.ToPoint.ToString(),
                (double)leg.ObservedBearing!,
                (double)leg.ObservedDistance!,
                dE, dN, corrE, corrN, corrDE, corrDN));
        }

        // ── 7. Build coordinate rows ──────────────────────────────────────────
        // Use GPS-derived E/N if we have enough legs, else fall back to localEN
        var coordRows = sortedPoints.Select((pt, i) => {
            double e = i < coords.Count ? coords[i].E : localEN[i].E;
            double n = i < coords.Count ? coords[i].N : localEN[i].N;
            return new PointCoordinateRow(
                pt.Label ?? pt.PointNumber.ToString(),
                Math.Round(e, 3), Math.Round(n, 3),
                (double)pt.Latitude, (double)pt.Longitude);
        }).ToList();

        // ── 8. Shoelace area formula ──────────────────────────────────────────
        var enList = coordRows.Select(r => (r.Easting, r.Northing)).ToList();
        double areaSqm = ComputeAreaSqm(enList);

        // ── 9. Perimeter ──────────────────────────────────────────────────────
        double perimeter = sortedLegs
            .Where(l => l.ObservedDistance.HasValue)
            .Sum(l => (double)l.ObservedDistance!);

        // ── 10. Linear misclosure ─────────────────────────────────────────────
        double linearMisclosure = Math.Sqrt(sumDE_raw * sumDE_raw + sumDN_raw * sumDN_raw);

        // ── 11. Relative precision ────────────────────────────────────────────
        string precision = linearMisclosure > 0.0001 && perimeter > 0
            ? $"1:{(int)Math.Round(perimeter / linearMisclosure)}"
            : "1:∞ (perfect)";

        return new ComputationResultDto(
            TotalPerimeterM: Math.Round(perimeter, 3),
            AreaSqm: Math.Round(areaSqm, 4),
            AreaHectares: Math.Round(areaSqm * SQM_TO_HECTARES, 6),
            AreaAcres: Math.Round(areaSqm * SQM_TO_ACRES, 6),
            LinearMisclosureM: Math.Round(linearMisclosure, 4),
            RelativePrecision: precision,
            SumDeltaEBefore: Math.Round(sumDE_raw, 6),
            SumDeltaNBefore: Math.Round(sumDN_raw, 6),
            SumDeltaEAfter: Math.Round(sumDE_adj, 8),
            SumDeltaNAfter: Math.Round(sumDN_adj, 8),
            AdjustmentMethod: "Bowditch (Compass Rule)",
            LegRows: legRows,
            CoordinateRows: coordRows);
    }

    // ── Maths helpers ─────────────────────────────────────────────────────────

    /// <summary>ΔE = D·sin(θ),  ΔN = D·cos(θ)  where θ is WCB in decimal degrees</summary>
    private static (double dE, double dN) ComputeDeltas(double bearingDeg, double distanceM)
    {
        double rad = bearingDeg * Math.PI / 180.0;
        return (distanceM * Math.Sin(rad), distanceM * Math.Cos(rad));
    }

    /// <summary>Shoelace (Gauss's area) formula — works for any polygon</summary>
    private static double ComputeAreaSqm(List<(double E, double N)> pts)
    {
        int n = pts.Count;
        double area = 0;
        for (int i = 0; i < n; i++)
        {
            var (e1, n1) = pts[i];
            var (e2, n2) = pts[(i + 1) % n];
            area += (e1 * n2) - (e2 * n1);
        }
        return Math.Abs(area) / 2.0;
    }

    /// <summary>
    /// Simple Transverse Mercator approximation:
    /// Convert WGS84 lat/lon to local grid Easting/Northing
    /// using the first survey point as the false origin.
    /// Accuracy: sub-metre for areas under ~50 km².
    /// </summary>
    private static (double E, double N) LatLonToEN(
        double lat, double lon,
        double originLat, double originLon,
        double falseEasting, double falseNorthing)
    {
        double dLat = (lat - originLat) * Math.PI / 180.0;
        double dLon = (lon - originLon) * Math.PI / 180.0;
        double N = EARTH_RADIUS_M * dLat;
        double E = EARTH_RADIUS_M * Math.Cos(originLat * Math.PI / 180.0) * dLon;
        return (E + falseEasting, N + falseNorthing);
    }

    /// <summary>WCB decimal degrees → reduced bearing string e.g. "N 45°30' E"</summary>
    public static string ToReducedBearing(double wcb)
    {
        wcb = ((wcb % 360) + 360) % 360;
        string quad;
        double rb;
        if (wcb <= 90) { quad = "NE"; rb = wcb; }
        else if (wcb <= 180) { quad = "SE"; rb = 180 - wcb; }
        else if (wcb <= 270) { quad = "SW"; rb = wcb - 180; }
        else { quad = "NW"; rb = 360 - wcb; }
        int deg = (int)rb;
        double min = (rb - deg) * 60;
        return $"{quad[0]} {deg}°{min:0.0}' {quad[1]}";
    }

    /// <summary>Format decimal degrees as DMS string</summary>
    public static string ToDMS(double dd, bool isLat)
    {
        string dir = isLat ? (dd >= 0 ? "N" : "S") : (dd >= 0 ? "E" : "W");
        dd = Math.Abs(dd);
        int d = (int)dd;
        int m = (int)((dd - d) * 60);
        double s = ((dd - d) * 60 - m) * 60;
        return $"{d}°{m}'{s:0.00}\"{dir}";
    }
}