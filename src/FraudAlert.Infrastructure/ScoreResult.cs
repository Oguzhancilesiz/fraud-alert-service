using FraudAlert.Infrastructure.Persistence;

namespace FraudAlert.Infrastructure;

public abstract record ScoreResult
{
    private ScoreResult()
    {
    }

    /// <param name="IsReplay">True when this id was already scored and the stored answer is returned.</param>
    public sealed record Scored(ScoredTransaction Transaction, Guid? AlertId, bool IsReplay) : ScoreResult;

    /// <summary>The id was already used for a transaction with different content.</summary>
    public sealed record IdReused : ScoreResult;

    /// <summary>Another request for the same customer held the lock for too long. Safe to retry.</summary>
    public sealed record Busy : ScoreResult;
}
