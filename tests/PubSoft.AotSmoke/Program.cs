using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Caching;
using PubSoft.Domain;
using PubSoft.Events;
using PubSoft.Mapping;
using PubSoft.Messaging;
using PubSoft.Authentication.Jwt;
using PubSoft.Logging;

// Exercises the AOT-compatible leaf packages end-to-end under a real native publish.
// Serialization uses a source-generated context, matching the documented host contract.
var services = new ServiceCollection();
services.AddPubSoftInProcessDistributedLock();
services.AddPubSoftEvents(options => options.RegisteredHandlersOnly = true);
services.AddPubSoftDomainEventHandler<SmokeStructEvent, SmokeStructEventHandler>();
services.AddSingleton<PubSoft.Authentication.OAuthProviders.IOAuthChannelConfigProvider, SmokeChannelConfigProvider>();
services.AddPubSoftOAuthProviders();
await using var provider = services.BuildServiceProvider();

if (provider.GetRequiredService<PubSoft.Authentication.OAuthProviders.IOAuthProviderRegistry>().GetAllProviders().Count != 19)
    return Fail("oauth registry");

var tenant = new AmbientTenantContext();
using (tenant.Change(7))
{
    if (tenant.TenantId != 7)
        return Fail("ambient tenant scope");
}

var moduleCalls = new List<string>();
var orchestrator = new PubSoft.Modularity.ModuleOrchestrator(
    new[]
    {
        new PubSoft.Modularity.ModuleDescriptor("smoke-core", typeof(SmokeCoreModule)),
        PubSoft.Modularity.ModuleDescriptor.FromType(typeof(SmokeDepModule), optional: true),
    },
    t => t == typeof(SmokeCoreModule)
        ? (PubSoft.Modularity.IPubSoftModule)new SmokeCoreModule()
        : new SmokeDepModule(moduleCalls));
var moduleCtx = new PubSoft.Modularity.ModuleContext { Services = services, ServiceProvider = provider };
orchestrator.ConfigureServicesAll(moduleCtx);
orchestrator.OnInitializationAll(moduleCtx);
orchestrator.OnShutdownAll(moduleCtx);
if (string.Join(',', moduleCalls) != "dep.init,dep.sd")
    return Fail("module lifecycle");

await using (await provider.GetRequiredService<IDistributedLock>()
    .AcquireAsync("smoke", TimeSpan.FromMinutes(1)) ?? throw new InvalidOperationException("lock"))
{
    // Explicit delegate mapper: the implicit Map<TSource,TDest> path compiles expression trees
    // (interpreted under NativeAOT - functional but degraded); the delegate overload is the
    // reflection-free fast path documented for AOT hosts.
    var mapped = ObjectMapper.Map(new SourceDto { Name = "smoke", Count = 3 },
        s => new DestDto { Name = s.Name, Count = s.Count });
    if (mapped is not { Name: "smoke", Count: 3 })
    {
        Console.Error.WriteLine($"mapped={{Name={mapped?.Name},Count={mapped?.Count}}}");
        return Fail("object mapping");
    }

    var envelope = MessageEnvelope.Create("id-1", "smoke.ping", new Ping("hello"),
        DateTimeOffset.UtcNow, serializerOptions: SmokeJsonContext.Default.Options);
    var dispatcher = new MessageDispatcher(SmokeJsonContext.Default.Options);
    var handled = false;
    dispatcher.Register<Ping>("smoke.ping", new PingHandler(() => handled = true));
    await dispatcher.DispatchAsync(envelope);
    if (!handled)
        return Fail("message dispatch");
}

// Value-type domain event dispatch — the audit-reproduced AOT failure. With
// RegisteredHandlersOnly the invoker is a compile-time-typed delegate; the legacy
// MakeGenericType/GetServices path is never touched.
SmokeStructEventHandler.Hits = 0;
await provider.GetRequiredService<IDomainEventDispatcher>()
    .DispatchAsync(new SmokeStructEvent { OccurredOn = DateTimeOffset.UtcNow, Tag = 42 });
