namespace AgroVest.Core.Entities;

public enum SurveyType { Boundary, Topographic, Tree, Combined, Cadastral }
public enum SurveyStatus { Fieldwork, Processing, Drafting, Reporting, Complete, Cancelled }
public enum AdjustmentMethod { Bowditch, Transit, None }
public enum TreeCondition { Excellent, Good, Fair, Poor, Dead }
public enum BenchmarkType { BenchMark, IronPin, ConcreteMonument, NailInTree, CutInCurb, DrillHole, GPS_Monument }

public class SurveyJob
{
    public Guid Id { get; set; }
    public Guid? FarmId { get; set; }
    public Guid AgentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public SurveyType SurveyType { get; set; } = SurveyType.Boundary;
    public string Datum { get; set; } = "WGS84";
    public string? Description { get; set; }
    public string? ClientName { get; set; }
    public string? NearestLandmark { get; set; }
    public string? EquipmentUsed { get; set; }
    public string? WeatherConditions { get; set; }
    public SurveyStatus Status { get; set; } = SurveyStatus.Fieldwork;
    public bool IsClosedTraverse { get; set; } = true;
    public string? Notes { get; set; }
    public DateOnly? FieldDate { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    // Navigation
    public Farm? Farm { get; set; }
    public User? Agent { get; set; }
    public List<SurveyPoint> Points { get; set; } = [];
    public List<SurveyLeg> Legs { get; set; } = [];
    public SurveyComputation? Computation { get; set; }
    public List<SurveyTree> Trees { get; set; } = [];
    public List<SurveyBenchmark> Benchmarks { get; set; } = [];
}

public class SurveyPoint
{
    public Guid Id { get; set; }
    public Guid SurveyJobId { get; set; }
    public int PointNumber { get; set; }
    public string? Label { get; set; }
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public decimal? Easting { get; set; }
    public decimal? Northing { get; set; }
    public decimal? Elevation { get; set; }
    public decimal? GpsAccuracyM { get; set; }
    public int NumReadings { get; set; } = 1;
    public string? PhotoUrl { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
}

public class SurveyLeg
{
    public Guid Id { get; set; }
    public Guid SurveyJobId { get; set; }
    public int FromPoint { get; set; }
    public int ToPoint { get; set; }
    public decimal? ObservedBearing { get; set; }   // WCB decimal degrees
    public decimal? ObservedDistance { get; set; }   // metres
    public decimal? DeltaE { get; set; }
    public decimal? DeltaN { get; set; }
    public decimal? CorrectedDeltaE { get; set; }
    public decimal? CorrectedDeltaN { get; set; }
    public decimal? CorrectionE { get; set; }
    public decimal? CorrectionN { get; set; }
}

public class SurveyComputation
{
    public Guid Id { get; set; }
    public Guid SurveyJobId { get; set; }
    public decimal? TotalPerimeterM { get; set; }
    public decimal? AreaSqm { get; set; }
    public decimal? AreaHectares { get; set; }
    public decimal? AreaAcres { get; set; }
    public decimal? AngularMisclosure { get; set; }
    public decimal? LinearMisclosureM { get; set; }
    public string? RelativePrecision { get; set; }
    public AdjustmentMethod AdjustmentMethod { get; set; } = AdjustmentMethod.Bowditch;
    public decimal? SumDeltaEBefore { get; set; }
    public decimal? SumDeltaNBefore { get; set; }
    public decimal? SumDeltaEAfter { get; set; }
    public decimal? SumDeltaNAfter { get; set; }
    public decimal OriginEasting { get; set; } = 500m;
    public decimal OriginNorthing { get; set; } = 500m;
    public DateTimeOffset ComputedAt { get; set; }
}

public class SurveyTree
{
    public Guid Id { get; set; }
    public Guid SurveyJobId { get; set; }
    public int TreeNumber { get; set; }
    public string? Species { get; set; }
    public decimal? DiameterCm { get; set; }
    public decimal? HeightM { get; set; }
    public decimal? CanopySpreadM { get; set; }
    public TreeCondition Condition { get; set; } = TreeCondition.Good;
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public decimal? Easting { get; set; }
    public decimal? Northing { get; set; }
    public string? PhotoUrl { get; set; }
    public string? Notes { get; set; }
}

public class SurveyBenchmark
{
    public Guid Id { get; set; }
    public Guid SurveyJobId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string? Description { get; set; }
    public BenchmarkType MarkType { get; set; } = BenchmarkType.IronPin;
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public decimal? Easting { get; set; }
    public decimal? Northing { get; set; }
    public decimal? Elevation { get; set; }
    public string FoundSet { get; set; } = "Found";
}