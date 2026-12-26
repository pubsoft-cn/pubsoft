using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;

namespace PubSoft.Authentication.Jwt.AspNetCore;

/// <summary>Token-validated revocation check shared by the bearer registrations.</summary>
internal static class JwtDenylistEvents
{
    /// <summary>
    /// Builds events that check request-scoped revocation state after signature validation.
    /// Denylist checks (enabled with <paramref name="checkDenylist"/>): the SHA-256 hash of the raw
    /// token is always checked; <paramref name="checkJti"/> additionally checks every raw <c>jti</c>
    /// claim value, and a non-empty <paramref name="subjectClaimType"/> additionally checks
    /// <paramref name="subjectKeyPrefix"/> + value for every value of that claim - single-token,
    /// per-issuance, and whole-subject permanent-ban semantics. Epoch check (enabled with
    /// <paramref name="checkEpoch"/>): the same subject key family is looked up in the request-scoped
    /// <see cref="PubSoft.Security.ISubjectRevocationEpochStore"/>, and a token whose <c>iat</c> is at
    /// or before the stored epoch is rejected - session revocation semantics where post-epoch
    /// re-login lives. A token carrying no parseable <c>iat</c> cannot prove it is post-epoch and is
    /// rejected whenever an epoch exists for its subject - epoch checks never fail open. Claim-derived
    /// keys can only ever add denial for the token's own presenter, never grant access: a forged claim
    /// value is self-denial at worst. Resolution failure or an unavailable store fails the request.
    /// </summary>
    public static JwtBearerEvents Create(
        bool checkJti = false,
        string? subjectClaimType = null,
        string subjectKeyPrefix = "sub:",
        bool checkDenylist = true,
        bool checkEpoch = false)
        => new()
        {
            OnTokenValidated = async context =>
            {
                var cancellation = context.HttpContext.RequestAborted;

                if (checkDenylist)
                {
                    var rawToken = context.SecurityToken switch
                    {
                        Microsoft.IdentityModel.JsonWebTokens.JsonWebToken jsonWebToken => jsonWebToken.EncodedToken,
                        JwtSecurityToken legacyToken => legacyToken.RawData,
                        _ => null
                    };
                    var denylist = context.HttpContext.RequestServices.GetService<PubSoft.Security.ITokenDenylist>();
                    if (denylist is null || rawToken is not { Length: > 0 })
                    {
                        context.Fail("Token denylist is unavailable.");
                        return;
                    }

                    if (await denylist.IsDeniedAsync(
                            PubSoft.Security.TokenDenyIds.ForToken(rawToken), cancellation).ConfigureAwait(false))
                    {
                        context.Fail("Token is revoked.");
                        return;
                    }

                    if (checkJti)
                    {
                        foreach (var claim in context.Principal?.FindAll(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti) ?? [])
                        {
                            if (claim.Value is { Length: > 0 } jti
                                && await denylist.IsDeniedAsync(jti, cancellation).ConfigureAwait(false))
                            {
                                context.Fail("Token is revoked.");
                                return;
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(subjectClaimType))
                    {
                        foreach (var claim in context.Principal?.FindAll(subjectClaimType) ?? [])
                        {
                            if (claim.Value is { Length: > 0 } subject
                                && await denylist.IsDeniedAsync(subjectKeyPrefix + subject, cancellation).ConfigureAwait(false))
                            {
                                context.Fail("Token is revoked.");
                                return;
                            }
                        }
                    }
                }

                if (checkEpoch && !string.IsNullOrWhiteSpace(subjectClaimType))
                {
                    var epochs = context.HttpContext.RequestServices.GetService<PubSoft.Security.ISubjectRevocationEpochStore>();
                    if (epochs is null)
                    {
                        context.Fail("Subject revocation epoch store is unavailable.");
                        return;
                    }

                    foreach (var claim in context.Principal?.FindAll(subjectClaimType) ?? [])
                    {
                        if (claim.Value is not { Length: > 0 } subject)
                            continue;
                        var epoch = await epochs.GetEpochAsync(subjectKeyPrefix + subject, cancellation).ConfigureAwait(false);
                        if (epoch is not { } revocationEpoch)
                            continue;
                        if (!TryReadIatUnixSeconds(context, out var iatUnixSeconds) || iatUnixSeconds <= revocationEpoch.ToUnixTimeSeconds())
                        {
                            // no parseable iat: the token cannot prove it is post-epoch - never fail open;
                            // iat at or before the epoch: issuance ordering inside the boundary second is
                            // unknowable, so the boundary fails closed with the pre-epoch tokens.
                            context.Fail("Token predates the subject revocation epoch.");
                            return;
                        }
                    }
                }
            }
        };

    private static bool TryReadIatUnixSeconds(TokenValidatedContext context, out long unixSeconds)
    {
        unixSeconds = 0;
        var value = context.Principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Iat)?.Value;
        if (value is not { Length: > 0 })
            return false;
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out unixSeconds))
            return true;
        // NumericDate permits fractional seconds; truncate toward zero like the spec's integer conversion.
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fractional) && fractional is >= 0 and <= long.MaxValue)
        {
            unixSeconds = (long)fractional;
            return true;
        }

        return false;
    }
}
