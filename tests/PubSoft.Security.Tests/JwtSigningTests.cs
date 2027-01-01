using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.IdentityModel.Tokens;
using PubSoft.Authentication.Jwt;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class JwtSigningTests
{
    [Fact]
    public void RsaTokenRoundTripsClaimsWithIssuerAudienceAndKeyId()
    {
        using var key = JwtSigning.CreateRsaKey("key-1");
        var token = JwtSigning.CreateAccessToken(key, "issuer", "api", new Dictionary<string, string>
        {
            ["subject_id"] = "42"
        }, TimeSpan.FromMinutes(10));

        var claims = JwtSigning.ValidateAccessToken(token, "issuer", "api", key);

        Assert.Equal("42", claims["subject_id"]);
        Assert.Equal("key-1", new JwtSecurityTokenHandler().ReadJwtToken(token).Header.Kid);
    }

    [Fact]
    public void MintedTokensCarryIatAsJsonNumber()
    {
        // revocation epochs compare iat against the stored epoch - the claim must ride every minted
        // token in the RFC 7519 NumericDate shape third-party consumers expect, not as a JSON string
        using var key = JwtSigning.CreateRsaKey("key-iat");
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var token = JwtSigning.CreateAccessToken(key, "issuer", "api", new Dictionary<string, string>
        {
            ["sub"] = "42"
        }, TimeSpan.FromMinutes(10));

        var segments = token.Split('.');
        var raw = System.Text.Encoding.UTF8.GetString(
            Microsoft.IdentityModel.Tokens.Base64UrlEncoder.DecodeBytes(segments[1]));
        using var json = System.Text.Json.JsonDocument.Parse(raw);
        var iatElement = json.RootElement.GetProperty("iat");
        Assert.Equal(System.Text.Json.JsonValueKind.Number, iatElement.ValueKind);
        var iat = iatElement.GetInt64();
        Assert.InRange(iat, before, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        // and the claim round-trips through validation for consumers of the scalar surface
        var claims = JwtSigning.ValidateAccessToken(token, "issuer", "api", key);
        Assert.True(long.TryParse(claims[JwtRegisteredClaimNames.Iat], out var parsed) && parsed == iat);
    }

    [Fact]
    public void ResolveSymmetricKeyBytesTreatsBareTextAsRawUtf8()
    {
        // the coherence contract: one logical secret configures identically on the
        // signing and validation sides - a bare value is the key text itself
        var bytes = JwtSigning.ResolveSymmetricKeyBytes(new string('k', 48));
        Assert.Equal(48, bytes.Length);
        Assert.Equal(bytes, System.Text.Encoding.UTF8.GetBytes(new string('k', 48)));
    }

    [Fact]
    public void ResolveSymmetricKeyBytesDecodesBase64Prefix()
    {
        var material = new byte[48];
        System.Security.Cryptography.RandomNumberGenerator.Fill(material);
        var bytes = JwtSigning.ResolveSymmetricKeyBytes("base64:" + Convert.ToBase64String(material));
        Assert.Equal(material, bytes);
    }


    [Fact]
    public void ResolveSymmetricKeyBytesMatchesPublicGoldenVectors()
    {
        var bare = JwtSigning.ResolveSymmetricKeyBytes("demo-machine-key-0123456789abcdef");
        Assert.Equal("64656d6f2d6d616368696e652d6b65792d30313233343536373839616263646566", Convert.ToHexString(bare).ToLowerInvariant());

        var base64AlphabetBareText = JwtSigning.ResolveSymmetricKeyBytes("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
        Assert.Equal(32, base64AlphabetBareText.Length);
        Assert.All(base64AlphabetBareText, value => Assert.Equal((byte)'A', value));

        var prefixed = JwtSigning.ResolveSymmetricKeyBytes("base64:AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=");
        Assert.Equal(Enumerable.Range(0, 32).Select(value => (byte)value).ToArray(), prefixed);

        var zeroes = JwtSigning.ResolveSymmetricKeyBytes("base64:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");
        Assert.Equal(new byte[32], zeroes);
    }

    [Fact]
    public void ResolveSymmetricKeyBytesRejectsInvalidBase64AfterPrefix()
    {
        Assert.Throws<ArgumentException>(() => JwtSigning.ResolveSymmetricKeyBytes("base64:not-valid!!!"));
    }

    [Fact]
    public void ResolveSymmetricKeyBytesRejectsEmpty()
    {
        Assert.Throws<ArgumentException>(() => JwtSigning.ResolveSymmetricKeyBytes(""));
        Assert.Throws<ArgumentException>(() => JwtSigning.ResolveSymmetricKeyBytes("   "));
    }

    [Fact]
    public void CallerSuppliedIatIsRejected()
    {
        // the factory owns issuance time - a caller-supplied iat would rewrite revocation-epoch ordering
        using var key = JwtSigning.CreateRsaKey("key-iat-guard");
        Assert.Throws<ArgumentException>(() => JwtSigning.CreateAccessToken(key, "issuer", "api",
            new Dictionary<string, string> { ["iat"] = "1" }, TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void ValidationPreservesStandardJwtClaimNames()
    {
        using var key = JwtSigning.CreateRsaKey("key-sub");
        var token = JwtSigning.CreateAccessToken(key, "issuer", "api", new Dictionary<string, string>
        {
            [JwtRegisteredClaimNames.Sub] = "user-42"
        }, TimeSpan.FromMinutes(5));

        var claims = JwtSigning.ValidateAccessToken(token, "issuer", "api", key);

        Assert.Equal("user-42", claims[JwtRegisteredClaimNames.Sub]);
    }

    [Fact]
    public void DuplicateClaimTypeFailsClosed()
    {
        using var key = JwtSigning.CreateRsaKey("key-duplicate-claims");
        var token = new JwtSecurityToken(
            "issuer",
            "api",
            [
                new System.Security.Claims.Claim("sub", "42"),
                new System.Security.Claims.Claim("role", "reader"),
                new System.Security.Claims.Claim("role", "admin"),
            ],
            DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(key.SecurityKey, key.Algorithm));
        token.Header[JwtHeaderParameterNames.Kid] = key.KeyId;
        var compactToken = new JwtSecurityTokenHandler().WriteToken(token);

        Assert.Throws<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(compactToken, "issuer", "api", key));
    }

    [Fact]
    public void DuplicateJsonMemberFailsClosed()
    {
        using var key = JwtSigning.CreateRsaKey("key-duplicate-json-member");
        var header = Base64UrlEncoder.Encode(System.Text.Encoding.UTF8.GetBytes(
            "{\"alg\":\"RS256\",\"typ\":\"JWT\",\"kid\":\"key-duplicate-json-member\"}"));
        var expires = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var payload = Base64UrlEncoder.Encode(System.Text.Encoding.UTF8.GetBytes(
            "{\"iss\":\"issuer\",\"aud\":\"api\",\"sub\":\"42\",\"role\":\"reader\",\"role\":\"admin\",\"exp\":" + expires + "}"));
        var signingInput = System.Text.Encoding.UTF8.GetBytes(header + "." + payload);
        var signature = Base64UrlEncoder.Encode(key.Rsa.SignData(
            signingInput, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var compactToken = header + "." + payload + "." + signature;

        Assert.Throws<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(compactToken, "issuer", "api", key));
    }

    [Theory]
    [InlineData("other-issuer", "api")]
    [InlineData("issuer", "other-api")]
    public void ValidationRejectsIncorrectIssuerOrAudience(string issuer, string audience)
    {
        using var key = JwtSigning.CreateRsaKey("key-issuer");
        var token = JwtSigning.CreateAccessToken(key, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(5));

        Assert.ThrowsAny<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(token, issuer, audience, key));
    }

    [Fact]
    public void ValidationRejectsExpiredTokens()
    {
        using var key = JwtSigning.CreateRsaKey("key-expiry");
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var token = JwtSigning.CreateAccessToken(key, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(1), clock);
        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.ThrowsAny<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(token, "issuer", "api", key, clock));
    }

    [Fact]
    public void KeyRotationRequiresAnExactConfiguredKeyId()
    {
        using var oldKey = JwtSigning.CreateRsaKey("old");
        using var currentKey = JwtSigning.CreateRsaKey("current");
        var token = JwtSigning.CreateAccessToken(currentKey, "issuer", "api", new Dictionary<string, string>
        {
            ["version"] = "2"
        }, TimeSpan.FromMinutes(5));

        Assert.Equal("2", JwtSigning.ValidateAccessToken(token, "issuer", "api", new[] { oldKey, currentKey })["version"]);
        Assert.Throws<SecurityTokenSignatureKeyNotFoundException>(() =>
            JwtSigning.ValidateAccessToken(token, "issuer", "api", new[] { oldKey }));
    }

    [Fact]
    public void ValidationRejectsHs256TokensWithoutAlgorithmDowngrade()
    {
        using var key = JwtSigning.CreateRsaKey("rsa");
        var symmetricKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) { KeyId = "rsa" };
        var token = new JwtSecurityToken(
            "issuer",
            "api",
            [new System.Security.Claims.Claim("sub", "42")],
            DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(symmetricKey, SecurityAlgorithms.HmacSha256));
        token.Header[JwtHeaderParameterNames.Kid] = "rsa";
        var compactToken = new JwtSecurityTokenHandler().WriteToken(token);

        Assert.Throws<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(compactToken, "issuer", "api", key));
    }

    [Theory]
    [InlineData("RSA")]
    [InlineData("AKP")]
    public void PublicJwkValidationRejectsSymmetricAndUnknownExtensionMaterial(string kty)
    {
        foreach (var member in new[] { "k", "unexpected-private" })
        {
            var json = JsonNode.Parse(ValidPublicJwkJson(kty))!.AsObject();
            json[member] = "AQ";
            var jwk = new JsonWebKey(json.ToJsonString());

            Assert.Throws<ArgumentException>(() => JwtSigning.ValidatePublicJwk(jwk));
        }
    }

    [Fact]
    public void JwksExportsOnlyPublicRsaParametersAndUniqueIds()
    {
        using var key = JwtSigning.CreateRsaKey("public-key");

        var jwks = JwtSigning.ExportJwks([key]);
        var jwk = Assert.Single(jwks.Keys);
        Assert.Equal("RSA", jwk.Kty);
        Assert.Equal("RS256", jwk.Alg);
        Assert.Equal("public-key", jwk.Kid);
        Assert.NotEmpty(jwk.N!);
        Assert.NotEmpty(jwk.E!);
        Assert.Throws<ArgumentException>(() => JwtSigning.ExportJwks([key, key]));
    }

    [Fact]
    public void PemKeyImportCanSignAndVerify()
    {
        using var generated = JwtSigning.CreateRsaKey("generated");
        var pem = generated.Rsa.ExportRSAPrivateKeyPem();
        using var imported = JwtSigning.ImportFromPem("imported", pem);
        var token = JwtSigning.CreateAccessToken(imported, "issuer", "api", new Dictionary<string, string>
        {
            ["claim"] = "value"
        }, TimeSpan.FromMinutes(5));

        Assert.Equal("value", JwtSigning.ValidateAccessToken(token, "issuer", "api", imported)["claim"]);
    }

    [Fact]
    public void RefreshTokensAreOpaqueRandomValues()
    {
        var first = RefreshTokenGenerator.CreateRefreshToken();
        var second = RefreshTokenGenerator.CreateRefreshToken();

        Assert.StartsWith("rt_", first);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void RsaKeyCreationRejectsWeakKeysAndMissingIdentifiers()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => JwtSigning.CreateRsaKey("weak", 1024));
        Assert.Throws<ArgumentException>(() => JwtSigning.CreateRsaKey(" "));
    }

    private static string ValidPublicJwkJson(string kty)
    {
        if (string.Equals(kty, "AKP", StringComparison.Ordinal))
            return "{\"kty\":\"AKP\",\"use\":\"sig\",\"kid\":\"pq-public\",\"alg\":\"ML-DSA-65\",\"pub\":\""
                + Base64UrlEncoder.Encode(new byte[1952]) + "\"}";

        using var rsa = RSA.Create(2048);
        var parameters = rsa.ExportParameters(includePrivateParameters: false);
        return "{\"kty\":\"RSA\",\"use\":\"sig\",\"kid\":\"rsa-public\",\"alg\":\"RS256\",\"n\":\""
            + Base64UrlEncoder.Encode(parameters.Modulus) + "\",\"e\":\""
            + Base64UrlEncoder.Encode(parameters.Exponent) + "\"}";
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }
}
public sealed class SymmetricJwtSigningTests
{
    [Fact]
    public void SymmetricTokenRoundTripsClaimsWithIssuerAudienceAndKeyId()
    {
        using var key = JwtSigning.CreateSymmetricKey("sym-1");
        var token = JwtSigning.CreateAccessToken(key, "issuer", "api", new Dictionary<string, string>
        {
            ["subject_id"] = "42"
        }, TimeSpan.FromMinutes(10));

        var claims = JwtSigning.ValidateAccessToken(token, "issuer", "api", key);

        Assert.Equal("42", claims["subject_id"]);
        Assert.Equal("sym-1", new JwtSecurityTokenHandler().ReadJwtToken(token).Header.Kid);
        Assert.Equal("HS256", new JwtSecurityTokenHandler().ReadJwtToken(token).Header.Alg);
    }

