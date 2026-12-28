using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace FraudAlert.Api.Security;

public static class Roles
{
    /// <summary>A payment system: may only score transactions.</summary>
    public const string Scorer = "scorer";

    /// <summary>A person who reviews alerts.</summary>
    public const string Analyst = "analyst";

    /// <summary>Analyst rights plus the blocklist.</summary>
    public const string Admin = "admin";

    public static readonly string[] All = [Scorer, Analyst, Admin];
}

public static class Policies
{
    public const string Score = "score";
    public const string Review = "review";
    public const string Administer = "administer";
}

public sealed record ApiClient
{
    /// <summary>Written to the audit trail, so every person gets a key of their own.</summary>
    public string Name { get; init; } = "";

    public string Role { get; init; } = "";

    /// <summary>SHA-256 of the key in hex. The key itself is never stored.</summary>
    public string KeySha256 { get; init; } = "";
}

public sealed record ApiClientOptions : IValidatableObject
{
    public const string Section = "Auth";

    public IReadOnlyList<ApiClient> Clients { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Clients.Count == 0)
        {
            yield return new ValidationResult("Auth:Clients is empty; nobody could use the service.");
        }

        foreach (var client in Clients)
        {
            if (client.Name.Length is 0 or > 64
                || !Roles.All.Contains(client.Role)
                || client.KeySha256.Length != 64
                || !client.KeySha256.All(char.IsAsciiHexDigit))
            {
                yield return new ValidationResult(
                    $"Auth client '{client.Name}' needs a name, a known role and a 64-character SHA-256 hex key hash.");
            }
        }

        if (Clients.Select(c => c.Name).Distinct().Count() != Clients.Count)
        {
            yield return new ValidationResult("Auth client names must be unique.");
        }
    }
}

public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptions<ApiClientOptions> clients)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string HeaderName = "X-Api-Key";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var key = Request.Headers[HeaderName].ToString();
        if (key.Length == 0)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        // The keys are long random values, so a fast hash is enough; the comparison is constant-time.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var client = clients.Value.Clients.FirstOrDefault(
            c => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(c.KeySha256), hash));
        if (client is null)
        {
            return Task.FromResult(AuthenticateResult.Fail("Unknown API key."));
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, client.Name), new Claim(ClaimTypes.Role, client.Role)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
