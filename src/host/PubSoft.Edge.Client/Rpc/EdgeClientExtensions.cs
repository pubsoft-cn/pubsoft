using PubSoft.Edge;
using PubSoft.Edge.Client;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// DI extensions for <see cref="EdgeClient"/>.
/// </summary>
public static class EdgeClientExtensions
{
    /// <summary>Registers a signature-scheme EdgeClient (Hmac default, or Md5).</summary>
    public static IServiceCollection AddEdgeClient(
        this IServiceCollection services,
        string baseUrl,
        string clientId,
        string secretKey,
        TimeSpan? timeout = null,
        EdgeAuthScheme scheme = EdgeAuthScheme.Hmac)
    {
        services.AddHttpClient<EdgeClient>(client =>
        {
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            client.Timeout = timeout ?? TimeSpan.FromSeconds(30);
        });
        services.AddSingleton(new EdgeClientOptions(clientId, secretKey, null, scheme));
        services.AddTransient<EdgeClient>(sp =>
        {
            var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(EdgeClient));
            var opts = sp.GetRequiredService<EdgeClientOptions>();
            return new EdgeClient(http, opts.ClientId, opts.SecretKey!, opts.Scheme);
        });
        return services;
    }

    /// <summary>Registers a Session-scheme EdgeClient (C-end).</summary>
    public static IServiceCollection AddEdgeClientWithSession(
        this IServiceCollection services,
        string baseUrl,
        string clientId,
        string sessionKey,
        TimeSpan? timeout = null)
    {
        services.AddHttpClient<EdgeClient>(client =>
        {
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            client.Timeout = timeout ?? TimeSpan.FromSeconds(30);
        });
        services.AddSingleton(new EdgeClientOptions(clientId, null, sessionKey, EdgeAuthScheme.Session));
        services.AddTransient<EdgeClient>(sp =>
        {
            var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(EdgeClient));
            var opts = sp.GetRequiredService<EdgeClientOptions>();
            return new EdgeClient(http, opts.ClientId, opts.SessionKey!);
        });
        return services;
    }
}