    [Fact]
    public void SymmetricValidationRejectsTokenSignedByDifferentKey()
    {
        using var signer = JwtSigning.CreateSymmetricKey("sym-a");
        using var verifier = JwtSigning.ImportSymmetricKey("sym-a", System.Convert.ToBase64String(System.Linq.Enumerable.Repeat((byte)'b', 32).ToArray()));
        var token = JwtSigning.CreateAccessToken(signer, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(5));

        Assert.ThrowsAny<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(token, "issuer", "api", verifier));
    }

    [Fact]
    public void SymmetricKeyCollectionResolvesByKeyId()
    {
        using var signing = JwtSigning.CreateSymmetricKey("sym-live");
        using var other = JwtSigning.ImportSymmetricKey("sym-other", System.Convert.ToBase64String(System.Linq.Enumerable.Repeat((byte)'c', 32).ToArray()));
        using var verifier = JwtSigning.ImportSymmetricKey("sym-live", new byte[32]);
        // verifier must share the same bytes as signing — rebuild from the same material
        var token = JwtSigning.CreateAccessToken(signing, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(5));

        var matching = new SymmetricSigningKeyMaterial[] { signing };
        var claims = JwtSigning.ValidateAccessToken(token, "issuer", "api", matching);
        Assert.NotNull(claims);

        var onlyOther = new SymmetricSigningKeyMaterial[] { other };
        Assert.Throws<SecurityTokenSignatureKeyNotFoundException>(
            () => JwtSigning.ValidateAccessToken(token, "issuer", "api", onlyOther));
    }

    [Fact]
    public void RsaValidatorRejectsSymmetricTokenAndViceVersa()
    {
        using var rsa = JwtSigning.CreateRsaKey("rsa-1");
        using var sym = JwtSigning.CreateSymmetricKey("sym-1");
        var hsToken = JwtSigning.CreateAccessToken(sym, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(5));
        var rsToken = JwtSigning.CreateAccessToken(rsa, "issuer", "api", new Dictionary<string, string>(), TimeSpan.FromMinutes(5));

        Assert.Throws<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(hsToken, "issuer", "api", rsa));
        Assert.Throws<SecurityTokenException>(() => JwtSigning.ValidateAccessToken(rsToken, "issuer", "api", sym));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(31)]
    public void SymmetricKeyImportRejectsKeysBelow256Bits(int byteLength)
        => Assert.Throws<ArgumentOutOfRangeException>(
            () => JwtSigning.ImportSymmetricKey("weak", new byte[byteLength]));
}
