using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace PubSoft.Architecture.Tests;

/// <summary>
/// Public-signature leak gate: core assemblies must not expose infrastructure types in their public
/// surface. A signature leak makes the infrastructure dependency part of the consumer-facing contract,
/// so upgrading or replacing it becomes a breaking change for every consumer.
/// </summary>
public sealed class SignatureLeakTests
{
    /// <summary>Assembly-name prefixes whose types must never appear in core public signatures.</summary>
    private static readonly string[] _forbiddenAssemblyPrefixes =
    [
        "Microsoft.AspNetCore",
        "Microsoft.EntityFrameworkCore",
        "StackExchange.Redis",
    ];

    [Fact]
    public void CoreAssemblies_PublicSignatures_DoNotLeakInfrastructureTypes()
    {
        var failures = new List<string>();
        var scannedAssemblies = 0;
        var scannedMembers = 0;

        foreach (var assembly in LoadCoreAssemblies())
        {
            scannedAssemblies++;
            var assemblyName = assembly.GetName().Name;
            foreach (var type in GetExportedTypes(assembly))
            {
                if (type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
                    continue;

                foreach (var referenced in ReferencedTypes(type))
                {
                    var (leak, memberLabel) = referenced;
                    var owner = leak.Assembly.GetName().Name ?? string.Empty;
                    if (_forbiddenAssemblyPrefixes.Any(prefix => owner.StartsWith(prefix, StringComparison.Ordinal)))
                        failures.Add($"'{assemblyName}': the signature of '{type.FullName}' {memberLabel} exposes infrastructure type '{leak.FullName}' ({owner}).");
                    scannedMembers++;
                }
            }
        }

        // A scan that scans nothing is a broken scan, not a passing gate.
        Assert.True(scannedAssemblies >= 10, $"Only {scannedAssemblies} core assemblies scanned — the scan is broken.");
        Assert.True(scannedMembers > 500, $"Only {scannedMembers} members scanned — the scan is broken.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Scanner_DetectsADeliberateLeak()
    {
        // Positive control: the gate above is meaningless unless the scanner provably detects a leak.
        var leaks = ReferencedTypes(typeof(RedisLeakingFixture))
            .Select(static t => t.Type.Assembly.GetName().Name ?? string.Empty)
            .Where(name => _forbiddenAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();

        Assert.NotEmpty(leaks);
    }

    private static IEnumerable<Assembly> LoadCoreAssemblies()
    {
        var corePackageIds = Workspace.SourceProjects
            .Where(static p => p.Layer == "core")
            .Select(static p => p.PackageId)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var path in Directory.EnumerateFiles(AppContext.BaseDirectory, "PubSoft.*.dll"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (corePackageIds.Contains(name))
                yield return Assembly.LoadFrom(path);
        }
    }

    private static IEnumerable<Type> GetExportedTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(static t => t is not null)!;
        }
    }

    /// <summary>All infrastructure-relevant types referenced by a type's own declaration and its public members.</summary>
    private static IEnumerable<(Type Type, string MemberLabel)> ReferencedTypes(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        if (type.BaseType is { } baseType)
        {
            foreach (var referenced in Expand(baseType))
                yield return (referenced, "base type");
        }

        foreach (var contract in type.GetInterfaces())
        {
            foreach (var referenced in Expand(contract))
                yield return (referenced, "interface");
        }

        foreach (var member in type.GetMembers(flags))
        {
            IEnumerable<Type> candidates = member switch
            {
                MethodInfo method => Expand(method.ReturnType).Concat(method.GetParameters().SelectMany(p => Expand(p.ParameterType))),
                ConstructorInfo constructor => constructor.GetParameters().SelectMany(p => Expand(p.ParameterType)),
                PropertyInfo property => Expand(property.PropertyType),
                FieldInfo field => Expand(field.FieldType),
                EventInfo eventInfo => Expand(eventInfo.EventHandlerType!),
                _ => Enumerable.Empty<Type>(),
            };

            foreach (var referenced in candidates)
                yield return (referenced, $"member '{member.Name}'");
        }
    }

    /// <summary>Unwraps arrays, byrefs, pointers, and generic arguments down to the referenced leaf types.</summary>
    private static IEnumerable<Type> Expand(Type type)
    {
        yield return type;
        if (type.HasElementType)
        {
            foreach (var nested in Expand(type.GetElementType()!))
                yield return nested;
        }

        if (!type.IsGenericType)
            yield break;

        foreach (var argument in type.GetGenericArguments())
        {
            foreach (var nested in Expand(argument))
                yield return nested;
        }
    }

    /// <summary>Deliberate leak fixture feeding the positive-control test.</summary>
    public sealed class RedisLeakingFixture
    {
        /// <summary>A signature exposing a Redis type on purpose.</summary>
        public static string Describe(StackExchange.Redis.IDatabase database) => database.ToString() ?? string.Empty;
    }
}
