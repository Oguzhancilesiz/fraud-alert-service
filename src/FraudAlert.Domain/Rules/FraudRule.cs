using FraudAlert.Domain.Transactions;

namespace FraudAlert.Domain.Rules;

/// <summary>One reason why a transaction looks suspicious, with the points it adds to the score.</summary>
/// <param name="Code">Stable identifier, e.g. <c>IMPOSSIBLE_TRAVEL</c>.</param>
/// <param name="Reason">Plain-language explanation for the analyst. Contains no personal data.</param>
public sealed record Signal(string Code, int Points, string Reason);

public interface IFraudRule
{
    string Code { get; }

    /// <summary>What the rule looks for, for people.</summary>
    string Description { get; }

    RuleSettings Settings { get; }

    /// <summary>
    /// Returns the reason when the rule fires, otherwise null. Rules are pure: same input, same answer, no I/O, no clock.
    /// </summary>
    string? Check(Transaction transaction, CustomerHistory history);
}

public abstract class FraudRule<TSettings>(string code, string description, TSettings settings) : IFraudRule
    where TSettings : RuleSettings
{
    public string Code { get; } = code;
    public string Description { get; } = description;
    RuleSettings IFraudRule.Settings => Settings;
    protected TSettings Settings { get; } = settings;

    public abstract string? Check(Transaction transaction, CustomerHistory history);
}
