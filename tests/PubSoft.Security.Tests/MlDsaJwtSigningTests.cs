using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using PubSoft.Authentication.Jwt;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class MlDsaJwtSigningTests
{
    [MlDsaFact]
    public void MlDsaTokenRoundTripsClaimsWithIssuerAudienceAndKeyId()
    {
        using var key = JwtSigning.CreateMlDsaKey("pq-key");
        var token = JwtSigning.CreateAccessToken(key, "issuer", "api", new Dictionary<string, string>
        {
            ["subject_id"] = "42"
        }, TimeSpan.FromMinutes(10));

        var claims = JwtSigning.ValidateAccessToken(token, "issuer", "api", key);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);

        Assert.Equal("42", claims["subject_id"]);
        Assert.Equal("pq-key", jwt.Header.Kid);
        Assert.Equal(SecurityAlgorithms.MlDsa65, jwt.Header.Alg);
        Assert.Equal(3309, Base64UrlEncoder.DecodeBytes(token.Split('.')[2]).Length);
    }

    [MlDsaFact]
    public void MlDsaTokenSignatureAndTokenSizesMatchJoseParameterSetBudgets()
    {
        foreach (var (algorithm, expectedSignatureBytes, expectedSignatureSegmentLength) in new[]
        {
            (MLDsaAlgorithm.MLDsa44, 2420, 3227),
            (MLDsaAlgorithm.MLDsa65, 3309, 4412),
            (MLDsaAlgorithm.MLDsa87, 4627, 6170),
        })
        {
            using var key = JwtSigning.CreateMlDsaKey("pq-size", algorithm);
            var token = JwtSigning.CreateAccessToken(key, "issuer", "api", new Dictionary<string, string>
            {
                ["sub"] = "size-probe"
            }, TimeSpan.FromMinutes(5));
            var signatureSegment = token.Split('.')[2];

            Assert.Equal(expectedSignatureBytes, Base64UrlEncoder.DecodeBytes(signatureSegment).Length);
            Assert.Equal(expectedSignatureSegmentLength, signatureSegment.Length);
            Assert.True(token.Length < 8192, $"{algorithm.Name} compact token length {token.Length} must fit a common 8 KiB header budget for this minimal claim set.");
        }
    }

    [MlDsaFact]
    public void MlDsaSignVerifyMeasurementPublishesLocalThroughputFacts()
    {
        const int iterations = 25;
        using var rsaKey = JwtSigning.CreateRsaKey("measure-rsa");
        using var mlDsa44 = JwtSigning.CreateMlDsaKey("measure-pq44", MLDsaAlgorithm.MLDsa44);
        using var mlDsa65 = JwtSigning.CreateMlDsaKey("measure-pq65", MLDsaAlgorithm.MLDsa65);
        using var mlDsa87 = JwtSigning.CreateMlDsaKey("measure-pq87", MLDsaAlgorithm.MLDsa87);

        foreach (var key in new IJwtSigningKeyMaterial[] { rsaKey, mlDsa44, mlDsa65, mlDsa87 })
        {
            var (signMs, verifyMs, operations) = MeasureSignVerify(key, iterations);
            Record($"- {DateTime.UtcNow:u} jwt-sign: {key.Algorithm} sign {signMs:F2}ms/op; verify {verifyMs:F2}ms/op; iterations {iterations}");
            Assert.Equal(iterations * 2, operations);
        }
    }

    [MlDsaFact]
    public void MlDsaPublicKeyImportValidatesTokensWithoutPrivateMaterial()
    {
        using var signingKey = JwtSigning.CreateMlDsaKey("pq-public");
        var publicKeyBytes = signingKey.MLDsa.ExportMLDsaPublicKey();
        using var verificationKey = JwtSigning.ImportMlDsaPublicKey(
            "pq-public", MLDsaAlgorithm.MLDsa65, publicKeyBytes);
        var token = JwtSigning.CreateAccessToken(signingKey, "issuer", "api", new Dictionary<string, string>
        {
            ["claim"] = "value"
        }, TimeSpan.FromMinutes(5));

        Assert.Equal("value", JwtSigning.ValidateAccessToken(token, "issuer", "api", verificationKey)["claim"]);
        Assert.Equal(PrivateKeyStatus.DoesNotExist, verificationKey.SecurityKey.PrivateKeyStatus);
    }

    [MlDsaFact]
    public void MlDsaJwksExportsAkpPublicKeyOnly()
    {
        using var key = JwtSigning.CreateMlDsaKey("pq-jwks");

        var jwks = JwtSigning.ExportJwks([key]);
        var jwk = Assert.Single(jwks.Keys);

        Assert.Equal("AKP", jwk.Kty);
        Assert.Equal(SecurityAlgorithms.MlDsa65, jwk.Alg);
        Assert.Equal("pq-jwks", jwk.Kid);
        Assert.Equal(Base64UrlEncoder.Encode(key.MLDsa.ExportMLDsaPublicKey()), jwk.Pub);
        Assert.Null(jwk.N);
        Assert.Null(jwk.E);

        var json = JsonSerializer.Serialize(jwks, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"pub\"", json);
        Assert.DoesNotContain("\"n\"", json);
        Assert.DoesNotContain("\"e\"", json);
        Assert.DoesNotContain("\"priv\"", json);
    }

    [MlDsaFact]
    public void MixedKeyRotationResolvesEachTokenByKeyIdAndExactAlgorithm()
    {
        using var rsaKey = JwtSigning.CreateRsaKey("rsa-current");
        using var mlDsaKey = JwtSigning.CreateMlDsaKey("pq-current");
        IJwtSigningKeyMaterial[] keys = [rsaKey, mlDsaKey];
        var rsaToken = JwtSigning.CreateAccessToken(rsaKey, "issuer", "api", new Dictionary<string, string>
        {
            ["alg"] = "rsa"
        }, TimeSpan.FromMinutes(5));
        var mlDsaToken = JwtSigning.CreateAccessToken(mlDsaKey, "issuer", "api", new Dictionary<string, string>
        {
            ["alg"] = "pq"
        }, TimeSpan.FromMinutes(5));

        Assert.Equal("rsa", JwtSigning.ValidateAccessToken(rsaToken, "issuer", "api", keys)["alg"]);
        Assert.Equal("pq", JwtSigning.ValidateAccessToken(mlDsaToken, "issuer", "api", keys)["alg"]);
    }

    [MlDsaFact]
    public void ValidationRejectsCrossAlgorithmKeyConfusionEvenWhenKeyIdsMatch()
    {
        using var rsaKey = JwtSigning.CreateRsaKey("shared-kid");
        using var mlDsaKey = JwtSigning.CreateMlDsaKey("shared-kid");
        var rsaToken = JwtSigning.CreateAccessToken(rsaKey, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(5));
        var mlDsaToken = JwtSigning.CreateAccessToken(mlDsaKey, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(5));

        Assert.Throws<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(rsaToken, "issuer", "api", mlDsaKey));
        Assert.Throws<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(mlDsaToken, "issuer", "api", rsaKey));
    }

    [MlDsaFact]
    public void ConfigRingLoadsMlDsaSeedAndPublishesAkpJwks()
    {
        var seed = RandomNumberGenerator.GetBytes(32);
        using var ring = new ConfigJwtIssuerKeyRing(new JwtIssuerKeyRingOptions
        {
            ActiveKeyId = "pq-active",
            MlDsaKeys = new Dictionary<string, JwtIssuerMlDsaKeyOptions>
            {
                ["pq-active"] = new()
                {
                    Algorithm = SecurityAlgorithms.MlDsa65,
                    PrivateSeedBase64 = Convert.ToBase64String(seed)
                }
            }
        });

        Assert.Equal(SecurityAlgorithms.MlDsa65, ring.ActiveKey.Algorithm);
        var token = JwtSigning.CreateAccessToken(ring.ActiveKey, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(5));
        Assert.NotNull(JwtSigning.ValidateAccessToken(token, "issuer", "api", ring.PublishedKeys));
        Assert.Equal("AKP", Assert.Single(JwtSigning.ExportJwks(ring.PublishedKeys).Keys).Kty);
    }

    [Fact]
    public void MlDsaSeedImportRejectsIncorrectLengthsBeforePlatformUse()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            JwtSigning.ImportMlDsaPrivateSeed("short", MLDsaAlgorithm.MLDsa65, new byte[31]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            JwtSigning.ImportMlDsaPublicKey("short", MLDsaAlgorithm.MLDsa65, new byte[31]));
    }

    [Fact]
    public void ConfigRingRejectsDuplicateIdsAcrossKeyFamiliesBeforePlatformUse()
    {
        using var rsa = RSA.Create(2048);
        Assert.Throws<ArgumentException>(() => new ConfigJwtIssuerKeyRing(new JwtIssuerKeyRingOptions
        {
            ActiveKeyId = "same",
            Keys = new Dictionary<string, string> { ["same"] = rsa.ExportPkcs8PrivateKeyPem() },
            MlDsaKeys = new Dictionary<string, JwtIssuerMlDsaKeyOptions>
            {
                ["same"] = new()
                {
                    Algorithm = SecurityAlgorithms.MlDsa65,
                    PrivateSeedBase64 = Convert.ToBase64String(new byte[32])
                }
            }
        }));
    }

    [MlDsaUnsupportedFact]
    public void MlDsaKeyCreationFailsClosedWhenPlatformSupportIsAbsent()
        => Assert.Throws<PlatformNotSupportedException>(() => JwtSigning.CreateMlDsaKey("unsupported"));

    private static (double SignMs, double VerifyMs, int Operations) MeasureSignVerify(IJwtSigningKeyMaterial key, int iterations)
    {
        var claims = new Dictionary<string, string> { ["sub"] = "measurement" };
        var token = JwtSigning.CreateAccessToken(key, "issuer", "api", claims, TimeSpan.FromMinutes(5));
        JwtSigning.ValidateAccessToken(token, "issuer", "api", key);
        var operations = 0;

        var signSw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            token = JwtSigning.CreateAccessToken(key, "issuer", "api", claims, TimeSpan.FromMinutes(5));
            operations++;
        }
        signSw.Stop();

        var verifySw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            JwtSigning.ValidateAccessToken(token, "issuer", "api", key);
            operations++;
        }
        verifySw.Stop();
        return (signSw.ElapsedMilliseconds / (double)iterations, verifySw.ElapsedMilliseconds / (double)iterations, operations);
    }

    private static void Record(string line)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PubSoft.sln")))
            directory = directory.Parent;
        var root = directory?.FullName ?? Directory.GetCurrentDirectory();
        var path = Path.Combine(root, "internal", "repro", "jwt-mldsa-measurements.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, line + Environment.NewLine);
    }
}

public sealed class MlDsaFactAttribute : FactAttribute
{
    public MlDsaFactAttribute(
        [System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null,
        [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!MLDsa.IsSupported)
            Skip = "ML-DSA requires platform support (OpenSSL 3.5+ on Linux).";
    }
}

public sealed class MlDsaUnsupportedFactAttribute : FactAttribute
{
    public MlDsaUnsupportedFactAttribute(
        [System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null,
        [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (MLDsa.IsSupported)
            Skip = "ML-DSA is supported on this platform.";
    }
}
