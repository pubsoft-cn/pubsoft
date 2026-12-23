using PubSoft.Messaging.Mqtt;
using PubSoft.Messaging.Outbox;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>MQTT outbox dispatcher registration.</summary>
public static class MqttOutboxServiceCollectionExtensions
{
    /// <summary>Registers the MQTT outbox dispatcher as the IOutboxDispatcher implementation.</summary>
    public static IServiceCollection AddPubSoftMqttOutboxDispatcher(
        this IServiceCollection services, Action<MqttOutboxOptions>? configure = null)
    {
        var options = new MqttOutboxOptions();
        configure?.Invoke(options);
        services.AddSingleton(options.CloneAndValidate());
        services.AddSingleton<MqttOutboxDispatcher>();
        services.AddSingleton<IOutboxDispatcher>(sp => sp.GetRequiredService<MqttOutboxDispatcher>());
        return services;
    }
}