if (SmokeStructEventHandler.Hits != 1 || SmokeStructEventHandler.LastTag != 42)
    return Fail("value-type domain event dispatch");

var outboundRegistry = new PubSoft.Outbound.OutboundContractRegistry();
outboundRegistry.Register(new PubSoft.Contracts.ApiContractMetadata
{
    OperationId = "aot.required",
    RequestType = typeof(AotOutboundRequest),
    ResponseType = typeof(AotOutboundResponse),
    RequiredValidator = _ => null
});
var outboundProvider = new AotOutboundProvider();
var outboundResponse = await ExecuteAotOutboundAsync(
    new PubSoft.Outbound.OutboundEngine([outboundProvider], outboundRegistry),
    new AotOutboundRequest());
if (outboundResponse is null || outboundProvider.Calls != 1)
    return Fail("outbound delegate required validation");

// Runtime-typed serialization roundtrip — the statically clean System.Text.Json path a
// Native AOT host's custom outbox event serializer relies on: the context-typed overloads
// carry no IL2026/IL3050 annotations, unlike the options-based siblings the JIT-oriented
// OutboxEventJsonSerializer uses. PubSoft.Messaging.Outbox itself is EF Core-bound and
// intentionally not IsAotCompatible, so the host-contract pattern is proven here rather
// than through the package type — and proven warning-free, because an AOT publish with
// warnings is unverifiable by the platform's own contract.
var outboxEvent = new SmokeOutboxEvent(42, "payload");
var outboxJson = System.Text.Json.JsonSerializer.Serialize(outboxEvent, typeof(SmokeOutboxEvent), SmokeJsonContext.Default);
if (System.Text.Json.JsonSerializer.Deserialize(outboxJson, typeof(SmokeOutboxEvent), SmokeJsonContext.Default)
        is not SmokeOutboxEvent { Sequence: 42, Text: "payload" })
    return Fail("runtime-typed event serialization");

var signingKey = JwtSigning.CreateSymmetricKey("aot-smoke-key");
var accessToken = JwtSigning.CreateAccessToken(
    signingKey,
    "aot-smoke",
    "aot-api",
    new Dictionary<string, string> { ["sub"] = "smoke-subject" },
    TimeSpan.FromMinutes(5));
var tokenClaims = JwtSigning.ValidateAccessToken(accessToken, "aot-smoke", "aot-api", signingKey);
if (!tokenClaims.TryGetValue("sub", out var subject) || subject != "smoke-subject")
    return Fail("jwt roundtrip");

var jsonLogBytes = new List<byte>();
await using (var logger = new AppLogger(
    [new JsonLogSink((payload, _) =>
    {
        jsonLogBytes.AddRange(payload.ToArray());
        return ValueTask.CompletedTask;
    })]))
{
    logger.Info("aot-smoke", "logging smoke");
}
if (!System.Text.Encoding.UTF8.GetString(jsonLogBytes.ToArray()).Contains("logging smoke", StringComparison.Ordinal))
    return Fail("json logging");

var spans = 0;
await using (var exporter = new PubSoft.Tracing.PubSoftSpanExporter(new PubSoft.Tracing.PubSoftTracingOptions
             {
                 ServiceName = "aot-smoke",
                 Output = (_, _) => { spans++; return ValueTask.CompletedTask; }
             }))
{
    using var activity = new Activity("aot-span");
    activity.Start();
    activity.Stop();
}
if (spans != 1)
    return Fail("tracing export");

Console.WriteLine("PubSoft AOT smoke passed.");
return 0;

static int Fail(string stage)
{
    Console.Error.WriteLine($"AOT smoke failed at {stage}.");
    return 1;
}

[DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(AotOutboundRequest))]
[UnconditionalSuppressMessage(
    "Trimming",
    "IL2026",
    Justification = "The registered contract supplies a required-field delegate, so the reflection fallback is not executed.")]
static Task<AotOutboundResponse> ExecuteAotOutboundAsync(
    PubSoft.Outbound.OutboundEngine engine,
    AotOutboundRequest request)
    => engine.ExecuteAsync<AotOutboundRequest, AotOutboundResponse>(request, "aot-profile", 7L);

