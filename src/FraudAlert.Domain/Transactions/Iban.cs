using System.Diagnostics.CodeAnalysis;

namespace FraudAlert.Domain.Transactions;

/// <summary>A checksum-verified IBAN (ISO 13616, mod 97).</summary>
public sealed record Iban
{
    private const int TurkishLength = 26;

    private Iban(string value) => Value = value;

    public string Value { get; }

    /// <summary>Safe to show to an analyst: country and last four characters only.</summary>
    public string Masked => $"{Value[..2]}** **** {Value[^4..]}";

    /// <summary>Never print the full account number by accident (logs, exceptions, string interpolation).</summary>
    public override string ToString() => Masked;

    public static bool TryParse(string? input, [NotNullWhen(true)] out Iban? iban)
    {
        iban = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var value = input.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        if (value.Length is < 15 or > 34
            || !value.All(char.IsAsciiLetterOrDigit)
            || !char.IsAsciiLetterUpper(value[0]) || !char.IsAsciiLetterUpper(value[1])
            || !char.IsAsciiDigit(value[2]) || !char.IsAsciiDigit(value[3])
            || (value.StartsWith("TR", StringComparison.Ordinal) && value.Length != TurkishLength)
            || Mod97(value) != 1)
        {
            return false;
        }

        iban = new Iban(value);
        return true;
    }

    private static int Mod97(string value)
    {
        var remainder = 0;
        foreach (var c in value[4..] + value[..4])
        {
            remainder = char.IsAsciiDigit(c)
                ? (remainder * 10 + (c - '0')) % 97
                : (remainder * 100 + (c - 'A' + 10)) % 97;
        }

        return remainder;
    }
}
