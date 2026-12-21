using System.Text;

namespace PubSoft.Logging;

/// <summary>
/// Key-convention redaction for structured log context. Keys whose normalized form ends in a
/// credential-shaped suffix (for example password, secret, token, api-key, sign-key, session-key,
/// authorization, or cookie) are replaced before the immutable <see cref="LogEntry"/> snapshot is stored.
/// This is not free-form text scanning: message and exception text remain the host's responsibility.
/// </summary>
public static class LogSensitiveData
{
    /// <summary>Replacement written in place of a sensitive context value.</summary>
    public const string RedactedValue = "***";

    private static readonly string[] SensitiveSuffixes =
    [
        "password",
        "passwordhash",
        "passphrase",
        "passwd",
        "pwd",
        "secret",
        "secretkey",
        "privatekey",
        "privatekeypem",
        "token",
        "securitystamp",
        "apikey",
        "accesskey",
        "signkey",
        "signingkey",
        "sessionkey",
        "sessionid",
        "credential",
        "credentials",
        "clientassertion",
        "smscode",
        "verifycode",
        "authcode",
        "authorizationcode",
        "captcha",
        "ticket",
        "aeskey",
        "authorization",
        "authorizationheader",
        "cookie",
        "cookieheader",
        "connectionstring"
    ];

    /// <summary>Returns whether a structured-context key is credential-shaped under the logging convention.</summary>
    /// <param name="key">Context key to classify; separators and case are ignored.</param>
    public static bool IsSensitiveKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        var normalized = NormalizeKey(key);
        foreach (var suffix in SensitiveSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>Returns the original value or the constant redaction marker for a sensitive key.</summary>
    /// <param name="key">Context key to classify.</param>
    /// <param name="value">Candidate structured-context value.</param>
    public static object? RedactValue(string key, object? value)
        => IsSensitiveKey(key) ? RedactedValue : value;

    private static string NormalizeKey(string key)
    {
        var length = 0;
        foreach (var character in key)
        {
            if (char.IsLetterOrDigit(character))
                length++;
        }

        var builder = new StringBuilder(length);
        foreach (var character in key)
        {
            if (char.IsLetterOrDigit(character))
                builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }
}
