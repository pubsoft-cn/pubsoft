using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.DependencyInjection;
using PubSoft.Tokens;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Token registration.</summary>
public static class TokenServiceCollectionExtensions
{
    /// <summary>Registers token providers + the delegating handler.</summary>
    public static IServiceCollection AddPubSoftTokens(
        this IServiceCollection services,
        Action<TokenManagerOptions>? configure = null,
        Action<TokenHandlerOptions>? configureHandler = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<TokenManagerOptions>()
            .Configure(options => configure?.Invoke(options))
            .ValidateDetail(options => options.IsValid(out var error) ? null : error)
            .ValidateOnStart();
        services.AddOptions<TokenHandlerOptions>()
            .Configure(options => configureHandler?.Invoke(options));
        services.AddHttpClient(HttpTokenProvider.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false
            });
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<ITokenProvider, HttpTokenProvider>();
        return services;
    }

    /// <summary>Registers <see cref="MachineTokenProvider"/> as the <see cref="ITokenProvider"/> for HS256 machine credentials.</summary>
    /// <remarks>Issuer/audience/signing key come from the configured options -- never hardcode them; signers and validators must agree exactly (comparison is ordinal, case-sensitive).</remarks>
    public static IServiceCollection AddPubSoftMachineTokens(
        this IServiceCollection services,
        Action<MachineTokenOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<MachineTokenOptions>()
            .Configure(configure)
            .ValidateDetail(options => options.IsValid(out var error) ? null : error)
            .ValidateOnStart();
        services.TryAddSingleton<MachineTokenProvider>();
        services.TryAddSingleton<ITokenProvider>(provider => provider.GetRequiredService<MachineTokenProvider>());
        // Keyed registration removes ordering ambiguity: when a host registers both the HTTP
        // provider and machine tokens, the keyed "machine" name resolves the local issuer
        // deterministically - [FromKeyedServices(MachineTokenProvider.ServiceKey)].
        services.AddKeyedSingleton<ITokenProvider>(
            MachineTokenProvider.ServiceKey,
            (provider, _) => provider.GetRequiredService<MachineTokenProvider>());
        return services;
    }

    /// <summary>Binds <see cref="MachineTokenOptions"/> from a configuration section (default <c>Jwt</c>: <c>Issuer</c>/<c>Audience</c>/<c>SecretKey</c>; <c>SigningKey</c> is accepted as an alias).</summary>
    public static IServiceCollection AddPubSoftMachineTokens(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = "Jwt")
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);
        var section = configuration.GetSection(sectionName);
        return services.AddPubSoftMachineTokens(options => BindMachineTokenOptions(section, options));
    }

    /// <summary>
    /// Registers HTTP token fetch with credentials bound from a configuration section - the
    /// one-line shape that replaces hand-constructed <see cref="TokenCredential"/> literals.
    /// Layout: <c>{section}:Credentials:{key}</c> entries carry <c>Url</c>/<c>Method</c>/
    /// <c>Headers</c>/<c>Body</c>/<c>TokenPath</c>/<c>ExpiryPath</c>/<c>Expiry</c>/
    /// <c>RefreshBefore</c>/<c>Timeout</c>/<c>AllowInsecureUrl</c>; <c>{section}:Handler</c>
    /// carries <c>DefaultCredentialKey</c>/<c>DefaultHeaderName</c>/<c>DefaultHeaderPrefix</c>.
    /// Fails closed at registration when the section yields zero credentials or when
    /// <c>DefaultCredentialKey</c> names a credential that does not exist - both are dead
    /// wiring that would otherwise surface at request time. Explicit reads keep this
    /// AOT-safe; the reflection-based configuration binder is not referenced. There is no
    /// fallback semantics: when the endpoint is unreachable or refuses, the fetch fails -
    /// a host that wants self-signed migration posture chooses that registration explicitly.
    /// </summary>
    public static IServiceCollection AddPubSoftTokens(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = "Tokens")
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);
        var section = configuration.GetSection(sectionName);

        var credentials = new Dictionary<string, TokenCredential>(StringComparer.Ordinal);
        foreach (var credentialSection in section.GetSection("Credentials").GetChildren())
            credentials[credentialSection.Key] = BindTokenCredential(credentialSection);
        if (credentials.Count == 0)
            throw new InvalidOperationException(
                $"{sectionName}:Credentials must name at least one credential - a configuration-bound " +
                "registration with zero credentials is dead wiring that only surfaces at request time.");
        var handlerSection = section.GetSection("Handler");
        var defaultKey = handlerSection["DefaultCredentialKey"];
        if (!string.IsNullOrEmpty(defaultKey) && !credentials.TryGetValue(defaultKey, out _))
            throw new InvalidOperationException(
                $"{sectionName}:Handler:DefaultCredentialKey '{defaultKey}' names no configured credential - " +
                $"the key must match one of the {sectionName}:Credentials entries.");

        return services.AddPubSoftTokens(
            options =>
            {
                foreach (var (key, credential) in credentials)
                    options.Credentials[key] = credential;
            },
            handler =>
            {
                if (defaultKey is not null)
                    handler.DefaultCredentialKey = defaultKey;
                if (handlerSection["DefaultHeaderName"] is { } headerName)
                    handler.DefaultHeaderName = headerName;
                if (handlerSection["DefaultHeaderPrefix"] is { } headerPrefix)
                    handler.DefaultHeaderPrefix = headerPrefix;
            });
    }

    /// <summary>Adds the token-injecting delegating handler to a typed client.</summary>
    /// <remarks>
    /// The handler pipeline builds lazily on first request, so a missing
    /// <see cref="ITokenProvider"/> registration surfaces only at request time. A
    /// matching startup check is registered; hosts that call
    /// <see cref="DependencyInjection.StartupValidationServiceCollectionExtensions.AddPubSoftStartupValidation"/>
    /// resolve these dependencies once at startup and fail fast instead.
    /// </remarks>
    public static IHttpClientBuilder AddTokenHandler(
        this IHttpClientBuilder builder,
        string credentialKey,
        string? headerName = null,
        string? headerPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialKey);
        builder.Services.AddPubSoftStartupCheck(
            "PubSoft.Tokens.TokenDelegatingHandler",
            services =>
            {
                _ = services.GetRequiredService<ITokenProvider>();
                _ = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TokenHandlerOptions>>();
            });
        return builder.AddHttpMessageHandler(services => new TokenDelegatingHandler(
            services.GetRequiredService<ITokenProvider>(),
            services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TokenHandlerOptions>>(),
            credentialKey,
            headerName,
            headerPrefix));
    }

    // Explicit reads keep this AOT-safe; the reflection-based configuration binder is not referenced.
    private static TokenCredential BindTokenCredential(IConfigurationSection section)
    {
        var credential = new TokenCredential
        {
            Url = section["Url"] ?? string.Empty
        };
        if (section["Method"] is { } method)
            credential.Method = method;
        if (section["Body"] is { } body)
            credential.Body = body;
        if (section["TokenPath"] is { } tokenPath)
            credential.TokenPath = tokenPath;
        if (section["ExpiryPath"] is { } expiryPath)
            credential.ExpiryPath = expiryPath;
        if (section["AllowInsecureUrl"] is { } insecure)
        {
            if (!bool.TryParse(insecure, out var parsed))
                throw new InvalidOperationException(
                    $"Token credential '{section.Key}' has an unparseable AllowInsecureUrl '{insecure}' - " +
                    "a malformed explicitly-configured value is a misconfiguration, not a default.");
            credential.AllowInsecureUrl = parsed;
        }
        credential.Expiry = ParseStrictTimeSpan(section, "Expiry", credential.Expiry);
        credential.RefreshBefore = ParseStrictTimeSpan(section, "RefreshBefore", credential.RefreshBefore);
        credential.Timeout = ParseStrictTimeSpan(section, "Timeout", credential.Timeout);
        foreach (var header in section.GetSection("Headers").GetChildren())
            credential.Headers[header.Key] = header.Value ?? string.Empty;
        return credential;
    }

    private static TimeSpan ParseStrictTimeSpan(IConfigurationSection section, string key, TimeSpan fallback)
    {
        if (section[key] is not { } raw)
            return fallback;
        if (TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw new InvalidOperationException(
            $"Token credential '{section.Key}' has an unparseable {key} '{raw}' - " +
            "a malformed explicitly-configured value is a misconfiguration, not a default.");
    }

    // Explicit reads keep this AOT-safe; the reflection-based configuration binder is not referenced.
    private static void BindMachineTokenOptions(IConfiguration section, MachineTokenOptions options)
    {
        options.Issuer = section["Issuer"] ?? options.Issuer;
        options.Audience = section["Audience"] ?? options.Audience;
        // "SecretKey" is the established key name on the validation side (Jwt:SecretKey);
        // "SigningKey" remains accepted as the options-property alias.
        options.SigningKey = section["SecretKey"] ?? section["SigningKey"] ?? options.SigningKey;
        if (section["KeyId"] is { } keyId)
            options.KeyId = keyId;
        if (TimeSpan.TryParse(section["Lifetime"], CultureInfo.InvariantCulture, out var lifetime))
            options.Lifetime = lifetime;
        if (TimeSpan.TryParse(section["RefreshBefore"], CultureInfo.InvariantCulture, out var refreshBefore))
            options.RefreshBefore = refreshBefore;

        foreach (var credentialSection in section.GetSection("Credentials").GetChildren())
        {
            var credential = new MachineTokenCredential
            {
                KeyId = credentialSection["KeyId"],
                SigningKey = credentialSection["SecretKey"] ?? credentialSection["SigningKey"]
            };
            foreach (var claim in credentialSection.GetSection("Claims").GetChildren())
                credential.Claims[claim.Key] = claim.Value ?? string.Empty;
            options.Credentials[credentialSection.Key] = credential;
        }
    }
}