public sealed class SourceDto
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
}

public sealed class DestDto
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
}

public sealed class AotOutboundRequest : PubSoft.Contracts.IApiRequest<AotOutboundResponse>
{
    [PubSoft.Contracts.ApiField("required", IsRequired = true)]
    public string? Value { get; set; }
}

public sealed class AotOutboundResponse;

public sealed class AotOutboundProvider : PubSoft.Contracts.IOutboundProvider
{
    public string ProviderName => "aot-outbound";
    public int Calls { get; private set; }
    public bool CanExecute(string operationId) => operationId == "aot.required";
    public Task<object> ExecuteAsync(
        string operationId,
        object request,
        PubSoft.Contracts.OutboundProviderContext context,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult<object>(new AotOutboundResponse());
    }
}

public sealed record Ping(string Text);

public sealed record SmokeOutboxEvent(int Sequence, string Text);

public sealed class SmokeCoreModule : PubSoft.Modularity.IPubSoftModule
{
    public void ConfigureServices(PubSoft.Modularity.ModuleContext context) { }
}

[PubSoft.Modularity.DependsOn(typeof(SmokeCoreModule))]
public sealed class SmokeDepModule(List<string> calls) : PubSoft.Modularity.IPubSoftModule
{
    public void ConfigureServices(PubSoft.Modularity.ModuleContext context) { }
    public void OnInitialization(PubSoft.Modularity.ModuleContext context) => calls.Add("dep.init");
    public void OnShutdown(PubSoft.Modularity.ModuleContext context) => calls.Add("dep.sd");
}

public struct SmokeStructEvent : PubSoft.Events.IDomainEvent
{
    public DateTimeOffset OccurredOn { get; init; }
    public int Tag { get; init; }
}

public sealed class SmokeStructEventHandler : PubSoft.Events.IDomainEventHandler<SmokeStructEvent>
{
    public static int Hits;
    public static int LastTag;

    public Task HandleAsync(SmokeStructEvent @event, CancellationToken cancellationToken = default)
    {
        Hits++;
        LastTag = @event.Tag;
        return Task.CompletedTask;
    }
}

public sealed class PingHandler(Action onHandled) : IMessageHandler<Ping>
{
    public Task HandleAsync(Ping message, CancellationToken cancellationToken = default)
    {
        if (message.Text != "hello")
            throw new InvalidDataException("payload mismatch");
        onHandled();
        return Task.CompletedTask;
    }
}

[JsonSerializable(typeof(Ping))]
[JsonSerializable(typeof(SmokeOutboxEvent))]
internal sealed partial class SmokeJsonContext : JsonSerializerContext;

// Minimal fake so DI wiring for the OAuth providers resolves under AOT.
public sealed class SmokeChannelConfigProvider : PubSoft.Authentication.OAuthProviders.IOAuthChannelConfigProvider
{
    public Task<PubSoft.Authentication.OAuthProviders.OAuthChannelConfig?> GetByAppIdAsync(string appId, CancellationToken ct = default)
        => Task.FromResult<PubSoft.Authentication.OAuthProviders.OAuthChannelConfig?>(null);
    public Task<PubSoft.Authentication.OAuthProviders.OAuthChannelConfig?> GetDefaultAsync(string provider, string channelType, CancellationToken ct = default)
        => Task.FromResult<PubSoft.Authentication.OAuthProviders.OAuthChannelConfig?>(null);
    public Task<List<PubSoft.Authentication.OAuthProviders.OAuthChannelConfig>> ListByProviderAsync(string provider, CancellationToken ct = default)
        => Task.FromResult(new List<PubSoft.Authentication.OAuthProviders.OAuthChannelConfig>());
    public Task<List<PubSoft.Authentication.OAuthProviders.OAuthChannelConfig>> ListAsync(CancellationToken ct = default)
        => Task.FromResult(new List<PubSoft.Authentication.OAuthProviders.OAuthChannelConfig>());
}
