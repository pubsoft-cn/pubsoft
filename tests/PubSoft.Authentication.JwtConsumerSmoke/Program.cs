using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using PubSoft.Authentication.Jwt;

using var key = JwtSigning.CreateRsaKey("consumer-key");
var token = JwtSigning.CreateAccessToken(key, "consumer-issuer", "consumer-api",
    new Dictionary<string, string> { ["sub"] = "consumer-user" }, TimeSpan.FromMinutes(5));
var claims = JwtSigning.ValidateAccessToken(token, "consumer-issuer", "consumer-api", key);
if (claims["sub"] != "consumer-user")
    throw new InvalidOperationException("JWT package consumer check failed.");

if (MLDsa.IsSupported)
{
    using var pqKey = JwtSigning.CreateMlDsaKey("consumer-pq-key");
    var pqToken = JwtSigning.CreateAccessToken(pqKey, "consumer-issuer", "consumer-api",
        new Dictionary<string, string> { ["sub"] = "consumer-pq-user" }, TimeSpan.FromMinutes(5));
    var pqClaims = JwtSigning.ValidateAccessToken(pqToken, "consumer-issuer", "consumer-api", pqKey);
    var pqJwk = JwtSigning.ExportJwks(pqKey).Keys.Single();
    if (pqClaims["sub"] != "consumer-pq-user"
        || pqJwk.Kty != "AKP"
        || pqJwk.Alg != SecurityAlgorithms.MlDsa65
        || pqJwk.Pub is null
        || pqJwk.N is not null
        || pqJwk.E is not null)
        throw new InvalidOperationException("ML-DSA JWT package consumer check failed.");
}

Console.WriteLine("Isolated PubSoft.Authentication.Jwt consumer smoke check passed.");