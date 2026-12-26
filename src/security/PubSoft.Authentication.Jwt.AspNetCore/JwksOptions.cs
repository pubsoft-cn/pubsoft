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

    /// <summary>
    /// Exact wire claim type surfaced as <see cref="System.Security.Claims.ClaimsIdentity.Name"/>
    /// on the AuthServer scheme. Defaults to the legacy dual-path <c>name</c> claim. Inbound claim
    /// remapping is disabled and no dialect aliases are inferred per token, so this must match the
    /// issuer's documented claim contract exactly (for example <c>name</c>, <c>preferred_username</c>,
    /// or <c>sub</c>).
    /// </summary>
    public string NameClaimType { get; set; } = "name";

    /// <summary>
    /// Exact wire claim type surfaced as roles (<c>IsInRole</c> / <c>[Authorize(Roles=...)]</c>) on the
    /// AuthServer scheme. Multi-valued claims (for example a JSON array) each contribute one role
    /// value. Issuers that emit application roles under <c>roles</c> must configure that exact claim
    /// type here; it is not treated as an alias of <c>role</c>.
    /// </summary>
    public string RoleClaimType { get; set; } = "role";

    /// <summary>
    /// Opt-in revocation check for the AuthServer scheme: after signature validation, the raw token
    /// hash (SHA-256) is checked against the registered <c>ITokenDenylist</c> (PubSoft.Security) on
    /// every request. Requires the denylist registered before this call - fails closed at
    /// registration and per request when unavailable.
    /// </summary>
    public bool CheckDenylist { get; set; }

    /// <summary>
    /// When <c>CheckDenylist</c> is enabled, also check every raw <c>jti</c> claim value of the
    /// validated token as a denylist key - the per-issuance revocation shape.
    /// </summary>
    public bool DenylistCheckJti { get; set; }

    /// <summary>
    /// When <c>CheckDenylist</c> is enabled and this is a non-empty exact wire claim type, every value
    /// of that claim is checked as a denylist key with <see cref="DenylistSubjectKeyPrefix"/> prepended
    /// (default prefix <c>sub:</c>) - the whole-subject permanent-ban shape, e.g. deny <c>sub:42</c> to
    /// revoke every token whose configured subject claim is 42, including tokens minted after the
    /// deny entry. This is a permanent ban, not session revocation: using it for password change or
    /// account disable locks the subject out of freshly minted tokens too - use
    /// <c>CheckRevocationEpoch</c> for those shapes and reserve subject denial for permanent death
    /// (account deletion).
    /// Empty disables subject-key derivation. Claim-derived keys can only ever add denial for the
    /// token's own presenter, never grant access.
    /// </summary>
    public string DenylistSubjectClaimType { get; set; } = "";

    /// <summary>Prefix prepended to subject claim values when deriving denylist and revocation-epoch keys.</summary>
    public string DenylistSubjectKeyPrefix { get; set; } = "sub:";

    /// <summary>
    /// Opt-in session revocation for this scheme: after signature validation, every subject key
    /// derived through <c>DenylistSubjectClaimType</c>/<c>DenylistSubjectKeyPrefix</c> is looked up
    /// in the registered <c>ISubjectRevocationEpochStore</c> (PubSoft.Security), and a token whose
    /// <c>iat</c> is at or before the stored epoch is rejected - the password-change/disable/
    /// logout-everywhere shape, where tokens minted after the epoch (re-login) live. Requires
    /// <c>DenylistSubjectClaimType</c> configured and the epoch store registered - fails closed at
    /// registration and per request. A token without a parseable <c>iat</c> cannot prove it is
    /// post-epoch and is rejected whenever an epoch exists for its subject. Pair with refresh-family
    /// revocation so long-lived refresh chains die with the access tokens.
    /// </summary>
    public bool CheckRevocationEpoch { get; set; }
}
