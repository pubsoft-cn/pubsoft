namespace PubSoft.Authentication.Jwt.AspNetCore;

/// <summary>Local-issuer JWT options for the dual-scheme setup.</summary>
public sealed class DualJwtOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "Jwt";
    /// <summary>Expected issuer.</summary>
    public string Issuer { get; set; } = "";
    /// <summary>Expected audience.</summary>
    public string Audience { get; set; } = "";
    /// <summary>Shared machine-key secret as configuration text: a <c>base64:</c> prefix decodes
    /// the remainder as Base64 key material; a bare value is the raw UTF-8 key text itself - the
    /// same encoding contract machine-token signing uses, so one logical secret configures
    /// identically on both sides.</summary>
    public string SecretKey { get; set; } = "";

    /// <summary>Claim type carrying the client id for per-client signing keys (resolved via <see cref="IClientSigningKeyProvider"/>).</summary>
    public string ClientIdClaimType { get; set; } = "cid";

    /// <summary>
    /// Exact wire claim type surfaced as <see cref="System.Security.Claims.ClaimsIdentity.Name"/>
    /// on the local scheme. Defaults to the legacy dual-path <c>name</c> claim; unlike the ordinary
    /// bearer adapter (which defaults to <c>sub</c>), no claim is ever renamed or inferred per token,
    /// so set this to the exact claim type the local issuer emits.
    /// </summary>
    public string NameClaimType { get; set; } = "name";

    /// <summary>
    /// Exact wire claim type surfaced as roles (<c>IsInRole</c> / <c>[Authorize(Roles=...)]</c>) on the
    /// local scheme. Multi-valued claims (for example a JSON array) each contribute one role value.
    /// </summary>
    public string RoleClaimType { get; set; } = "role";

    /// <summary>
    /// Optional key id pinned onto the shared symmetric key. When set, tokens whose header carries a
    /// different <c>kid</c> are rejected even with a valid signature - the rotation-ready posture.
    /// When empty, legacy behavior is preserved (any <c>kid</c> is ignored because a single key has no
    /// key-selection ambiguity) and a startup diagnostic warns instead.
    /// </summary>
    public string SymmetricKeyId { get; set; } = "";

    /// <summary>
    /// Opt-in revocation check for the local scheme: after signature validation, the raw token hash
    /// (SHA-256) is checked against the registered <c>ITokenDenylist</c> (PubSoft.Security) on every
    /// request. Requires the denylist registered before this call - fails closed at registration and
    /// per request when unavailable.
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
