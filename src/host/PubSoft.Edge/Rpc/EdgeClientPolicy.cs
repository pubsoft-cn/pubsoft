namespace PubSoft.Edge;

/// <summary>
/// Registered edge-client credential policy: which credential shapes the client may use,
/// whether it holds signing material, and whether the registration is enabled.
/// </summary>
/// <remarks>
/// Registration, signing material, and the allowed-scheme set are independent axes:
/// public clients can be registered for <c>none</c>/<c>session</c> without a secret, while
/// trusted clients can hold a secret and be limited to signature schemes. The effective
/// admission surface of a method is the intersection of this client policy and the handler's
/// declared schemes. Handler-level user/member/data authorization remains a business concern.
/// Constructor validation is fail-closed so an invalid registry entry cannot become an
/// ambiguous runtime decision.
/// </remarks>
public sealed record EdgeClientPolicy
{
    /// <summary>Creates and validates one immutable client-policy snapshot.</summary>
    /// <param name="clientId">Registered edge caller identifier (envelope <c>clientId</c>).</param>
    /// <param name="allowedSchemes">
    /// Explicit non-empty set of credential schemes this client may use. An empty set never means
    /// "all schemes"; MD5 must be listed explicitly here and on the handler. Duplicates are collapsed.
    /// </param>
    /// <param name="secretKey">
    /// Shared signing key for signature schemes. Required when <paramref name="allowedSchemes"/>
    /// contains Hmac or Md5; it must not be configured for clients that cannot use signature schemes.
    /// Null and empty mean no signing material; whitespace is rejected as registry corruption.
    /// </param>
    /// <param name="enabled">Whether the registration is active. Disabled clients fail closed.</param>
    public EdgeClientPolicy(
        string clientId,
        IReadOnlyCollection<EdgeAuthScheme> allowedSchemes,
        string? secretKey = null,
        bool enabled = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        if (!string.Equals(clientId, clientId.Trim(), StringComparison.Ordinal) || clientId.Any(char.IsControl))
            throw new ArgumentException("Client ids cannot carry leading/trailing whitespace or control characters.", nameof(clientId));
        ArgumentNullException.ThrowIfNull(allowedSchemes);
        if (secretKey is not null && secretKey.Length != 0 && string.IsNullOrWhiteSpace(secretKey))
            throw new ArgumentException("Secret keys cannot be whitespace.", nameof(secretKey));

        var normalizedSecret = secretKey is { Length: > 0 } ? secretKey : null;
        var schemes = allowedSchemes.Distinct().ToArray();
        if (schemes.Length == 0)
            throw new ArgumentException("Allowed schemes cannot be empty; explicitly disable the client instead.", nameof(allowedSchemes));
        if (schemes.Any(scheme => !Enum.IsDefined(scheme)))
            throw new ArgumentException("Allowed schemes contain an undefined edge auth scheme value.", nameof(allowedSchemes));

        var usesSignatureScheme = schemes.Any(scheme => scheme is EdgeAuthScheme.Hmac or EdgeAuthScheme.Md5);
        if (usesSignatureScheme && normalizedSecret is null)
            throw new ArgumentException("A policy allowing Hmac/Md5 requires non-empty secret material.", nameof(secretKey));
        if (!usesSignatureScheme && normalizedSecret is not null)
            throw new ArgumentException("A policy without signing schemes must not carry shared secret material.", nameof(secretKey));

        ClientId = clientId;
        AllowedSchemes = Array.AsReadOnly(schemes);
        SecretKey = normalizedSecret;
        Enabled = enabled;
    }

    /// <summary>Registered edge caller identifier (envelope <c>clientId</c>).</summary>
    public string ClientId { get; }
    /// <summary>Explicit non-empty immutable credential schemes this client may use.</summary>
    public IReadOnlyCollection<EdgeAuthScheme> AllowedSchemes { get; }
    /// <summary>Shared signing key for signature schemes, or null for public credential shapes.</summary>
    public string? SecretKey { get; }
    /// <summary>Whether the registration is active. Disabled clients fail closed.</summary>
    public bool Enabled { get; }

    /// <summary>Compares policies by registration facts; the scheme collection is order-independent.</summary>
    public bool Equals(EdgeClientPolicy? other)
    {
        return other is not null
            && string.Equals(ClientId, other.ClientId, StringComparison.Ordinal)
            && string.Equals(SecretKey, other.SecretKey, StringComparison.Ordinal)
            && Enabled == other.Enabled
            && AllowedSchemes.Count == other.AllowedSchemes.Count
            && other.AllowedSchemes.All(AllowedSchemes.Contains);
    }

    /// <summary>Hashes the policy consistently with order-independent scheme-set equality.</summary>
    public override int GetHashCode()
    {
        var schemeHash = 0;
        foreach (var scheme in AllowedSchemes)
            schemeHash ^= (int)scheme;
        return HashCode.Combine(
            StringComparer.Ordinal.GetHashCode(ClientId),
            schemeHash,
            SecretKey is null ? 0 : StringComparer.Ordinal.GetHashCode(SecretKey),
            Enabled);
    }

    /// <summary>Returns a diagnostic representation with signing material redacted.</summary>
    public override string ToString()
        => $"{nameof(EdgeClientPolicy)} {{ ClientId = {ClientId}, AllowedSchemes = [{string.Join(", ", AllowedSchemes)}], SecretKey = {(SecretKey is null ? "null" : "<redacted>")}, Enabled = {Enabled} }}";
}
