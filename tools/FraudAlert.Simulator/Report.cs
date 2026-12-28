using System.Globalization;
using FraudAlert.Domain.Scoring;

namespace FraudAlert.Simulator;

/// <summary>Compares decisions with the known truth.</summary>
public sealed class Report
{
    private readonly List<(string? Scenario, string? Attack, Decision Decision)> _rows = [];

    public void Add(SyntheticEvent e, Decision decision)
    {
        ArgumentNullException.ThrowIfNull(e);
        _rows.Add((e.Scenario, e.Attack, decision));
    }

    public int Total => _rows.Count;
    public int Fraud => _rows.Count(r => r.Scenario is not null);
    public int Caught => _rows.Count(r => r.Scenario is not null && r.Decision != Decision.Approve);
    public int FalseAlarms => _rows.Count(r => r.Scenario is null && r.Decision != Decision.Approve);
    public double Recall => (double)Caught / Math.Max(1, Fraud);
    public double Precision => (double)Caught / Math.Max(1, Caught + FalseAlarms);
    public double FalseAlarmRate => (double)FalseAlarms / Math.Max(1, Total - Fraud);

    public string ToMarkdown(string title)
    {
        var lines = new List<string>
        {
            $"### {title}",
            "",
            F($"{Total:N0} transactions, {Fraud:N0} fraudulent ({(double)Fraud / Math.Max(1, Total):0.0%})"),
            "",
            "| Measure | Result |",
            "|---|---|",
            F($"| Fraudulent transactions flagged (recall) | {Recall:0.0%} |"),
            F($"| Alerts that were fraud (precision) | {Precision:0.0%} |"),
            F($"| Normal transactions flagged | {FalseAlarmRate:0.00%} |"),
            "",
            "| Scenario | Fraudulent transactions flagged | Attacks noticed at least once |",
            "|---|---|---|",
        };
        lines.AddRange(_rows
            .Where(r => r.Scenario is not null)
            .GroupBy(r => r.Scenario!)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var attacks = g.GroupBy(r => r.Attack).ToList();
                var noticed = attacks.Count(a => a.Any(r => r.Decision != Decision.Approve));
                return F($"| {g.Key} | {g.Count(r => r.Decision != Decision.Approve)} of {g.Count()} | {noticed} of {attacks.Count} |");
            }));
        return string.Join('\n', lines) + "\n";
    }

    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
