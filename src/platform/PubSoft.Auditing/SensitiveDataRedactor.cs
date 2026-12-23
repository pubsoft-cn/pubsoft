using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PubSoft.Auditing;


/// <summary>Redaction and suppression discipline for captured HTTP bodies. Two paths share one
/// goal - credential-shaped values never reach the audit store: structural redaction for
/// well-formed JSON, and a conservative regex fallback for bodies captured mid-stream (a body
/// truncated at the capture budget is no longer parseable, yet the credential fields inside it
/// are exactly what must not leak). Over-redaction is always safe; under-redaction is the enemy.</summary>
public static class SensitiveDataRedactor
{
    /// <summary>Stored in place of a body when the endpoint path is sensitive - the marker keeps
    /// the audit row honest about capture being deliberate policy rather than absence.</summary>
    public const string SuppressedBody = "[suppressed: sensitive path]";

    /// <summary>Replacement value for redacted fields.</summary>
    public const string RedactedValue = "***";

    /// <summary>Appended when a body exceeds the configured capture length.</summary>
    public const string TruncationMarker = "...[truncated]";

    /// <summary>Default credential-shaped JSON field names, matched case-insensitively by exact
    /// field name - appSecret does not equal secret, so channel-specific shapes (cloud vendor
    /// keys, payment credentials, personal access tokens) have their own entries. Hosts should
    /// audit their own channel fields and extend the list through the capture options.</summary>
    public static readonly IReadOnlyList<string> DefaultSensitiveFields =
    [
        "token", "accesstoken", "refreshtoken", "idtoken", "secret", "secretkey", "clientsecret",
        "password", "passwd", "credential", "credentials", "authorization", "apikey", "privatekey",
        "signkey", "sessionkey", "appsecret", "accesskey", "accesskeysecret", "pat"
    ];

    /// <summary>Redacts sensitive field values in a JSON body. Well-formed JSON is rewritten
    /// structurally (objects and arrays walked recursively); unparseable input - including a body
    /// truncated mid-stream - falls back to conservative regex replacement so partial JSON does
    /// not leak credentials either. Non-JSON text passes through unchanged: field redaction is
    /// only meaningful for structured content, and sensitive-path suppression is the defense for
    /// endpoints exchanging credentials in other shapes.</summary>
    public static string RedactJsonFields(string body, IReadOnlyList<string>? sensitiveFields = null)
    {
        if (string.IsNullOrEmpty(body))
            return body;

        var fields = sensitiveFields ?? DefaultSensitiveFields;
        if (fields.Count == 0)
            return body;

        JsonNode? node = null;
        try
        {
            node = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            // Not a swallow: malformed input - including a body captured mid-stream - falls
            // through to the regex path, which redacts credential values in partial JSON too.
            node = null;
        }
        if (node is not null)
        {
            var changed = RedactNode(node, fields);
            return changed ? node.ToJsonString() : body;
        }

        return RedactByPattern(body, fields);
    }

    /// <summary>Truncates a captured body to the character cap, appending the truncation marker
    /// when content was dropped.</summary>
    public static string TruncateWithMarker(string body, int maxLength)
    {
        if (body.Length <= maxLength)
            return body;
        return string.Concat(body.AsSpan(0, maxLength), TruncationMarker);
    }

    /// <summary>Decodes captured bytes as UTF-8 with replacement fallback - a multi-byte
    /// character split at the capture boundary degrades to U+FFFD instead of throwing.</summary>
    public static string DecodeUtf8(byte[] bytes, int count)
        => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false)
            .GetString(bytes, 0, count);

    private static bool RedactNode(JsonNode node, IReadOnlyList<string> fields)
    {
        var changed = false;
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj.ToArray())
                {
                    if (property.Value is null)
                        continue;
                    if (IsSensitive(property.Key, fields) && property.Value is JsonValue)
                    {
                        obj[property.Key] = RedactedValue;
                        changed = true;
                    }
                    else if (property.Value is JsonObject or JsonArray)
                    {
                        changed |= RedactNode(property.Value, fields);
                    }
                }
                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    if (item is JsonObject or JsonArray)
                        changed |= RedactNode(item, fields);
                }
                break;
        }
        return changed;
    }

    private static string RedactByPattern(string body, IReadOnlyList<string> fields)
    {
        // Conservative per-field pass: match "field" : "value" or unquoted scalar values and
        // replace the value portion only. Over-redaction is safe; the pattern deliberately
        // requires the JSON key shape so ordinary prose mentioning the word is left alone.
        foreach (var field in fields)
        {
            body = Regex.Replace(
                body,
                $"(\"{Regex.Escape(field)}\"\\s*:\\s*)(\"[^\"]*\"|[^,\\s\\u007d\\u005d]+)",
                $"$1\"{RedactedValue}\"",
                RegexOptions.IgnoreCase,
                TimeSpan.FromSeconds(1));
        }
        return body;
    }

    private static bool IsSensitive(string name, IReadOnlyList<string> fields)
    {
        foreach (var field in fields)
        {
            if (string.Equals(name, field, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

}
