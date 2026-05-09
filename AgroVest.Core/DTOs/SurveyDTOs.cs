namespace AgroVest.Core.DTOs;

// ── Create / Update ──────────────────────────────────────────────────────────
public record CreateSurveyJobRequest(
    Guid? FarmId,
    string Title,
    string SurveyType,
    string? ClientName,
    string? NearestLandmark,
    string? EquipmentUsed,
    string? WeatherConditions,
    string? Description,
    string? FieldDate,
    bool IsClosedTraverse = true,
    string Datum = "WGS84"
);

public record AddSurveyPointRequest(
    int PointNumber,
    string? Label,
    double Latitude,
    double Longitude,
    double? Elevation,
    double? GpsAccuracyM,
    int NumReadings = 1,
    string? Notes = null
);

public record AddSurveyLegRequest(
    int FromPoint,
    int ToPoint,
    double ObservedBearing,
    double ObservedDistance
);

public record AddTreeRequest(
    int TreeNumber,
    double Latitude,
    double Longitude,
    string? Species,
    double? DiameterCm,
    double? HeightM,
    double? CanopySpreadM,
    string Condition = "Good",
    string? Notes = null
);

public record AddBenchmarkRequest(
    string Label,
    string Description,
    string MarkType,
    double? Latitude,
    double? Longitude,
    double? Elevation,
    string FoundSet = "Found"
);

public record UpdateSurveyStatusRequest(string Status);

// ── Response DTOs ────────────────────────────────────────────────────────────
public record SurveyJobDto(
    Guid Id,
    Guid? FarmId,
    string? FarmName,
    string? FarmState,
    string? FarmLga,
    Guid AgentId,
    string AgentName,
    string Title,
    string SurveyType,
    string Status,
    string Datum,
    string? ClientName,
    string? NearestLandmark,
    string? EquipmentUsed,
    string? WeatherConditions,
    string? Description,
    string? FieldDate,
    bool IsClosedTraverse,
    int PointCount,
    int TreeCount,
    string CreatedAt,
    string? CompletedAt
);

public record SurveyJobDetailDto(
    SurveyJobDto Job,
    List<SurveyPointDto> Points,
    List<SurveyLegDto> Legs,
    SurveyComputationDto? Computation,
    List<SurveyTreeDto> Trees,
    List<SurveyBenchmarkDto> Benchmarks
);

public record SurveyPointDto(
    Guid Id,
    int PointNumber,
    string? Label,
    double Latitude,
    double Longitude,
    double? Easting,
    double? Northing,
    double? Elevation,
    double? GpsAccuracyM,
    int NumReadings,
    string? Notes,
    string CapturedAt
);

public record SurveyLegDto(
    Guid Id,
    int FromPoint,
    int ToPoint,
    double? ObservedBearing,
    double? ObservedDistance,
    double? DeltaE,
    double? DeltaN,
    double? CorrectedDeltaE,
    double? CorrectedDeltaN,
    double? CorrectionE,
    double? CorrectionN
);

public record SurveyComputationDto(
    Guid Id,
    double? TotalPerimeterM,
    double? AreaSqm,
    double? AreaHectares,
    double? AreaAcres,
    double? AngularMisclosure,
    double? LinearMisclosureM,
    string? RelativePrecision,
    string AdjustmentMethod,
    double? SumDeltaEBefore,
    double? SumDeltaNBefore,
    double? SumDeltaEAfter,
    double? SumDeltaNAfter,
    string ComputedAt
);

public record SurveyTreeDto(
    Guid Id,
    int TreeNumber,
    string? Species,
    double? DiameterCm,
    double? HeightM,
    double? CanopySpreadM,
    string Condition,
    double Latitude,
    double Longitude,
    double? Easting,
    double? Northing,
    string? Notes
);

public record SurveyBenchmarkDto(
    Guid Id,
    string Label,
    string? Description,
    string MarkType,
    double? Latitude,
    double? Longitude,
    double? Easting,
    double? Northing,
    double? Elevation,
    string FoundSet
);

// ── Computation result (returned from POST /compute) ─────────────────────────
public record ComputationResultDto(
    double TotalPerimeterM,
    double AreaSqm,
    double AreaHectares,
    double AreaAcres,
    double LinearMisclosureM,
    string RelativePrecision,
    double SumDeltaEBefore,
    double SumDeltaNBefore,
    double SumDeltaEAfter,
    double SumDeltaNAfter,
    string AdjustmentMethod,
    List<LegComputationRow> LegRows,
    List<PointCoordinateRow> CoordinateRows
);

public record LegComputationRow(
    string FromLabel,
    string ToLabel,
    double Bearing,
    double Distance,
    double DeltaE,
    double DeltaN,
    double CorrectionE,
    double CorrectionN,
    double CorrectedDeltaE,
    double CorrectedDeltaN
);

public record PointCoordinateRow(
    string PointLabel,
    double Easting,
    double Northing,
    double Latitude,
    double Longitude
);