using Microsoft.IdentityModel.Tokens;
using PubSoft.Authentication.Jwt.AspNetCore;
using PubSoft.Monitoring;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Regression tests for the symmetric-kid diagnostics gap: a half-configured symmetric
/// key (no KeyId while issued tokens carry kid headers) used to produce silent 401s
/// with valid signatures and zero logs. The posture diagnostics must now name it at startup.
/// </summary>
public sealed class JwtSymmetricKeyIdDiagnosticsTests
{
    private static readonly byte[] Key = new byte[32];

    [Fact]
    public void SymmetricKeyWithoutKeyIdYieldsWarning()
    {
        var entries = new JwtPostureStartupDiagnostics(new PubSoftJwtBearerOptions
        {
            Audience = "api",
            SymmetricKey = Key,
        }).Collect().ToArray();

        var entry = Assert.Single(entries, item => item.Area == "jwt-symmetric-key-id");
        Assert.Equal(StartupDiagnosticsStatus.Warning, entry.Status);
        Assert.Contains("silent 401", entry.Detail, StringComparison.Ordinal);
        Assert.Contains("SymmetricKeyId", entry.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void SymmetricKeyWithKeyIdYieldsNoWarning()
    {
        var entries = new JwtPostureStartupDiagnostics(new PubSoftJwtBearerOptions
        {
            Audience = "api",
            SymmetricKey = Key,
            SymmetricKeyId = "dev-hs-1",
        }).Collect().ToArray();

        Assert.DoesNotContain(entries, item => item.Area == "jwt-symmetric-key-id");
    }

    [Fact]
    public void AsymmetricConfigurationYieldsNoSymmetricWarning()
    {
        var entries = new JwtPostureStartupDiagnostics(new PubSoftJwtBearerOptions
        {
            Audience = "api",
            JwksJson = """{"keys":[]}""",
            AllowedAsymmetricAlgorithms = [SecurityAlgorithms.RsaSha256],
        }).Collect().ToArray();

        Assert.DoesNotContain(entries, item => item.Area == "jwt-symmetric-key-id");
    }
}
