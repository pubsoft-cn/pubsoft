using System.Security.Cryptography;
using PubSoft.Monitoring;

namespace PubSoft.Authentication.Jwt.AspNetCore;

/// <summary>Reports JWT algorithm/platform posture and gaps the registration floor does not already reject.</summary>
public sealed class JwtPostureStartupDiagnostics : IStartupDiagnostics
{
    private readonly string _audience;
    private readonly bool _usesSymmetricKey;
    private readonly string[] _allowedAsymmetricAlgorithms;

    /// <summary>Creates the provider over an immutable snapshot of the configured options.</summary>
    public JwtPostureStartupDiagnostics(PubSoftJwtBearerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _audience = options.Audience;
        _usesSymmetricKey = options.SymmetricKey is { Length: > 0 };
        _allowedAsymmetricAlgorithms = options.AllowedAsymmetricAlgorithms?.ToArray() ?? [];
    }

    /// <inheritdoc />
    public IEnumerable<StartupDiagnosticsEntry> Collect()
    {
        if (string.IsNullOrWhiteSpace(_audience))
            yield return new StartupDiagnosticsEntry("jwt-audience",
                StartupDiagnosticsStatus.Warning,
                "JWT audience is empty - tokens without an aud claim may be accepted; configure the intended audience");

        if (!_usesSymmetricKey)
        {
            var algorithms = string.Join(", ", _allowedAsymmetricAlgorithms);
            yield return new StartupDiagnosticsEntry("jwt-asymmetric-algorithms",
                StartupDiagnosticsStatus.Ok,
                $"asymmetric JWT algorithm allow-list: {algorithms}; keys resolve by exact kid + alg without implicit fallback");

            if (_allowedAsymmetricAlgorithms.Any(JwtAsymmetricAlgorithmPolicy.IsMlDsa))
                yield return new StartupDiagnosticsEntry("jwt-mldsa-platform",
                    MLDsa.IsSupported ? StartupDiagnosticsStatus.Ok : StartupDiagnosticsStatus.Error,
                    MLDsa.IsSupported
                        ? "ML-DSA platform probe passed (MLDsa.IsSupported=true)"
                        : "ML-DSA is configured but MLDsa.IsSupported=false; on Linux use .NET 10 with OpenSSL 3.5 or newer");
        }
    }
}
