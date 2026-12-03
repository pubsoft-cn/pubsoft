using System.Diagnostics.CodeAnalysis;

namespace PubSoft.Modularity;

/// <summary>Collects module descriptors for <c>AddPubSoftModules</c>.</summary>
public sealed class PubSoftModuleBuilder
{
    private readonly List<ModuleDescriptor> _descriptors = [];
    private readonly Dictionary<Type, Func<IServiceProvider?, IPubSoftModule>> _factories = new();

    internal ModuleDescriptor[] Descriptors => _descriptors.ToArray();

    internal PubSoftModuleRuntime? Runtime { get; set; }

    /// <inheritdoc cref="Add{T}(bool)"/>
    public PubSoftModuleBuilder Add<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>()
        where T : IPubSoftModule
        => Add<T>(optional: false);

    /// <summary>
    /// Adds a module by type. It is activated with a public parameterless constructor during
    /// <c>ConfigureServices</c>, before the host provider exists. Resolve runtime dependencies
    /// from <see cref="ModuleContext.ServiceProvider"/> in later lifecycle hooks.
    /// </summary>
    public PubSoftModuleBuilder Add<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(
        bool optional)
        where T : IPubSoftModule
        => Add(ModuleDescriptor.FromType(typeof(T), optional: optional),
            _ => CreateWithoutProvider<T>());

    /// <summary>
    /// Adds a module with an explicit factory -- the AOT-explicit path. The factory runs during
    /// service registration, before the host provider exists; resolve runtime dependencies from
    /// <see cref="ModuleContext.ServiceProvider"/> during later lifecycle hooks.
    /// </summary>
    public PubSoftModuleBuilder Add(ModuleDescriptor descriptor, Func<IServiceProvider?, IPubSoftModule> factory)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(factory);
        _descriptors.Add(descriptor);
        _factories[descriptor.ModuleType] = factory;
        return this;
    }

    internal IPubSoftModule Create(Type moduleType)
        => _factories.TryGetValue(moduleType, out var factory)
            ? factory(Runtime?.ServiceProvider)
            : throw new InvalidOperationException($"No factory registered for module '{moduleType.Name}'.");

    private static IPubSoftModule CreateWithoutProvider<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>()
        where T : IPubSoftModule
    {
        try
        {
            return (IPubSoftModule)Activator.CreateInstance(typeof(T))!;
        }
        catch (MissingMethodException exception)
        {
            throw new InvalidOperationException(
                $"Module '{typeof(T).Name}' needs a public parameterless constructor because ConfigureServices runs before the host service provider is built. Resolve runtime dependencies from ModuleContext.ServiceProvider in lifecycle hooks.",
                exception);
        }
    }
}
