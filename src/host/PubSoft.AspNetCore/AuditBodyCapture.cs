using PubSoft.Auditing;

namespace PubSoft.AspNetCore;


/// <summary>Shared body-capture discipline for the audit middleware: content-type eligibility,
/// sensitive-path suppression, bounded decode, redaction, truncation. All capture failures are
/// swallowed by the callers - capture must never break the business request or the audit row
/// itself.</summary>
internal static class AuditBodyCapture
{
    /// <summary>JSON and textual content are auditable excerpts; binary payloads (images, file
    /// downloads, protobuf) are not - they decode to noise and amplify storage. A missing
    /// content type is treated as textual: simple endpoints often omit it.</summary>
    public static bool IsTextualContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return true;
        var mediaType = contentType.Split(';', 2)[0].Trim();
        return mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Path suppression is wholesale: credential-shaped endpoints never contribute
    /// bodies to the store, no matter how well redaction would guess.</summary>
    public static bool IsSensitivePath(string? path, IList<string> patterns)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        foreach (var pattern in patterns)
        {
            if (pattern.Length > 0 && path.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>UTF-8 worst case is four bytes per character; the byte budget derived from the
    /// character cap keeps capture bounded while guaranteeing the full character cap can be
    /// filled from the captured prefix for any input.</summary>
    public static int ByteBudget(int maxChars) => maxChars * 4 + 16;

    /// <summary>Redact-then-truncate: redaction must run on the fullest available prefix. A body
    /// truncated first is unparseable JSON whose tail credentials would survive structural
    /// redaction - the exact leak the discipline exists to prevent.</summary>
    public static string ProcessCapturedText(string text, bool overflow, int maxChars, IList<string> sensitiveFields)
    {
        var redacted = SensitiveDataRedactor.RedactJsonFields(text, sensitiveFields as IReadOnlyList<string> ?? sensitiveFields.ToArray());
        var truncated = SensitiveDataRedactor.TruncateWithMarker(redacted, maxChars);
        return overflow && !truncated.EndsWith(SensitiveDataRedactor.TruncationMarker, StringComparison.Ordinal)
            ? truncated + SensitiveDataRedactor.TruncationMarker
            : truncated;
    }
}
