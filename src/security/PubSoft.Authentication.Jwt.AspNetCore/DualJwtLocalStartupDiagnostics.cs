using PubSoft.Monitoring;

namespace PubSoft.Authentication.Jwt.AspNetCore;

/// <summary>Reports local-scheme posture for Dual JWT registrations.</summary>
internal sealed class DualJwtLocalStartupDiagnostics : IStartupDiagnostics
{
    private readonly bool _symmetricKeyPinned;
    private readonly bool _checkDenylist;

    public DualJwtLocalStartupDiagnostics(DualJwtOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _symmetricKeyPinned = !string.IsNullOrWhiteSpace(options.SymmetricKeyId);
        _checkDenylist = options.CheckDenylist;
    }

    public IEnumerable<StartupDiagnosticsEntry> Collect()
    {
        if (!_symmetricKeyPinned)
            yield return new StartupDiagnosticsEntry("jwt-local-symmetric-key-id",
                StartupDiagnosticsStatus.Warning,
                "local symmetric JWT key has no pinned Jwt:SymmetricKeyId - legacy behavior ignores the token kid " +
                "header because a single shared key has no key-selection ambiguity. Pin SymmetricKeyId and issue " +
                "tokens with the same kid for the rotation-ready posture: mismatched-kid tokens then fail even with " +
                "a valid signature.");

        yield return new StartupDiagnosticsEntry("jwt-local-denylist",
            StartupDiagnosticsStatus.Ok,
            _checkDenylist
                ? "local-scheme token denylist check is enabled; every validated token is hashed against ITokenDenylist"
                : "local-scheme token denylist check is disabled - revoked-but-unexpired local tokens stay valid until expiry");
    }
}
