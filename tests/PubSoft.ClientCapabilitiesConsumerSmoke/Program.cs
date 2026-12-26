using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PubSoft.Caching;
using PubSoft.ClientCapabilities;

// evaluation semantics: fail-closed chain plus wildcard and dimension narrowing
var grant = new ClientCapabilityGrant
{
    ClientCode = "orders",
    IsEnabled = true,
    Actions = ["wallet.consume"],
    Dimensions = new Dictionary<string, IReadOnlyList<string>> { ["merchant"] = ["42"] },
};
if (!ClientCapabilityEvaluation.Evaluate(grant, "orders", "wallet.consume",
        new Dictionary<string, string?> { ["merchant"] = "42" }).IsAllowed)
    throw new InvalidOperationException("Granted action with matching dimension must admit.");
if (ClientCapabilityEvaluation.Evaluate(null, "orders", "wallet.consume").IsAllowed)
    throw new InvalidOperationException("Missing grant must deny.");
if (ClientCapabilityEvaluation.Evaluate(grant, "orders", "wallet.refund").IsAllowed)
    throw new InvalidOperationException("Unlisted action must deny.");
if (ClientCapabilityEvaluation.Evaluate(grant, "orders", "wallet.consume", null).IsAllowed)
    throw new InvalidOperationException("Configured dimension without a request value must deny.");

// cache-wrapping evaluator through the public DI surface, including negative caching
var services = new ServiceCollection();
services.AddPubSoftMemoryCache();
services.AddSingleton<IClientCapabilityGrantStore>(new SmokeStore(grant));
services.AddPubSoftClientCapabilities();
var provider = services.BuildServiceProvider();
var evaluator = provider.GetRequiredService<IClientCapabilityEvaluator>();
var allowed = await evaluator.CheckAsync("orders", "wallet.consume",
    new Dictionary<string, string?> { ["merchant"] = "42" });
if (!allowed.IsAllowed)
    throw new InvalidOperationException("Evaluator must admit the granted action.");
var denied = await evaluator.CheckAsync("ghost", "wallet.consume");
if (denied.IsAllowed || denied.Denial is null)
    throw new InvalidOperationException("Evaluator must deny unregistered callers with evidence.");
if (!denied.Denial.Reason.Contains("ghost", StringComparison.Ordinal))
    throw new InvalidOperationException("Denial evidence must name the client.");

// options defaults pin the cache discipline contract
var options = provider.GetRequiredService<IOptions<ClientCapabilityOptions>>().Value;
if (options.CacheLifetime != TimeSpan.FromSeconds(60) || !options.CacheKeyPrefix.StartsWith("pubsoft:", StringComparison.Ordinal))
    throw new InvalidOperationException("Cache discipline defaults drifted.");

Console.WriteLine("PubSoft.ClientCapabilities consumer smoke passed.");

internal sealed class SmokeStore(ClientCapabilityGrant grant) : IClientCapabilityGrantStore
{
    public Task<ClientCapabilityGrant?> GetAsync(string clientCode, CancellationToken cancellationToken = default)
        => Task.FromResult(clientCode == grant.ClientCode ? grant : null);
    public Task UpsertAsync(ClientCapabilityGrant grant, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task DeleteAsync(string clientCode, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
