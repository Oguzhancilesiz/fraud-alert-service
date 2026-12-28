using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using FraudAlert.Domain.Transactions;
using Microsoft.Extensions.Options;

namespace FraudAlert.Infrastructure.Privacy;

public sealed record PrivacyOptions : IValidatableObject
{
    public const string Section = "Privacy";
    private const int MinKeyBytes = 32;

    /// <summary>Base64 key, at least 32 bytes. Comes from a secret store or environment variable, never from the repo.</summary>
    [Required]
    public string AccountHashKey { get; init; } = "";

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var buffer = new byte[AccountHashKey.Length];
        if (!Convert.TryFromBase64String(AccountHashKey, buffer, out var length) || length < MinKeyBytes)
        {
            yield return new ValidationResult($"Privacy:AccountHashKey must be base64 of at least {MinKeyBytes} bytes.");
        }
    }
}

/// <summary>
/// Keyed hash of an account number. A plain hash would not do: account numbers are few enough to hash them all and
/// look up the answer. Without the key that is impossible.
/// </summary>
public sealed class AccountHasher(IOptions<PrivacyOptions> options)
{
    private readonly byte[] _key = Convert.FromBase64String(options.Value.AccountHashKey);

    public string Hash(Iban iban)
    {
        ArgumentNullException.ThrowIfNull(iban);
        return Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(iban.Value)));
    }
}
