using System.Security.Cryptography;
using PubSoft.Monitoring;

namespace PubSoft.Authentication.Jwt.AspNetCore;

/// <summary>Reports AuthServer JWKS algorithm/platform posture for Dual JWT registrations.</summary>
internal sealed class DualJwtAuthServerStartupDiagnostics : IStartupDiagnostics
{
    private readonly string _audience;
    private readonly bool _allowUnvalidatedAudience;
    private readonly string[] _allowedAlgorithms;

    public DualJwtAuthServerStartupDiagnostics(JwksOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _audience = options.Audience;
        _allowUnvalidatedAudience = options.AllowUnvalidatedAudience;
        _allowedAlgorithms = options.AllowedAlgorithms?.ToArray() ?? [];
    }

    public IEnumerable<StartupDiagnosticsEntry> Collect()
    {
        if (string.IsNullOrWhiteSpace(_audience))
            yield return new StartupDiagnosticsEntry("jwt-authserver-audience",
                _allowUnvalidatedAudience ? StartupDiagnosticsStatus.Warning : StartupDiagnosticsStatus.Error,
                _allowUnvalidatedAudience
                    ? "AuthServer audience validation is explicitly disabled - aud is not validated on the AuthServerJwks scheme; configure AuthServer:Audience unless this is intentional"
                    : "AuthServer audience is empty and AuthServer:AllowUnvalidatedAudience is not enabled");

        yield return new StartupDiagnosticsEntry("jwt-authserver-algorithms",
            StartupDiagnosticsStatus.Ok,
            $"AuthServer JWT algorithm allow-list: {string.Join(", ", _allowedAlgorithms)}; keys resolve by exact kid + alg without implicit fallback");

        if (_allowedAlgorithms.Any(JwtAsymmetricAlgorithmPolicy.IsMlDsa))
            yield return new StartupDiagnosticsEntry("jwt-authserver-mldsa-platform",
                MLDsa.IsSupported ? StartupDiagnosticsStatus.Ok : StartupDiagnosticsStatus.Error,
                MLDsa.IsSupported
                    ? "AuthServer ML-DSA platform probe passed (MLDsa.IsSupported=true)"
                    : "AuthServer ML-DSA is configured but MLDsa.IsSupported=false; on Linux use .NET 10 with OpenSSL 3.5 or newer");
    }
}
