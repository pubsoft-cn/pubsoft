using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PubSoft.Tokens;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>Configuration-driven token credential registration: explicit-read binding fidelity,
/// registration-time fail-closed validation, and the no-fallback posture.</summary>
public sealed class TokenCredentialsConfigurationTests
{
    private static IConfiguration BuildConfig(Dictionary<string, string?> entries) =>
        new ConfigurationBuilder().AddInMemoryCollection(entries).Build();

    [Fact]
    public void ConfigurationBindingCarriesEveryCredentialField()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Tokens:Credentials:default:Url"] = "https://identity.test/oauth/token",
            ["Tokens:Credentials:default:Method"] = "POST",
            ["Tokens:Credentials:default:Headers:X-Client-Id"] = "client-a",
            ["Tokens:Credentials:default:Headers:X-Client-Secret"] = "secret-a",
            ["Tokens:Credentials:default:Body"] = "grant_type=client_credentials",
            ["Tokens:Credentials:default:TokenPath"] = "data.access_token",
            ["Tokens:Credentials:default:ExpiryPath"] = "data.expires_in",
            ["Tokens:Credentials:default:Expiry"] = "01:00:00",
            ["Tokens:Credentials:default:RefreshBefore"] = "00:05:00",
            ["Tokens:Credentials:default:Timeout"] = "00:00:15",
            ["Tokens:Credentials:default:AllowInsecureUrl"] = "true",
            ["Tokens:Credentials:billing:Url"] = "https://billing.test/token",
            ["Tokens:Handler:DefaultCredentialKey"] = "default",
            ["Tokens:Handler:DefaultHeaderName"] = "X-Token",
            ["Tokens:Handler:DefaultHeaderPrefix"] = "Token ",
        });
        var services = new ServiceCollection();
        services.AddPubSoftTokens(config);

        using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<IOptions<TokenManagerOptions>>().Value;
        var credential = manager.Credentials["default"];
        Assert.Equal("https://identity.test/oauth/token", credential.Url);
        Assert.Equal("POST", credential.Method);
        Assert.Equal("client-a", credential.Headers["X-Client-Id"]);
        Assert.Equal("secret-a", credential.Headers["X-Client-Secret"]);
        Assert.Equal("grant_type=client_credentials", credential.Body);
        Assert.Equal("data.access_token", credential.TokenPath);
        Assert.Equal("data.expires_in", credential.ExpiryPath);
        Assert.Equal(TimeSpan.FromHours(1), credential.Expiry);
        Assert.Equal(TimeSpan.FromMinutes(5), credential.RefreshBefore);
        Assert.Equal(TimeSpan.FromSeconds(15), credential.Timeout);
        Assert.True(credential.AllowInsecureUrl);
        Assert.True(manager.Credentials.ContainsKey("billing"));

        var handler = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        Assert.Equal("default", handler.DefaultCredentialKey);
        Assert.Equal("X-Token", handler.DefaultHeaderName);
        Assert.Equal("Token ", handler.DefaultHeaderPrefix);
    }

    [Fact]
    public void ZeroCredentialsInTheSectionFailsAtRegistration()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Tokens:Handler:DefaultCredentialKey"] = "default",
        });
        var services = new ServiceCollection();
        var exception = Assert.Throws<InvalidOperationException>(() => services.AddPubSoftTokens(config));
        Assert.Contains("at least one credential", exception.Message);
    }

    [Fact]
    public void DefaultKeyNamingAMissingCredentialFailsAtRegistration()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Tokens:Credentials:default:Url"] = "https://identity.test/token",
            ["Tokens:Handler:DefaultCredentialKey"] = "typo-key",
        });
        var services = new ServiceCollection();
        var exception = Assert.Throws<InvalidOperationException>(() => services.AddPubSoftTokens(config));
        Assert.Contains("typo-key", exception.Message);
    }

    [Fact]
    public void CustomSectionNameIsHonoredInBindingAndDiagnostics()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Identity:Credentials:default:Url"] = "https://identity.test/token",
        });
        var services = new ServiceCollection();
        services.AddPubSoftTokens(config, "Identity");

        using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<IOptions<TokenManagerOptions>>().Value;
        Assert.Equal("https://identity.test/token", manager.Credentials["default"].Url);
    }

    [Fact]
    public void IncompleteCredentialFailsStartupValidationNotFirstRequest()
    {
        // Url missing - the wire shape is incomplete. The options pipeline validation must
        // reject it at validation time rather than letting the provider fail per request.
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Tokens:Credentials:default:TokenPath"] = "data.access_token",
        });
        var services = new ServiceCollection();
        services.AddPubSoftTokens(config);

        using var provider = services.BuildServiceProvider();
        Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<TokenManagerOptions>>().Value.Credentials.Count());
    }

    [Fact]
    public void MalformedExplicitlyConfiguredTimeSpanFailsAtRegistration()
    {
        // An unparseable explicitly-configured value is a misconfiguration, not a default -
        // silent fallback would let a typo'd timeout masquerade as the documented one.
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Tokens:Credentials:default:Url"] = "https://identity.test/token",
            ["Tokens:Credentials:default:Timeout"] = "not-a-timespan",
        });
        var services = new ServiceCollection();
        var exception = Assert.Throws<InvalidOperationException>(() => services.AddPubSoftTokens(config));
        Assert.Contains("Timeout", exception.Message);
    }

    [Fact]
    public void MalformedAllowInsecureUrlFailsAtRegistration()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Tokens:Credentials:default:Url"] = "https://identity.test/token",
            ["Tokens:Credentials:default:AllowInsecureUrl"] = "yesplease",
        });
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddPubSoftTokens(config));
    }
}
