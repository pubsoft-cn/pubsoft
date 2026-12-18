using PubSoft.Auditing;

namespace PubSoft.AspNetCore;

/// <summary>Audit middleware capture toggles. Every capture surface defaults off - the
/// framework's privacy posture is opt-in: a host upgrading the package must never find new
/// data in its audit store without an explicit configuration act. The body-capture discipline
/// (suppression, redaction, caps) is engineered for production use; turning the toggles on is
/// the supported production posture, the defaults simply keep the decision explicit.</summary>
public sealed class AuditMiddlewareOptions
{
    /// <summary>Capture the client IP.</summary>
    public bool CaptureClientIp { get; set; }
    /// <summary>Capture the user agent.</summary>
    public bool CaptureUserAgent { get; set; }
    /// <summary>Capture the acting subject.</summary>
    public bool CaptureActor { get; set; }

    /// <summary>Capture a redacted, length-capped excerpt of textual request bodies. Only
    /// JSON/text/no-content-type bodies are eligible; sensitive paths store the suppression
    /// marker instead; sensitive JSON fields are redacted before storage.</summary>
    public bool CaptureRequestBody { get; set; }
    /// <summary>Capture the response-body excerpt under the same discipline as
    /// <see cref="CaptureRequestBody"/>. Capture uses a bounded tee stream - responses pass
    /// through untouched and memory never grows with response size. Compressed responses
    /// (any <c>Content-Encoding</c>) and binary content types are skipped.</summary>
    public bool CaptureResponseBody { get; set; }

    /// <summary>Character cap per captured body, applied after redaction; overflow appends a
    /// truncation marker. Default 8192 - enough for forensic reading, bounded per row.</summary>
    public int MaxCapturedBodyLength { get; set; } = 8_192;

    /// <summary>Paths containing any of these fragments (case-insensitive) never contribute
    /// bodies - the suppression marker is stored instead. Login answers carry JWTs, and a
    /// leaked token is a credential on par with a password, so suppression is wholesale rather
    /// than field-level. Extend or replace per host.</summary>
    public IList<string> SensitivePathPatterns { get; } = new List<string>
    {
        "login", "sso", "token", "secret", "password", "credential", "mini-program", "exchange", "oauth"
    };

    /// <summary>Request paths under any of these prefixes bypass auditing entirely - no row,
    /// no capture. The noise-control counterpart of opt-in capture: infrastructure chatter
    /// (health probes, metrics scrapes) is not forensic evidence. Compare
    /// <c>/health</c>-style endpoints when enabling <c>AuditGetRequests</c>.</summary>
    public IList<string> ExcludedPathPrefixes { get; } = new List<string>();

    /// <summary>JSON field names whose values are replaced with <c>***</c> before storage,
    /// matched case-insensitively at any nesting depth. Defaults to
    /// <see cref="SensitiveDataRedactor.DefaultSensitiveFields"/>.</summary>
    public IList<string> SensitiveBodyFields { get; } =
        new List<string>(SensitiveDataRedactor.DefaultSensitiveFields);
}
