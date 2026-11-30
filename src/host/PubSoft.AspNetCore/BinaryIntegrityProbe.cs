using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace PubSoft.AspNetCore;

/// <summary>
/// Forces JIT compilation of PubSoft interface implementations at startup so binary
/// mismatches in middle-layer assemblies fail the deployment instead of surfacing as
/// <see cref="MissingMethodException"/> deep inside request paths.
/// </summary>
/// <remarks>
/// Middle-layer packages compile against PubSoft signatures and are silently lifted by
/// NuGet nearest-wins resolution; the incompatibility is invisible to the compiler and
/// only materializes when the JIT compiler resolves the member reference at runtime.
/// <see cref="RuntimeHelpers.PrepareMethod(RuntimeMethodHandle)"/> runs that same JIT
/// compilation eagerly, moving the failure to startup where staging catches it.
/// Open generic methods cannot be prepared without an instantiation and are skipped;
/// probe coverage is documented per run, not assumed.
/// </remarks>
public static class BinaryIntegrityProbe
{
    /// <summary>
    /// Resolves every registration of the given service types and force-JITs the methods
    /// that implement PubSoft contracts. Throws <see cref="BinaryIntegrityException"/>
    /// listing every failure when any implementation cannot be JIT-compiled.
    /// </summary>
    /// <param name="services">The built service provider. Scoped implementations are resolved within a dedicated scope.</param>
    /// <param name="serviceTypes">Critical contract types to probe (for example the outbox publisher or job executor interfaces).</param>
    /// <exception cref="BinaryIntegrityException">One or more implementations failed forced JIT compilation.</exception>
    public static void Probe(IServiceProvider services, params Type[] serviceTypes)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(serviceTypes);
        var failures = new List<string>();
        using var scope = services.CreateScope();
        foreach (var serviceType in serviceTypes)
        {
            if (!serviceType.IsInterface)
            {
                throw new ArgumentException($"Probe targets must be interface contracts; {serviceType.FullName} is not.", nameof(serviceTypes));
            }
            foreach (var implementation in scope.ServiceProvider.GetServices(serviceType))
            {
                if (implementation is null)
                {
                    continue;
                }
                ProbeImplementation(serviceType, implementation.GetType(), failures);
            }
        }
        if (failures.Count > 0)
        {
            throw new BinaryIntegrityException(failures);
        }
    }

    private static void ProbeImplementation(Type serviceType, Type implementationType, List<string> failures)
    {
        // Force-JIT exactly the seam the middle layer binds across: the implementation
        // methods behind the critical contract. Narrow by design - callers enumerate the
        // contracts whose binary binding must be validated at startup.
        InterfaceMapping map;
        try
        {
            map = implementationType.GetInterfaceMap(serviceType);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is TypeLoadException)
        {
            failures.Add($"{implementationType.FullName}: cannot map {serviceType.FullName}: {ex.GetType().Name}");
            return;
        }
        foreach (var target in map.TargetMethods)
        {
            if (target is null || target.ContainsGenericParameters)
            {
                continue;
            }
            try
            {
                RuntimeHelpers.PrepareMethod(target.MethodHandle);
            }
            catch (Exception ex) when (ex is MissingMethodException or TypeLoadException or MissingMemberException or BadImageFormatException or FileLoadException)
            {
                failures.Add($"{implementationType.FullName} implementing {serviceType.FullName}: " +
                    $"{target.Name} failed forced JIT with {ex.GetType().Name} - binary mismatch against {serviceType.Assembly.GetName().Name}.");
            }
        }
    }
}

/// <summary>Raised when the binary integrity probe finds implementations that cannot be JIT-compiled.</summary>
public sealed class BinaryIntegrityException : Exception
{
    /// <summary>Creates the exception with the collected probe failures.</summary>
    public BinaryIntegrityException(IReadOnlyList<string> failures)
        : base("Binary integrity probe failed - middle-layer assemblies do not match the loaded PubSoft binaries: " + string.Join(" | ", failures))
    {
        Failures = failures;
    }

    /// <summary>Per-implementation failure descriptions.</summary>
    public IReadOnlyList<string> Failures { get; }
}
