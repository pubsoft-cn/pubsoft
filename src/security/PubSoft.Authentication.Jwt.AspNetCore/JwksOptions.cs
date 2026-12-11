using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt.AspNetCore;

/// <summary>JWKS endpoint validation settings for the AuthServer scheme.</summary>
public sealed class JwksOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "AuthServer";
    /// <summary>Expected issuer.</summary>
    public string Issuer { get; set; } = "";
    /// <summary>JWKS endpoint (derived from issuer when omitted).</summary>
    public string JwksUri { get; set; } = "";
    /// <summary>
    /// Expected token audience for the AuthServer scheme. Audience validation is required
    /// unless <see cref="AllowUnvalidatedAudience"/> is explicitly enabled.
    /// </summary>
    public string Audience { get; set; } = "";
    /// <summary>
    /// Permits an empty <see cref="Audience"/> and disables audience validation on the
    /// AuthServer scheme. Default false. This is a dangerous compatibility escape hatch:
    /// tokens the issuer mints for other APIs will also be accepted, so prefer configuring
    /// the exact audience instead.
    /// </summary>
    public bool AllowUnvalidatedAudience { get; set; }
    /// <summary>
    /// Allowed asymmetric JOSE algorithms for AuthServer tokens. RS256 remains the default;
    /// ML-DSA algorithms must be opted into explicitly during migration.
    /// </summary>
    public string[] AllowedAlgorithms { get; set; } = [SecurityAlgorithms.RsaSha256];
    /// <summary>JWKS cache TTL.</summary>
    public int CacheMinutes { get; set; } = 15;
    /// <summary>
    /// Timeout in seconds for each JWKS HTTP fetch (default 10). A slow or hung JWKS endpoint
    /// must not tie up token-validation threads for the much longer default HttpClient timeout.
    /// </summary>
    public int FetchTimeoutSeconds { get; set; } = 10;
    /// <summary>
    /// Negative-cache TTL in seconds for failed JWKS fetches (default 30). While the negative
    /// entry holds, key resolution fails closed without re-hitting the endpoint, so a JWKS
    /// outage cannot be amplified into one outbound fetch per presented token. 0 disables
    /// negative caching (every miss refetches). A genuine empty JWKS document is still cached
    /// for the full <see cref="CacheMinutes"/> TTL.
    /// </summary>
    public int FailureCacheSeconds { get; set; } = 30;
    /// <summary>
    /// Permits a non-https <see cref="JwksUri"/> outside loopback. Default false --
    /// a plaintext JWKS fetch lets an on-path attacker substitute signing keys.
    /// </summary>
    public bool AllowInsecureJwksUri { get; set; }
}
