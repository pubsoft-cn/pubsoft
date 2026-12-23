using System.Net;
using Microsoft.AspNetCore.Http;

namespace PubSoft.AspNetCore;

/// <summary>Client-IP normalization for rate-limit partitioning.</summary>
public static class IpNormalizer
{
    /// <summary>Normalizes an IP literal; IPv4-mapped IPv6 collapses to IPv4, unparseable becomes empty.</summary>
    public static string Normalize(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
            return string.Empty;

        return IPAddress.TryParse(ip, out var address) && address.IsIPv4MappedToIPv6
            ? address.MapToIPv4().ToString()
            : ip;
    }

    /// <summary>
    /// Resolves the canonical caller IP from <see cref="ConnectionInfo.RemoteIpAddress"/>.
    /// Forwarded headers must be processed earlier by trusted-proxy middleware; this helper
    /// never reads raw X-Forwarded-For/X-Real-IP input because untrusted clients can forge it.
    /// </summary>
    public static string GetRemoteIp(HttpContext? context)
        => context is null
            ? string.Empty
            : Normalize(context.Connection.RemoteIpAddress?.ToString());
}
