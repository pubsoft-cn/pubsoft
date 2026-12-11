namespace PubSoft.Edge;

/// <summary>
/// Edge rate-limit options -- partitioned by clientId + scheme + method.
///
/// Three layers:
/// 1. Total limit -- all requests counted, guards overall load
/// 2. Per-clientId limit -- guards a single third-party client
/// 3. Failure limit -- only failed requests counted (auth failures/handler errors), blocks signature probing
///
/// The path is not hard-coded; it follows the UseEdgeGateway path.
/// </summary>
public sealed class EdgeRateLimitOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "Edge:RateLimit";

    /// <summary>Whether rate limiting is enabled.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Fallback per-clientId total limit (requests per window).</summary>
    public int ClientPermitLimit { get; set; } = 1000;

    /// <summary>Total-limit window (seconds).</summary>
    public int WindowSeconds { get; set; } = 60;

    /// <summary>Total-limit queue length; excess requests wait in FIFO order for future windows (0 = reject immediately when exceeded).</summary>
    public int QueueLimit { get; set; } = 0;

    // ── per-scheme quotas ──

    /// <summary>Hmac-scheme limit (B2B, per clientId).</summary>
    public int HmacPermitLimit { get; set; } = 500;

    /// <summary>Session-scheme limit (C-end, per sessionKey).</summary>
    public int SessionPermitLimit { get; set; } = 2000;

    /// <summary>None-scheme limit (anonymous/login endpoints, per IP -- strict anti-brute-force).</summary>
    public int NonePermitLimit { get; set; } = 20;

    /// <summary>Md5-scheme limit (legacy clients, per clientId).</summary>
    public int Md5PermitLimit { get; set; } = 500;

    // ── failure limiting (blocks signature probing / brute force) ──

    /// <summary>Whether failure limiting is enabled.</summary>
    public bool FailureRateLimitEnabled { get; set; } = true;

    /// <summary>Failure limit (per clientId + IP).</summary>
    public int FailurePermitLimit { get; set; } = 30;

    /// <summary>Failure-limit window (seconds).</summary>
    public int FailureWindowSeconds { get; set; } = 60;

    /// <summary>None-scheme failure limit (login-endpoint anti-brute-force, per IP).</summary>
    public int NoneFailurePermitLimit { get; set; } = 10;

    // ── unconditional per-IP aggregate ceilings (anti-partitioning) ──

    /// <summary>
    /// Aggregate per-IP total ceiling applied to every request regardless of clientId, scheme,
    /// or method (requests per total-limit window). Envelope clientId/method are unauthenticated
    /// input that can be rotated to mint fresh partitions; this unconditional ceiling bounds the
    /// product of any rotation, mirroring the gateway validate-ip/oauth-ip aggregate policies.
    /// 0 disables the aggregate layer (weakening - the per-partition limits alone can be multiplied).
    /// </summary>
    public int PerIpPermitLimit { get; set; } = 2000;

    /// <summary>
    /// Aggregate per-IP failure ceiling (failures per failure window) - same anti-rotation role
    /// as <see cref="PerIpPermitLimit"/> for the failure limiter. Without it an attacker rotating
    /// clientIds never trips the per-partition failure limit while signature-probing.
    /// 0 disables the aggregate failure layer.
    /// </summary>
    public int PerIpFailurePermitLimit { get; set; } = 100;

    // ── clientId cardinality / memory bounds ──

    /// <summary>
    /// Max distinct clientIds one IP may claim inside <see cref="ClientIdWindowSeconds"/>.
    /// Beyond the cap the request is bucketed by IP+scheme alone - rotating clientIds cannot
    /// keep minting fresh limiter partitions.
    /// </summary>
    public int MaxClientIdsPerIp { get; set; } = 32;

    /// <summary>Client-id cardinality window in seconds.</summary>
    public int ClientIdWindowSeconds { get; set; } = 300;

    /// <summary>
    /// Upper bound on IPs tracked for client-id cardinality. At capacity, unseen IPs fall back
    /// to IP+scheme bucketing.
    /// </summary>
    public int MaxTrackedIps { get; set; } = 10_000;

    /// <summary>
    /// Upper bound on total/failure counter partitions per dictionary. At capacity, unseen keys
    /// share a single overflow bucket, so memory stays bounded even under distributed source-IP
    /// rotation; already-tracked partitions are unaffected.
    /// </summary>
    public int MaxPartitions { get; set; } = 50_000;

    internal void Validate()
    {
        foreach (var (name, value) in new (string, int)[]
        {
            (nameof(ClientPermitLimit), ClientPermitLimit),
            (nameof(WindowSeconds), WindowSeconds),
            (nameof(QueueLimit), QueueLimit),
            (nameof(HmacPermitLimit), HmacPermitLimit),
            (nameof(SessionPermitLimit), SessionPermitLimit),
            (nameof(PerIpPermitLimit), PerIpPermitLimit),
            (nameof(PerIpFailurePermitLimit), PerIpFailurePermitLimit),
        })
            if (value < 0)
                throw new ArgumentOutOfRangeException(name, $"{name} cannot be negative.");
        if (WindowSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(WindowSeconds));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxClientIdsPerIp);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ClientIdWindowSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTrackedIps);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPartitions);
    }
}
