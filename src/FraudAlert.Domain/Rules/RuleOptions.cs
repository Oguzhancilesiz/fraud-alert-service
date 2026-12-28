using System.ComponentModel.DataAnnotations;

namespace FraudAlert.Domain.Rules;

public record RuleSettings
{
    public bool Enabled { get; init; } = true;

    [Range(1, 100)]
    public int Points { get; init; }
}

/// <summary>
/// Thresholds of every rule. The defaults are illustrative; all of them can be changed in configuration
/// (<c>Rules:Velocity:MaxCount</c>, environment variable <c>Rules__Velocity__MaxCount</c>) without a code change.
/// </summary>
public sealed record RuleOptions
{
    public const string Section = "Rules";

    public BlocklistSettings Blocklist { get; init; } = new();
    public AmountAnomalySettings AmountAnomaly { get; init; } = new();
    public VelocitySettings Velocity { get; init; } = new();
    public ImpossibleTravelSettings ImpossibleTravel { get; init; } = new();
    public NewDeviceSettings NewDevice { get; init; } = new();
    public NewBeneficiarySettings NewBeneficiary { get; init; } = new();
    public UnusualHourSettings UnusualHour { get; init; } = new();
    public StructuringSettings Structuring { get; init; } = new();
    public CardTestingSettings CardTesting { get; init; } = new();
    public BeneficiaryFanInSettings BeneficiaryFanIn { get; init; } = new();
    public HighRiskMerchantSettings HighRiskMerchant { get; init; } = new();
}

public sealed record BlocklistSettings : RuleSettings
{
    public BlocklistSettings() => Points = 100;
}

public sealed record AmountAnomalySettings : RuleSettings
{
    public AmountAnomalySettings() => Points = 30;
    public int MinHistory { get; init; } = 10;
    public decimal MinAmount { get; init; } = 1_000;
    public double MinStandardDeviations { get; init; } = 4;
    public double MinTimesMean { get; init; } = 3;
}

public sealed record VelocitySettings : RuleSettings
{
    public VelocitySettings() => Points = 40;
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(10);
    public int MaxCount { get; init; } = 5;
}

public sealed record ImpossibleTravelSettings : RuleSettings
{
    public ImpossibleTravelSettings() => Points = 45;
    public double MinDistanceKm { get; init; } = 300;
    public double MaxSpeedKmh { get; init; } = 900;
}

public sealed record NewDeviceSettings : RuleSettings
{
    public NewDeviceSettings() => Points = 20;
    public int MinHistory { get; init; } = 5;
    public decimal MinAmount { get; init; } = 2_500;
}

public sealed record NewBeneficiarySettings : RuleSettings
{
    public NewBeneficiarySettings() => Points = 15;
    public decimal MinAmount { get; init; } = 10_000;
}

public sealed record UnusualHourSettings : RuleSettings
{
    public UnusualHourSettings() => Points = 15;
    public int MinHistory { get; init; } = 30;
    public decimal MinAmount { get; init; } = 1_000;
    public double MaxHourShare { get; init; } = 0.02;
}

public sealed record StructuringSettings : RuleSettings
{
    public StructuringSettings() => Points = 45;

    /// <summary>The limit someone might try to stay under. An example value, not a statement of any legal limit.</summary>
    public decimal Limit { get; init; } = 100_000;

    public double NearLimitRatio { get; init; } = 0.8;
    public int MinCount { get; init; } = 3;
}

public sealed record CardTestingSettings : RuleSettings
{
    public CardTestingSettings() => Points = 45;
    public TimeSpan Window { get; init; } = TimeSpan.FromHours(1);
    public decimal SmallAmount { get; init; } = 20;
    public int MinSmallPurchases { get; init; } = 3;
    public decimal MinAmount { get; init; } = 1_000;
}

public sealed record BeneficiaryFanInSettings : RuleSettings
{
    public BeneficiaryFanInSettings() => Points = 45;
    public int MinDistinctSenders { get; init; } = 5;
}

public sealed record HighRiskMerchantSettings : RuleSettings
{
    public HighRiskMerchantSettings() => Points = 10;

    /// <summary>ISO 18245 merchant category codes, comma separated: gambling, quasi-cash/crypto, wire transfer.</summary>
    public string CategoryCodes { get; init; } = "7995,6051,4829";
}
