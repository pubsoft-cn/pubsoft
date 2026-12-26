using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt.AspNetCore;

/// <summary>JWT bearer validation settings (JWKS or symmetric).</summary>
public sealed class PubSoftJwtBearerOptions
{
    /// <summary>Expected issuer.</summary>
    public string Issuer { get; set; } = string.Empty;
    /// <summary>Expected audience.</summary>
    public string Audience { get; set; } = string.Empty;
    /// <summary>Inline JWKS payload.</summary>
    public string JwksJson { get; set; } = string.Empty;
    /// <summary>Discovery metadata URL.</summary>
    public string MetadataAddress { get; set; } = string.Empty;
    /// <summary>Symmetric validation key when used.</summary>
    public byte[]? SymmetricKey { get; set; }
    /// <summary>Key id for the symmetric key.</summary>
    public string SymmetricKeyId { get; set; } = string.Empty;
    /// <summary>
    /// Allowed asymmetric JOSE algorithms for JWKS/metadata validation. RS256 remains the default;
    /// ML-DSA algorithms must be opted into explicitly during migration.
    /// </summary>
    public string[] AllowedAsymmetricAlgorithms { get; set; } = [SecurityAlgorithms.RsaSha256];
    /// <summary>Whether metadata must be fetched over https.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;
    /// <summary>Metadata fetch timeout.</summary>
    public TimeSpan BackchannelTimeout { get; set; } = TimeSpan.FromSeconds(15);
    /// <summary>Allowed clock skew.</summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Claim mapped to identity name.</summary>
    public string NameClaimType { get; set; } = JwtRegisteredClaimNames.Sub;
    /// <summary>Claim mapped to roles.</summary>
    public string RoleClaimType { get; set; } = "role";
    /// <summary>
    /// Opt-in revocation check: after signature validation, look up SHA-256 of the raw token in
    /// the registered <c>ITokenDenylist</c> (PubSoft.Security). Requires a denylist registered
    /// before this call - fails closed at registration and per-request when unavailable.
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
