namespace PubSoft.Tokens;


/// <summary>Issuer/audience/keys for locally-issued machine tokens.</summary>
public sealed class MachineTokenOptions
{
    /// <summary>Token issuer.</summary>
    public required string Issuer { get; set; }
    /// <summary>Token audience.</summary>
    public required string Audience { get; set; }
    /// <summary>
    /// Symmetric signing key as configuration text: a <c>base64:</c> prefix decodes the remainder
    /// as Base64 key material (the lossless shape for full-entropy binary keys); a bare value is
    /// the raw UTF-8 key text itself - the same encoding contract the bearer validation side uses,
    /// so one logical shared secret configures identically on both sides.
    /// </summary>
    public required string SigningKey { get; set; }
    /// <summary>Default key id.</summary>
    public string KeyId { get; set; } = "machine";
    /// <summary>
    /// Opt-in legacy escape hatch: when true, unknown credential keys are issued tokens with empty
    /// claims under the default signing key. Default false - unknown keys are refused (fail closed).
    /// </summary>
    public bool AllowUnconfiguredCredentials { get; set; }

    /// <summary>Token lifetime (max 1 day).</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(1);
    /// <summary>Refresh margin before expiry.</summary>
    public TimeSpan RefreshBefore { get; set; } = TimeSpan.FromMinutes(5);
    /// <summary>Per-key claim/key overrides.</summary>
    public Dictionary<string, MachineTokenCredential> Credentials { get; set; } = new(StringComparer.Ordinal);

    internal bool IsValid(out string error)
    {
        if (string.IsNullOrWhiteSpace(Issuer) || Issuer.Any(char.IsControl)
            || string.IsNullOrWhiteSpace(Audience) || Audience.Any(char.IsControl)
            || string.IsNullOrWhiteSpace(KeyId) || KeyId.Length > 128 || KeyId.Any(char.IsControl)
            || Lifetime <= TimeSpan.Zero || Lifetime > TimeSpan.FromDays(1)
            || RefreshBefore < TimeSpan.Zero || RefreshBefore >= Lifetime
            || Credentials is null)
        {
            error = "Machine token options require a non-empty issuer/audience/key id, positive lifetime of at most one day, and refresh-before shorter than the lifetime.";
            return false;
        }

        if (!IsValidKeyMaterial(SigningKey))
        {
            error = "Machine token signing keys must be between 256 and 1024 bits.";
            return false;
        }

        foreach (var (key, credential) in Credentials)
        {
            if (string.IsNullOrWhiteSpace(key) || credential is null
                || (credential.KeyId is { } kid && (kid.Length > 128 || kid.Any(char.IsControl)))
                || (credential.SigningKey is { } key2 && !IsValidKeyMaterial(key2)))
            {
                error = "Each machine token credential requires a non-empty key, valid key id, and a 256-1024 bit signing key when overridden.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool IsValidKeyMaterial(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;
        // Measure the key bytes HMAC actually consumes after resolving the configuration-text
        // encoding (base64: prefix or raw UTF-8) - 256 bits minimum per RFC 2104 section 3.
        try
        {
            var length = PubSoft.Authentication.Jwt.JwtSigning.ResolveSymmetricKeyBytes(key).Length;
            return length is >= 32 and <= 128;
        }
        catch (System.FormatException)
        {
            return false;
        }
        catch (System.ArgumentException)
        {
            return false;
        }
    }
}
