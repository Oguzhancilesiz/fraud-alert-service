using System.ComponentModel.DataAnnotations;

namespace FraudAlert.Infrastructure.Notifications;

public sealed record WebhookOptions : IValidatableObject
{
    public const string Section = "Webhook";

    /// <summary>Where alerts are posted. Leave empty to switch delivery off; messages then wait in the outbox.</summary>
    public string? Url { get; init; }

    /// <summary>Shared secret the receiver uses to check the signature.</summary>
    public string? Secret { get; init; }

    [Range(1, 50)]
    public int MaxAttempts { get; init; } = 10;

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);

    public bool IsEnabled => !string.IsNullOrWhiteSpace(Url);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!IsEnabled)
        {
            yield break;
        }

        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
        {
            yield return new ValidationResult("Webhook:Url must be an https address.");
        }

        if (Secret is not { Length: >= 32 })
        {
            yield return new ValidationResult("Webhook:Secret must be at least 32 characters.");
        }
    }
}
